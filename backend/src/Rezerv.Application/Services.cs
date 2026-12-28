using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Rezerv.Domain;

namespace Rezerv.Application;

public record CustomerDto(int Id, string FirstName, string LastName, string Email);
public record ProductDto(int Id, string Name, string Description, decimal Price, string Currency, string PaymentType);
public record CardDto(int Id, string MaskedCardNo);
public record CheckoutRequest(int CustomerId, int ProductId, int? CustomerCardId);
public record CheckoutResponse(string InvoiceNo, string Status, string? RedirectUrl);
public record TransactionDto(string InvoiceNo, string Status, decimal Amount, string Currency,
    string ProductName, int CustomerId, int ProductId, string? PaymentChannel,
    string? MaskedCardNo, string? RespCode, string? RespDesc);

public class CatalogService(IAppDbContext db, ICache cache)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    public async Task<List<CustomerDto>> CustomersAsync(CancellationToken ct = default)
    {
        var hit = await cache.GetAsync("customers", ct);
        if (hit is not null) return JsonSerializer.Deserialize<List<CustomerDto>>(hit)!;
        var rows = await db.Customers.AsNoTracking().OrderBy(c => c.Id)
            .Select(c => new CustomerDto(c.Id, c.FirstName, c.LastName, c.Email)).ToListAsync(ct);
        await cache.SetAsync("customers", JsonSerializer.Serialize(rows), Ttl, ct);
        return rows;
    }

    public async Task<List<ProductDto>> ProductsAsync(CancellationToken ct = default)
    {
        var hit = await cache.GetAsync("products", ct);
        if (hit is not null) return JsonSerializer.Deserialize<List<ProductDto>>(hit)!;
        var rows = await db.Products.AsNoTracking().OrderBy(p => p.Id)
            .Select(p => new ProductDto(p.Id, p.Name, p.Description, p.Price, p.Currency, p.PaymentType.ToString()))
            .ToListAsync(ct);
        await cache.SetAsync("products", JsonSerializer.Serialize(rows), Ttl, ct);
        return rows;
    }

    public async Task<List<CardDto>> CardsAsync(int customerId, CancellationToken ct = default)
    {
        if (!await db.Customers.AnyAsync(c => c.Id == customerId, ct))
            throw new NotFoundException($"Customer {customerId} not found.");
        return await db.CustomerCards.AsNoTracking().Where(c => c.CustomerId == customerId).OrderBy(c => c.Id)
            .Select(c => new CardDto(c.Id, c.MaskedCardNo)).ToListAsync(ct);
    }
}

public class CheckoutOptions
{
    public string FrontendBaseUrl { get; set; } = "http://localhost:3000";
    public string BackendBaseUrl { get; set; } = "http://localhost:8080";
}

