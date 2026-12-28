using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Rezerv.Application;
using Rezerv.Domain;
using Rezerv.Infrastructure;
using StackExchange.Redis;

namespace Rezerv.Tests;

public class CountingProvider : IPaymentProvider
{
    private const string Secret = "test-secret";
    private readonly Dictionary<string, PaymentTokenRequest> _byInvoice = new();
    public int TokenCalls;
    public int DoPaymentCalls;

    public async Task<PaymentTokenResult> CreatePaymentTokenAsync(PaymentTokenRequest r, CancellationToken ct = default)
    {
        Interlocked.Increment(ref TokenCalls);
        await Task.Delay(50, ct); // widen the race window on purpose
        lock (_byInvoice) _byInvoice[r.InvoiceNo] = r;
        return new PaymentTokenResult("0000", "Success", $"mock-token-{r.InvoiceNo}", $"https://sandbox.example/pay/{r.InvoiceNo}");
    }

    public Task<DoPaymentResult> DoSavedCardPaymentAsync(string t, string c, string n, string e, CancellationToken ct = default)
    {
        Interlocked.Increment(ref DoPaymentCalls);
        return Task.FromResult(new DoPaymentResult("2000", "Transaction is completed", null, "CC"));
    }

    public Task<PaymentResult> InquireAsync(string invoiceNo, CancellationToken ct = default)
    {
        PaymentTokenRequest? r;
        lock (_byInvoice) _byInvoice.TryGetValue(invoiceNo, out r);
        return Task.FromResult(new PaymentResult(
            invoiceNo, r?.Amount ?? 0m, r?.Currency ?? "SGD", "0000", "Success",
            "CC", "411111XXXXXX1111", $"ref-{invoiceNo}", r?.CustomerToken));
    }

    public PaymentResult VerifyNotification(string jwt)
    {
        var p = JwtHs256.Verify(jwt, Secret);
        return new PaymentResult(
            p.GetProperty("invoiceNo").GetString() ?? "",
            p.GetProperty("amount").GetDecimal(),
            p.GetProperty("currencyCode").GetString() ?? "",
            p.GetProperty("respCode").GetString() ?? "",
            p.TryGetProperty("respDesc", out var d) ? d.GetString() : null,
            p.TryGetProperty("channelCode", out var c) ? c.GetString() : null,
            p.TryGetProperty("accountNo", out var a) ? a.GetString() : null,
            p.TryGetProperty("tranRef", out var t) ? t.GetString() : null,
            p.TryGetProperty("customerToken", out var ct2) ? ct2.GetString() : null);
    }

    public string BuildNotification(string invoiceNo, bool success)
    {
        PaymentTokenRequest? r;
        lock (_byInvoice) _byInvoice.TryGetValue(invoiceNo, out r);
        return JwtHs256.Sign(new Dictionary<string, object?>
        {
            ["merchantID"] = "TEST",
            ["invoiceNo"] = invoiceNo,
            ["amount"] = r?.Amount ?? 0m,
            ["currencyCode"] = r?.Currency ?? "SGD",
            ["respCode"] = success ? "0000" : "2002",
            ["respDesc"] = success ? "Success" : "Declined",
            ["channelCode"] = "CC",
            ["accountNo"] = "411111XXXXXX1111",
            ["tranRef"] = $"ref-{invoiceNo}",
            ["customerToken"] = success && r is { Tokenize: true } ? "saved-token-1" : null,
        }, Secret);
    }
}

