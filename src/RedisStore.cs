using StackExchange.Redis;

namespace Obelisk.Plugins.Database;

public sealed class RedisStore
{
    private readonly ConnectionMultiplexer _connection;
    private readonly IDatabase _database;

    internal RedisStore(ConnectionMultiplexer connection)
    {
        _connection = connection;
        _database = connection.GetDatabase();
    }

    internal ValueTask CloseAsync() => _connection.DisposeAsync();

    private static RedisKey Key(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return "obelisk:" + key;
    }

    public Task<TimeSpan> PingAsync() => _database.PingAsync();
    public async Task<string?> GetAsync(string key) => (string?)await _database.StringGetAsync(Key(key));

    public Task<bool> SetAsync(string key, string value, TimeSpan? expiry = null, bool onlyIfAbsent = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (expiry.HasValue && expiry.Value < TimeSpan.FromMilliseconds(1))
            throw new ArgumentOutOfRangeException(nameof(expiry));
        return _database.StringSetAsync(Key(key), value, expiry, when: onlyIfAbsent ? When.NotExists : When.Always);
    }

    public Task<long> IncrementAsync(string key, long amount = 1) =>
        _database.StringIncrementAsync(Key(key), amount);
    public Task<bool> DeleteAsync(string key) => _database.KeyDeleteAsync(Key(key));
}
