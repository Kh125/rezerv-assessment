using System.Collections.Concurrent;
using Rezerv.Application;
using StackExchange.Redis;

namespace Rezerv.Infrastructure;

public class RedisDistributedLock(IConnectionMultiplexer redis) : IDistributedLock
{
    private const string ReleaseScript =
        "if redis.call('get', KEYS[1]) == ARGV[1] then return redis.call('del', KEYS[1]) else return 0 end";

    public async Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default)
    {
        var db = redis.GetDatabase();
        var token = Guid.NewGuid().ToString("N");
        var acquired = await db.StringSetAsync(key, token, ttl, When.NotExists);
        return acquired ? new Handle(db, key, token) : null;
    }

    private sealed class Handle(IDatabase db, string key, string token) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await db.ScriptEvaluateAsync(ReleaseScript, [key], [token]); }
            catch (RedisException) { /* Lock TTL will expire it; don't fail a completed checkout. */ }
        }
    }
}

public class RedisCache(IConnectionMultiplexer redis) : ICache
{
    public async Task<string?> GetAsync(string key, CancellationToken ct = default)
    {
        var value = await redis.GetDatabase().StringGetAsync($"cache:{key}");
        return value.HasValue ? value.ToString() : null;
    }

    public async Task SetAsync(string key, string value, TimeSpan ttl, CancellationToken ct = default) =>
        await redis.GetDatabase().StringSetAsync($"cache:{key}", value, ttl);
}

public class InMemoryDistributedLock : IDistributedLock
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan ttl, CancellationToken ct = default)
    {
        var semaphore = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        return Task.FromResult<IAsyncDisposable?>(
            semaphore.Wait(0) ? new Handle(semaphore) : null);
    }

    private sealed class Handle(SemaphoreSlim semaphore) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            semaphore.Release();
            return ValueTask.CompletedTask;
        }
    }
}
