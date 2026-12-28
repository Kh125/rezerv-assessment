using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rezerv.Application;

namespace Rezerv.Infrastructure;

public static class JwtHs256
{
    public static string Sign(object payload, string secret)
    {
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        var signingInput = $"{header}.{body}";
        return $"{signingInput}.{Base64Url(Hmac(signingInput, secret))}";
    }

    public static JsonElement Verify(string jwt, string secret)
    {
        var parts = jwt.Split('.');
        if (parts.Length != 3) throw new ValidationException("Malformed JWT.");
        try
        {
            var expected = Hmac($"{parts[0]}.{parts[1]}", secret);
            var actual = FromBase64Url(parts[2]);
            if (!CryptographicOperations.FixedTimeEquals(expected, actual))
                throw new ValidationException("JWT signature verification failed.");
            using var doc = JsonDocument.Parse(FromBase64Url(parts[1]));
            return doc.RootElement.Clone();
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            throw new ValidationException("Malformed JWT.");
        }
    }

    private static byte[] Hmac(string input, string secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(input));
    }

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string value)
    {
        var s = value.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }
}