public class CheckoutService(
    IAppDbContext db, IPaymentProvider provider, IDistributedLock locks, CheckoutOptions options)
{
    public async Task<CheckoutResponse> CheckoutAsync(
        CheckoutRequest request, string? idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            throw new ValidationException("Idempotency-Key header is required (max 100 chars).");

        var hash = Hash(request);

        for (var attempt = 0; attempt < 100; attempt++)
        {
            await using var handle = await locks.TryAcquireAsync(
                $"lock:checkout:{idempotencyKey}", TimeSpan.FromSeconds(30), ct);
            if (handle is null)
            {
                await Task.Delay(100, ct);
                continue;
            }
            return await CheckoutUnderLockAsync(request, idempotencyKey, hash, ct);
        }
        throw new ConflictException("A checkout with this Idempotency-Key is still in progress.");
    }

    private async Task<CheckoutResponse> CheckoutUnderLockAsync(
        CheckoutRequest request, string key, string hash, CancellationToken ct)
    {
        var existing = await db.Transactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.IdempotencyKey == key, ct);
        if (existing is not null)
        {
            if (existing.RequestHash != hash)
                throw new ConflictException("Idempotency-Key was already used with a different request body.");
            if (existing.Status == TransactionStatus.Pending && existing.PaymentToken is null)
                throw new ConflictException("A checkout with this Idempotency-Key is still in progress.");
            return ToResponse(existing);
        }

        var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == request.CustomerId, ct)
            ?? throw new NotFoundException($"Customer {request.CustomerId} not found.");
        var product = await db.Products.FirstOrDefaultAsync(p => p.Id == request.ProductId, ct)
            ?? throw new NotFoundException($"Product {request.ProductId} not found.");

        CustomerCard? card = null;
        if (request.CustomerCardId is int cardId)
        {
            card = await db.CustomerCards.FirstOrDefaultAsync(c => c.Id == cardId, ct)
                ?? throw new NotFoundException($"Saved card {cardId} not found.");
            if (card.CustomerId != customer.Id)
                throw new ValidationException("Saved card does not belong to this customer.");
        }

        var txn = new PaymentTransaction
        {
            CustomerId = customer.Id,
            ProductId = product.Id,
            InvoiceNo = NewInvoiceNo(),
            IdempotencyKey = key,
            RequestHash = hash,
            Amount = product.Price,
            Currency = product.Currency,
            Status = TransactionStatus.Pending,
        };
        db.Transactions.Add(txn);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Unique index on idempotency_key is the final guard if the lock ever expires.
            var winner = await db.Transactions.AsNoTracking()
                .FirstOrDefaultAsync(t => t.IdempotencyKey == key, ct);
            if (winner is null) throw;
            if (winner.RequestHash != hash)
                throw new ConflictException("Idempotency-Key was already used with a different request body.");
            if (winner.Status == TransactionStatus.Pending && winner.PaymentToken is null)
                throw new ConflictException("A checkout with this Idempotency-Key is still in progress.");
            return ToResponse(winner);
        }

        try
        {
            if (card is null)
                await StartHostedPaymentAsync(txn, product, ct);
            else
                await StartSavedCardPaymentAsync(txn, customer, product, card, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            txn.Status = TransactionStatus.Failed;
            txn.RespDesc = "Payment provider could not be reached. Please try again.";
            await db.SaveChangesAsync(ct);
        }
        return ToResponse(txn);
    }

    private async Task StartHostedPaymentAsync(PaymentTransaction txn, Product product, CancellationToken ct)
    {
        var recurring = product.PaymentType == PaymentType.Recurring;
        var result = await provider.CreatePaymentTokenAsync(new PaymentTokenRequest(
            txn.InvoiceNo, product.Name, txn.Amount, txn.Currency,
            FrontendReturnUrl(txn), BackendReturnUrl(),
            PaymentChannel: recurring ? ["CC"] : null,
            Tokenize: recurring,
            CustomerToken: null,
            IdempotencyKey: txn.IdempotencyKey), ct);

        txn.PaymentToken = result.PaymentToken;
        txn.RespCode = Truncate(result.RespCode, 10);
        txn.RespDesc = Truncate(result.RespDesc, 100);
        if (result.RespCode == "0000" && result.WebPaymentUrl is not null)
            txn.RedirectUrl = result.WebPaymentUrl;
        else
            txn.Status = TransactionStatus.Failed;
        await db.SaveChangesAsync(ct);
    }

    private async Task StartSavedCardPaymentAsync(
        PaymentTransaction txn, Customer customer, Product product, CustomerCard card, CancellationToken ct)
    {
        var token = await provider.CreatePaymentTokenAsync(new PaymentTokenRequest(
            txn.InvoiceNo, product.Name, txn.Amount, txn.Currency,
            FrontendReturnUrl(txn), BackendReturnUrl(),
            PaymentChannel: ["CC"], Tokenize: false,
            CustomerToken: card.CustomerToken,
            IdempotencyKey: txn.IdempotencyKey), ct);

        txn.PaymentToken = token.PaymentToken;
        if (token.RespCode != "0000" || token.PaymentToken is null)
        {
            txn.Status = TransactionStatus.Failed;
            txn.RespCode = Truncate(token.RespCode, 10);
            txn.RespDesc = Truncate(token.RespDesc, 100);
            await db.SaveChangesAsync(ct);
            return;
        }

        var paid = await provider.DoSavedCardPaymentAsync(
            token.PaymentToken, card.CustomerToken, customer.FullName, customer.Email, ct);
        txn.RespCode = Truncate(paid.RespCode, 10);
        txn.RespDesc = Truncate(paid.RespDesc, 100);
        txn.PaymentChannel = Truncate(paid.ChannelCode, 20);

        if (paid.RespCode == "1001" && paid.RedirectUrl is not null)
        {
            txn.RedirectUrl = paid.RedirectUrl;
            await db.SaveChangesAsync(ct);
            return;
        }

        if (paid.RespCode != "2000")
        {
            txn.Status = TransactionStatus.Failed;
            txn.RedirectUrl = null;
            await db.SaveChangesAsync(ct);
            return;
        }

        await db.SaveChangesAsync(ct);
        // 2000 only means "completed, ask inquiry" — it does not mean the payment succeeded.
        var result = await provider.InquireAsync(txn.InvoiceNo, ct);
        await ApplyResultAsync(result, ct);
        var fresh = await db.Transactions.AsNoTracking().FirstAsync(t => t.Id == txn.Id, ct);
        txn.Status = fresh.Status;
        txn.RespCode = fresh.RespCode;
        txn.RespDesc = fresh.RespDesc;
        txn.RedirectUrl = null;
    }

    public async Task<TransactionDto> RefreshInquiryAsync(string invoiceNo, CancellationToken ct = default)
    {
        var txn = await db.Transactions.AsNoTracking().FirstOrDefaultAsync(t => t.InvoiceNo == invoiceNo, ct)
            ?? throw new NotFoundException($"Transaction {invoiceNo} not found.");
        if (txn.Status == TransactionStatus.Pending)
        {
            var result = await provider.InquireAsync(invoiceNo, ct);
            await ApplyResultAsync(result, ct);
        }
        return await GetTransactionAsync(invoiceNo, ct);
    }

    public async Task HandleNotificationAsync(string jwt, CancellationToken ct = default)
    {
        var result = provider.VerifyNotification(jwt); // throws on a bad signature
        await ApplyResultAsync(result, ct);
    }

    public async Task ApplyResultAsync(PaymentResult result, CancellationToken ct = default)
    {
        var txn = await db.Transactions.AsNoTracking()
            .FirstOrDefaultAsync(t => t.InvoiceNo == result.InvoiceNo, ct)
            ?? throw new NotFoundException($"Transaction {result.InvoiceNo} not found.");

        if (!string.Equals(txn.Currency, result.Currency, StringComparison.OrdinalIgnoreCase)
            || txn.Amount != result.Amount)
            throw new ValidationException("Notification amount/currency does not match the transaction.");
        if (txn.Status != TransactionStatus.Pending)
            return; // already final: duplicate notification changes nothing
        // Keep Pending on intermediate inquiry codes so a late 0000 webhook is not dropped.
        if (result.RespCode is "0001" or "1001" or "2001")
            return;

        var succeeded = result.RespCode == "0000";
        var respDesc = Truncate(result.RespDesc, 100);
        var respCode = Truncate(result.RespCode, 10);
        var channel = Truncate(result.ChannelCode, 20);
        var masked = Truncate(result.MaskedCardNo, 30);
        var providerRef = Truncate(result.ProviderRef, 50);
        var changed = await db.Transactions
            .Where(t => t.InvoiceNo == result.InvoiceNo && t.Status == TransactionStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Status, succeeded ? TransactionStatus.Succeeded : TransactionStatus.Failed)
                .SetProperty(t => t.PaymentChannel, channel)
                .SetProperty(t => t.MaskedCardNo, masked)
                .SetProperty(t => t.ProviderRef, providerRef)
                .SetProperty(t => t.RespCode, respCode)
                .SetProperty(t => t.RespDesc, respDesc)
                .SetProperty(t => t.PaidAt, succeeded ? DateTime.UtcNow : null), ct);
        if (changed == 0) return; // another notification/inquiry won the race

        if (succeeded && !string.IsNullOrWhiteSpace(result.CustomerToken))
        {
            var exists = await db.CustomerCards.AnyAsync(
                c => c.CustomerId == txn.CustomerId && c.CustomerToken == result.CustomerToken, ct);
            if (!exists)
            {
                db.CustomerCards.Add(new CustomerCard
                {
                    CustomerId = txn.CustomerId,
                    CustomerToken = result.CustomerToken,
                    MaskedCardNo = result.MaskedCardNo ?? "Saved card",
                });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException) { /* unique (customer_id, customer_token): already saved */ }
            }
        }
    }

    public async Task<TransactionDto> GetTransactionAsync(string invoiceNo, CancellationToken ct = default)
    {
        var txn = await db.Transactions.AsNoTracking().Include(t => t.Product)
            .FirstOrDefaultAsync(t => t.InvoiceNo == invoiceNo, ct)
            ?? throw new NotFoundException($"Transaction {invoiceNo} not found.");
        return new TransactionDto(txn.InvoiceNo, txn.Status.ToString(), txn.Amount, txn.Currency,
            txn.Product!.Name, txn.CustomerId, txn.ProductId, txn.PaymentChannel,
            txn.MaskedCardNo, txn.RespCode, txn.RespDesc);
    }

    // 2C2P returns via browser POST; route through the API to 302-redirect as a clean GET.
    private string FrontendReturnUrl(PaymentTransaction txn) =>
        $"{options.BackendBaseUrl.TrimEnd('/')}/api/payments/return?invoiceNo={txn.InvoiceNo}";
    private string BackendReturnUrl() =>
        $"{options.BackendBaseUrl.TrimEnd('/')}/api/payments/2c2p/notification";

    private static CheckoutResponse ToResponse(PaymentTransaction t) =>
        new(t.InvoiceNo, t.Status.ToString(), t.RedirectUrl);

    private static string Hash(CheckoutRequest r)
    {
        var canonical = $"{{\"customerId\":{r.CustomerId},\"productId\":{r.ProductId},\"customerCardId\":{(r.CustomerCardId?.ToString() ?? "null")}}}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static string NewInvoiceNo() =>
        "INV" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + Random.Shared.Next(100, 1000);

    private static string? Truncate(string? value, int maxLength) =>
        value is not null && value.Length > maxLength ? value[..maxLength] : value;
}
