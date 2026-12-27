using Obelisk.Plugin;
using Obelisk.Plugins.Database;
using Xunit;

public sealed class ContainerTestAttribute : TheoryAttribute
{
    public ContainerTestAttribute()
    {
        if (Environment.GetEnvironmentVariable("OBELISK_DISPOSABLE_DATABASES") != "1")
            Skip = "Run tests/integration.sh to provision isolated databases.";
    }
}

public class DatabaseTests
{
    [Fact]
    public void LoadsWithoutDatabaseAccess()
    {
        using var host = new PluginHost(AppContext.BaseDirectory);
        host.Load(AppContext.BaseDirectory);
        Assert.Equal("database", Assert.Single(host.Plugins).Name);
    }

    [Fact]
    public async Task RejectsUseAfterShutdown()
    {
        var plugin = new DatabasePlugin();
        await plugin.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => plugin.MySql);
        Assert.Throws<ObjectDisposedException>(() => plugin.PostgreSql);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => plugin.RedisAsync());
    }

    [ContainerTest]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SqlIntegration(bool mysql)
    {
        await using var plugin = new DatabasePlugin();
        var db = mysql ? plugin.MySql : plugin.PostgreSql;
        await db.PingAsync();
        var table = "scores_" + Guid.NewGuid().ToString("N");
        await db.ExecuteAsync($"CREATE TABLE {table} (nickname VARCHAR(80), points INT)");
        try
        {
            var values = new Dictionary<string, object?> { ["name"] = "O'Brien 한글", ["points"] = 42 };
            var insert = $"INSERT INTO {table} VALUES (@name, @points)";
            await db.TransactionAsync(async (session, token) =>
            {
                Assert.Equal(1, await session.ExecuteAsync(insert, values, token));
            });
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.TransactionAsync(async (session, token) =>
            {
                await session.ExecuteAsync(insert, values, token);
                throw new InvalidOperationException("Rollback test");
            }));
            var rows = await db.QueryAsync($"SELECT nickname, points FROM {table}",
                reader => (reader.GetString(0), reader.GetInt32(1)));
            Assert.Equal(("O'Brien 한글", 42), Assert.Single(rows));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.PingAsync(new CancellationToken(true)));
        }
        finally { await db.ExecuteAsync($"DROP TABLE {table}"); }
    }

    [ContainerTest]
    [InlineData(20)]
    public async Task RedisIntegration(int count)
    {
        await using var plugin = new DatabasePlugin();
        var cache = await plugin.RedisAsync();
        Assert.Same(cache, await plugin.RedisAsync());
        await cache.PingAsync();
        var key = Guid.NewGuid().ToString("N");
        try
        {
            Assert.True(await cache.SetAsync(key, "한글", TimeSpan.FromMinutes(1)));
            Assert.False(await cache.SetAsync(key, "other", onlyIfAbsent: true));
            Assert.Equal("한글", await cache.GetAsync(key));
            Assert.True(await cache.DeleteAsync(key));
            await Task.WhenAll(Enumerable.Range(0, count).Select(_ => cache.IncrementAsync(key)));
            Assert.Equal(count.ToString(), await cache.GetAsync(key));
            await cache.SetAsync(key, "expire", TimeSpan.FromMilliseconds(100));
            await Task.Delay(300);
            Assert.Null(await cache.GetAsync(key));
        }
        finally { await cache.DeleteAsync(key); }
    }
}
