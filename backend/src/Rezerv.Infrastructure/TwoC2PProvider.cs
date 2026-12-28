using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Rezerv.Application;

namespace Rezerv.Infrastructure;

public class TwoC2POptions
{
    public string BaseUrl { get; set; } = "https://sandbox-pgw.2c2p.com/payment/4.3";
    public string MerchantId { get; set; } = "";
    public string SecretKey { get; set; } = "";
}

/// <summary>2C2P v4.3 client (Redirect + Direct API). Amounts are in major units (e.g. 19.90 SGD).</summary>
public class TwoC2PProvider(HttpClient http, TwoC2POptions options) : IPaymentProvider
{
    public async Task<PaymentTokenResult> CreatePaymentTokenAsync(PaymentTokenRequest r, CancellationToken ct = default)
    {
        var claims = new Dictionary<string, object?>
        {
            ["merchantID"] = options.MerchantId,
            ["invoiceNo"] = r.InvoiceNo,
            ["description"] = r.Description,
            ["amount"] = r.Amount,
            ["currencyCode"] = r.Currency,
            ["frontendReturnUrl"] = r.FrontendReturnUrl,
            ["backendReturnUrl"] = r.BackendReturnUrl,
            ["nonceStr"] = Guid.NewGuid().ToString("N"),
            ["idempotencyID"] = r.IdempotencyKey,
        };
        if (r.PaymentChannel is { Length: > 0 }) claims["paymentChannel"] = r.PaymentChannel;
        if (r.Tokenize) claims["tokenize"] = true;
        if (r.CustomerToken is not null)
        {
            claims["customerToken"] = new[] { r.CustomerToken };
            claims["customerTokenOnly"] = true;
            claims["request3DS"] = "N";
        }

        var payload = await PostJwtAsync("paymentToken", claims, ct);
        return new PaymentTokenResult(
            Str(payload, "respCode") ?? "",
            Str(payload, "respDesc"),
            Str(payload, "paymentToken"),
            Str(payload, "webPaymentUrl"));
    }

    public async Task<DoPaymentResult> DoSavedCardPaymentAsync(
        string paymentToken, string customerToken, string customerName, string customerEmail,
        CancellationToken ct = default)
    {
        // Do Payment takes plain JSON, not a JWT.
        var body = new
        {
            paymentToken,
            clientID = Guid.NewGuid().ToString(),
            locale = "en",
            payment = new
            {
                code = new { channelCode = "CC" },
                data = new { name = customerName, email = customerEmail, customerToken },
            },
        };
        using var response = await http.PostAsJsonAsync($"{options.BaseUrl.TrimEnd('/')}/payment", body, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        return new DoPaymentResult(
            Str(root, "respCode") ?? "",
            Str(root, "respDesc"),
            Str(root, "data"), // 3DS / redirect URL when respCode is 1001
            Str(root, "channelCode"));
    }

    public async Task<PaymentResult> InquireAsync(string invoiceNo, CancellationToken ct = default)
    {
        var payload = await PostJwtAsync("paymentInquiry", new Dictionary<string, object?>
        {
            ["merchantID"] = options.MerchantId,
            ["invoiceNo"] = invoiceNo,
            ["locale"] = "en",
        }, ct);
        return ToResult(payload);
    }

    public PaymentResult VerifyNotification(string jwt) =>
        ToResult(JwtHs256.Verify(jwt, options.SecretKey));

    private async Task<JsonElement> PostJwtAsync(string path, object claims, CancellationToken ct)
    {
        var jwt = JwtHs256.Sign(claims, options.SecretKey);
        using var response = await http.PostAsJsonAsync(
            $"{options.BaseUrl.TrimEnd('/')}/{path}", new { payload = jwt }, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        // Error responses may be plain JSON without a JWT payload.
        if (!doc.RootElement.TryGetProperty("payload", out var payloadEl)
            || payloadEl.GetString() is not { Length: > 0 } responseJwt)
        {
            var errorJson = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["respCode"] = Str(doc.RootElement, "respCode") ?? "9999",
                ["respDesc"] = Str(doc.RootElement, "respDesc") ?? "2C2P returned no payload.",
            });
            return JsonDocument.Parse(errorJson).RootElement.Clone();
        }
        return JwtHs256.Verify(responseJwt, options.SecretKey);
    }

    internal static PaymentResult ToResult(JsonElement p) => new(
        InvoiceNo: Str(p, "invoiceNo") ?? "",
        Amount: p.TryGetProperty("amount", out var a)
            ? a.ValueKind == JsonValueKind.Number
                ? a.GetDecimal()
                : decimal.Parse(a.GetString()!, CultureInfo.InvariantCulture)
            : 0m,
        Currency: Str(p, "currencyCode") ?? "",
        RespCode: Str(p, "respCode") ?? "",
        RespDesc: Str(p, "respDesc"),
        ChannelCode: Str(p, "channelCode"),
        // Docs use accountNo; some samples use cardNo/pan. Read defensively.
        MaskedCardNo: Str(p, "accountNo") ?? Str(p, "cardNo") ?? Str(p, "pan"),
        ProviderRef: Str(p, "tranRef"),
        CustomerToken: Str(p, "customerToken") ?? Str(p, "cardToken"));

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