public class CheckoutTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly CountingProvider _provider = new();
    private readonly InMemoryDistributedLock _lock = new();

    public CheckoutTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options;
        using var db = NewDb();
        db.Database.EnsureCreated();
        db.CustomerCards.Add(new CustomerCard
        {
            Id = 1,
            CustomerId = 1,
            CustomerToken = "fake-demo-token",
            MaskedCardNo = "411111XXXXXX1111",
            CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });
        db.SaveChanges();
    }

    private AppDbContext NewDb() => new(_options);
    private CheckoutService NewService(AppDbContext db) =>
        new(db, _provider, _lock, new CheckoutOptions());

    [Fact]
    public async Task TenParallelCheckouts_OneKey_CreateExactlyOneTransactionAndOneProviderCall()
    {
        var key = Guid.NewGuid().ToString();
        var request = new CheckoutRequest(1, 1, null);

        var tasks = Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var db = NewDb();
            return await NewService(db).CheckoutAsync(request, key);
        });
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal(results[0].InvoiceNo, r.InvoiceNo));
        Assert.All(results, r => Assert.Equal(results[0].RedirectUrl, r.RedirectUrl));
        await using var check = NewDb();
        Assert.Equal(1, await check.Transactions.CountAsync(t => t.IdempotencyKey == key));
        Assert.Equal(1, _provider.TokenCalls);
    }

    [Fact]
    public async Task SameKeyDifferentBody_ReturnsConflict()
    {
        var key = Guid.NewGuid().ToString();
        await using var db = NewDb();
        await NewService(db).CheckoutAsync(new CheckoutRequest(1, 1, null), key);
        await Assert.ThrowsAsync<ConflictException>(() =>
            NewService(db).CheckoutAsync(new CheckoutRequest(1, 2, null), key));
    }

    [Fact]
    public async Task MissingKey_IsRejected()
    {
        await using var db = NewDb();
        await Assert.ThrowsAsync<ValidationException>(() =>
            NewService(db).CheckoutAsync(new CheckoutRequest(1, 1, null), null));
    }

    [Fact]
    public async Task CardBelongingToAnotherCustomer_IsRejected()
    {
        await using var db = NewDb();
        await Assert.ThrowsAsync<ValidationException>(() =>
            NewService(db).CheckoutAsync(new CheckoutRequest(2, 1, 1), Guid.NewGuid().ToString()));
    }

    [Fact]
    public async Task Notification_VerifiesSignature_AndIsIdempotent_AndSavesCardOnce()
    {
        await using var db = NewDb();
        var service = NewService(db);
        var checkout = await service.CheckoutAsync(new CheckoutRequest(2, 3, null), Guid.NewGuid().ToString());
        var jwt = _provider.BuildNotification(checkout.InvoiceNo, success: true);

        await service.HandleNotificationAsync(jwt);
        await service.HandleNotificationAsync(jwt); // duplicate must change nothing

        var txn = await db.Transactions.AsNoTracking().FirstAsync(t => t.InvoiceNo == checkout.InvoiceNo);
        Assert.Equal(TransactionStatus.Succeeded, txn.Status);
        Assert.Equal(1, await db.CustomerCards.CountAsync(c => c.CustomerId == 2));
    }

    [Fact]
    public async Task Notification_WithBadSignature_IsRejected()
    {
        await using var db = NewDb();
        var service = NewService(db);
        var checkout = await service.CheckoutAsync(new CheckoutRequest(1, 1, null), Guid.NewGuid().ToString());
        var jwt = _provider.BuildNotification(checkout.InvoiceNo, success: true);
        var tampered = jwt[..^4] + "AAAA";
        await Assert.ThrowsAsync<ValidationException>(() => service.HandleNotificationAsync(tampered));
        var txn = await db.Transactions.AsNoTracking().FirstAsync(t => t.InvoiceNo == checkout.InvoiceNo);
        Assert.Equal(TransactionStatus.Pending, txn.Status);
    }

    [Fact]
    public async Task SavedCardFlow_DoPaymentThenInquiry_MarksSucceeded()
    {
        await using var db = NewDb();
        var service = NewService(db);
        var checkout = await service.CheckoutAsync(new CheckoutRequest(1, 1, 1), Guid.NewGuid().ToString());
        Assert.Equal(1, _provider.DoPaymentCalls);
        Assert.Null(checkout.RedirectUrl);
        var txn = await service.GetTransactionAsync(checkout.InvoiceNo);
        Assert.Equal("Succeeded", txn.Status);
    }

    [Fact]
    public async Task PendingInquiryCode_KeepsTransactionPending_UntilFinalNotification()
    {
        await using var db = NewDb();
        var service = NewService(db);
        var checkout = await service.CheckoutAsync(new CheckoutRequest(1, 1, null), Guid.NewGuid().ToString());

        await service.ApplyResultAsync(new PaymentResult(
            checkout.InvoiceNo, 19.90m, "SGD", "0001", "Transaction is pending", "CC", null, null, null));

        var stillPending = await db.Transactions.AsNoTracking().FirstAsync(t => t.InvoiceNo == checkout.InvoiceNo);
        Assert.Equal(TransactionStatus.Pending, stillPending.Status);

        var jwt = _provider.BuildNotification(checkout.InvoiceNo, success: true);
        await service.HandleNotificationAsync(jwt);

        var finalized = await db.Transactions.AsNoTracking().FirstAsync(t => t.InvoiceNo == checkout.InvoiceNo);
        Assert.Equal(TransactionStatus.Succeeded, finalized.Status);
    }

    [Fact]
    public async Task Notification_WithMismatchedAmount_IsRejected()
    {
        await using var db = NewDb();
        var service = NewService(db);
        var checkout = await service.CheckoutAsync(new CheckoutRequest(1, 1, null), Guid.NewGuid().ToString());

        await Assert.ThrowsAsync<ValidationException>(() => service.ApplyResultAsync(
            new PaymentResult(checkout.InvoiceNo, 99.99m, "SGD", "0000", "Success", "CC", null, "ref", null)));

        var txn = await db.Transactions.AsNoTracking().FirstAsync(t => t.InvoiceNo == checkout.InvoiceNo);
        Assert.Equal(TransactionStatus.Pending, txn.Status);
    }

    [Fact]
    public void Jwt_RoundTrip_AndTamperDetection()
    {
        var jwt = JwtHs256.Sign(new { invoiceNo = "INV1", amount = 19.90m }, "secret");
        var payload = JwtHs256.Verify(jwt, "secret");
        Assert.Equal("INV1", payload.GetProperty("invoiceNo").GetString());
        Assert.Throws<ValidationException>(() => JwtHs256.Verify(jwt, "wrong-secret"));
    }

    public void Dispose() => _connection.Dispose();
}

