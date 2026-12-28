using Microsoft.EntityFrameworkCore;
using Rezerv.Domain;

namespace Rezerv.Application;

public interface IAppDbContext
{
    DbSet<Customer> Customers { get; }
    DbSet<Product> Products { get; }
    DbSet<PaymentTransaction> Transactions { get; }
    DbSet<CustomerCard> CustomerCards { get; }
    Task<int> SaveChangesAsync(CancellationToken ct = default);
}

public interface IDistributedLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default);
}

public interface ICache
{
    Task<string?> GetAsync(string key, CancellationToken ct = default);
    Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken ct = default);
}

public record PaymentTokenRequest(
    string InvoiceNo, string Description, decimal Amount, string Currency,
    string FrontendReturnUrl, string BackendReturnUrl,
    string[]? PaymentChannel, bool Tokenize, string? CustomerToken, string IdempotencyKey);

public record PaymentTokenResult(string RespCode, string? RespDesc, string? PaymentToken, string? WebPaymentUrl);
public record DoPaymentResult(string RespCode, string? RespDesc, string? RedirectUrl, string? ChannelCode);

public record PaymentResult(
    string InvoiceNo, decimal Amount, string Currency, string RespCode, string? RespDesc,
    string? ChannelCode, string? MaskedCardNo, string? ProviderRef, string? CustomerToken);

public interface IPaymentProvider
{
    Task<PaymentTokenResult> CreatePaymentTokenAsync(PaymentTokenRequest request, CancellationToken ct = default);
    Task<DoPaymentResult> DoSavedCardPaymentAsync(string paymentToken, string customerToken, string customerName, string customerEmail, CancellationToken ct = default);
    Task<PaymentResult> InquireAsync(string invoiceNo, CancellationToken ct = default);
    PaymentResult VerifyNotification(string jwt);
}

public class NotFoundException(string message) : Exception(message);
public class ConflictException(string message) : Exception(message);
public class ValidationException(string message) : Exception(message);
