using MySqlConnector;
using Npgsql;
using Obelisk.Plugin;
using StackExchange.Redis;

namespace Obelisk.Plugins.Database;

/// <summary>One server-owned instance. Only requested providers are initialized.</summary>
public sealed class DatabasePlugin : IObeliskPlugin, IAsyncDisposable
{
    private readonly object _gate = new();
    private SqlDatabase? _mysql;
    private SqlDatabase? _postgres;
    private Task<RedisStore>? _redis;
    private bool _disposed;

    public void Register(PluginRegistrationContext context) => ArgumentNullException.ThrowIfNull(context);

    public SqlDatabase MySql
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _mysql ??= new SqlDatabase(new MySqlDataSourceBuilder(MySqlSettings()).Build());
            }
        }
    }

    public SqlDatabase PostgreSql
    {
        get
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                return _postgres ??= new SqlDatabase(NpgsqlDataSource.Create(PostgresSettings()));
            }
        }
    }

    public Task<RedisStore> RedisAsync(CancellationToken token = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            token.ThrowIfCancellationRequested();
            if (_redis == null || _redis.IsFaulted || _redis.IsCanceled)
                _redis = OpenRedisAsync();
            return _redis.WaitAsync(token);
        }
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException($"Set {name} on the server.");

    private static bool Local(string host) => host is "127.0.0.1" or "::1" or "localhost";

    private static string MySqlSettings()
    {
        var settings = new MySqlConnectionStringBuilder(Required("OBELISK_MYSQL"))
        {
            Pooling = true, AllowLoadLocalInfile = false, PersistSecurityInfo = false
        };
        if (!Local(settings.Server)) settings.SslMode = MySqlSslMode.VerifyFull;
        return settings.ConnectionString;
    }

    private static string PostgresSettings()
    {
        var settings = new NpgsqlConnectionStringBuilder(Required("OBELISK_POSTGRES"))
        {
            Pooling = true, IncludeErrorDetail = false, PersistSecurityInfo = false
        };
        if (!Local(settings.Host ?? "")) settings.SslMode = SslMode.VerifyFull;
        return settings.ConnectionString;
    }

    private static async Task<RedisStore> OpenRedisAsync()
    {
        var config = ConfigurationOptions.Parse(Required("OBELISK_REDIS"));
        config.AllowAdmin = false;
        config.AbortOnConnectFail = true;
        if (config.EndPoints.Count == 0) throw new InvalidOperationException("Redis endpoint required.");
        foreach (var endpoint in config.EndPoints)
        {
            var host = endpoint switch
            {
                System.Net.IPEndPoint ip => ip.Address.ToString(),
                System.Net.DnsEndPoint dns => dns.Host,
                _ => ""
            };
            if (!Local(host)) config.Ssl = true;
        }
        return new RedisStore(await ConnectionMultiplexer.ConnectAsync(config).ConfigureAwait(false));
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try
        {
            if (_mysql != null) await _mysql.CloseAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (_postgres != null) await _postgres.CloseAsync().ConfigureAwait(false);
            }
            finally
            {
                if (_redis != null)
                {
                    RedisStore? store = null;
                    try { store = await _redis.ConfigureAwait(false); }
                    catch when (_redis.IsFaulted || _redis.IsCanceled) { /* No connection was acquired. */ }
                    if (store != null) await store.CloseAsync().ConfigureAwait(false);
                }
            }
        }
    }
}