public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable("RUN_INTEGRATION_TESTS"), "true", StringComparison.OrdinalIgnoreCase))
            Skip = "Set RUN_INTEGRATION_TESTS=true with MySQL and Redis running (docker compose up -d mysql redis).";
    }
}

public class MySqlRedisConcurrencyTests
{
    private static string MySqlConnection =>
        Environment.GetEnvironmentVariable("TEST_MYSQL_CONNECTION")
        ?? "Server=127.0.0.1;Port=3306;Database=rezerv;User=rezerv;Password=rezerv";

    private static string RedisConnection =>
        Environment.GetEnvironmentVariable("TEST_REDIS_CONNECTION") ?? "127.0.0.1:6379";

    private static DbContextOptions<AppDbContext> BuildMySqlOptions() =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(MySqlConnection, ServerVersion.AutoDetect(MySqlConnection))
            .Options;

    [IntegrationFact]
    public async Task TenParallelCheckouts_RealMySqlAndRedis_CreateExactlyOneTransactionAndOneProviderCall()
    {
        var dbOptions = BuildMySqlOptions();
        await using (var setup = new AppDbContext(dbOptions))
            await setup.Database.MigrateAsync();

        await using var redis = await ConnectionMultiplexer.ConnectAsync(RedisConnection);
        var distributedLock = new RedisDistributedLock(redis);
        var provider = new CountingProvider();
        var key = $"it-{Guid.NewGuid():N}";
        var request = new CheckoutRequest(1, 1, null);

        var tasks = Enumerable.Range(0, 10).Select(async _ =>
        {
            await using var db = new AppDbContext(dbOptions);
            var service = new CheckoutService(db, provider, distributedLock, new CheckoutOptions());
            return await service.CheckoutAsync(request, key);
        });
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.Equal(results[0].InvoiceNo, r.InvoiceNo));
        Assert.All(results, r => Assert.Equal(results[0].RedirectUrl, r.RedirectUrl));
        await using var verify = new AppDbContext(dbOptions);
        Assert.Equal(1, await verify.Transactions.CountAsync(t => t.IdempotencyKey == key));
        Assert.Equal(1, provider.TokenCalls);
    }

    [IntegrationFact]
    public async Task RedisLock_BlocksSecondOwner_AndReleasesOnlyByOwner()
    {
        await using var redis = await ConnectionMultiplexer.ConnectAsync(RedisConnection);
        var distributedLock = new RedisDistributedLock(redis);
        var lockKey = $"lock:test:{Guid.NewGuid():N}";

        await using var first = await distributedLock.TryAcquireAsync(lockKey, TimeSpan.FromSeconds(10));
        Assert.NotNull(first);

        var second = await distributedLock.TryAcquireAsync(lockKey, TimeSpan.FromSeconds(10));
        Assert.Null(second);

        await first.DisposeAsync();

        await using var third = await distributedLock.TryAcquireAsync(lockKey, TimeSpan.FromSeconds(10));
        Assert.NotNull(third);
    }
}
