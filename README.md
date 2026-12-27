# Obelisk Database 1.0.0-alpha.1

Optional server-side plugin for the Obelisk 1.0 contract (>=1.0.0, <1.1.0). Tested against the 1.0.0-beta engine checkout. Use .NET 10 with Obelisk-Engine in a sibling directory or set ObeliskSource to its absolute path. Otherwise restore requires a feed with Obelisk.Plugin 1.0.0-beta.

## Run the integration suite

With Docker, Bash, OpenSSL and the .NET 10 SDK installed, run these commands from a common parent directory. Skip the clone step for any checkout you already have.

```sh
git clone --branch feature/v1.0.0 https://github.com/SquareBracket-GitHub/Obelisk-Engine.git
git clone https://github.com/SquareBracket-GitHub/Obelisk-Database.git
cd Obelisk-Database
bash tests/integration.sh
```

The suite starts temporary databases on loopback and exercises SQL writes, rollback, Redis expiry and concurrent increments. No production credentials are needed.

## Add to a game server

From a sibling server project directory, run the following command.

```sh
dotnet add reference ../Obelisk-Database/src/Obelisk.Plugins.Database.csproj
```

This is an optional dependency. Vanilla does not bundle it. A server can also reference [Network](https://github.com/SquareBracket-GitHub/Obelisk-Network) for transport. Authorize each operation in the server before accessing player data.

## Server setup

Reference [the project](src/Obelisk.Plugins.Database.csproj) from the server. Keep one DatabasePlugin instance for the host lifetime. The plugin opens providers on demand. Registering the manifest alone creates no connections. For typed calls keep the instance you create. When passing that instance to PluginHost.Add, let the host dispose it. For a standalone service use await using as below.

Inject only the required environment variables into the server process. Use a dedicated application account and keep secrets out of logs and client builds.

| Variable | Format | Access |
| --- | --- | --- |
| OBELISK_MYSQL | MySqlConnector connection string | db.MySql |
| OBELISK_POSTGRES | Npgsql connection string | db.PostgreSql |
| OBELISK_REDIS | StackExchange.Redis configuration string | await db.RedisAsync() |

Remote SQL hosts use VerifyFull and remote Redis endpoints use TLS. Provision a trusted certificate for the service hostname. Local tests use loopback. The server owns authorization, SQL templates and key selection.

## Check connectivity

Set the environment variables for the providers you plan to use through the server's secret manager. Use the corresponding driver format, for example `Host=db.example.com;Database=game;Username=game_service;Password=<secret>` for PostgreSQL. Replace the placeholders at deployment time.

```csharp
using Obelisk.Plugins.Database;

await using var db = new DatabasePlugin();
await db.PostgreSql.PingAsync();
await db.MySql.PingAsync();
var cache = await db.RedisAsync();
await cache.PingAsync();
```

Keep only the calls for configured providers. The examples below share the same server-owned instance.

## Read a score and cache it

This example assumes an existing players table with an integer score. Derive playerId from an authorized server session.

```csharp
var sql = db.PostgreSql; // or db.MySql
var argsByName = new Dictionary<string, object?> { ["id"] = playerId };
var scores = await sql.QueryAsync(
    "SELECT score FROM players WHERE id = @id",
    row => row.GetInt32(0), argsByName);
if (scores.Count == 1)
{
    await cache.SetAsync($"score:{playerId}", scores[0].ToString(), TimeSpan.FromMinutes(1));
}
```

Use ExecuteAsync for writes. TransactionAsync passes a session bound to one connection. Await each operation sequentially inside the callback. A successful callback commits. An exception or cancellation before commit rolls back. Keep engine frame callbacks free of synchronous database waits.

```csharp
await sql.TransactionAsync(async (session, token) =>
{
    var changed = await session.ExecuteAsync(
        "UPDATE players SET score = score + 1 WHERE id = @id", argsByName, token);
    if (changed != 1) throw new InvalidOperationException("Expected one player.");
});
```

Use the provider's SQL dialect and supply user values through parameters. Bound query results with pagination. Redis keys receive the prefix `obelisk:`. GetAsync returns null for a missing key. SetAsync supports expiry and onlyIfAbsent. IncrementAsync updates a counter atomically. DeleteAsync removes one key. Each provider offers PingAsync. SQL transactions cover one provider only. Avoid replaying writes after an uncertain commit result.

## Use Redis independently

```csharp
var key = $"session:{playerId}";
bool created = await cache.SetAsync(key, "active", TimeSpan.FromMinutes(10), onlyIfAbsent: true);
string? state = await cache.GetAsync(key);
long visits = await cache.IncrementAsync($"visits:{playerId}");
await cache.DeleteAsync(key);
```

A missing key returns null. A conditional write returns false when the key already exists.

## Verification

Run `dotnet test` for plugin loading and disposal. Run `bash tests/integration.sh` with Docker, Bash and OpenSSL to include live database checks. The script creates disposable MySQL 8.4, PostgreSQL 16 and Redis 7.4 containers on random loopback ports, sets test-only connection variables and cleans up the containers and their anonymous volumes. Reserve the OBELISK_DISPOSABLE_DATABASES switch for that script.
