using System.Data.Common;

namespace Obelisk.Plugins.Database;

public sealed class SqlDatabase
{
    private readonly DbDataSource _source;
    internal SqlDatabase(DbDataSource source) => _source = source;
    internal ValueTask CloseAsync() => _source.DisposeAsync();

    public async Task<int> ExecuteAsync(string sql, IReadOnlyDictionary<string, object?>? parameters = null,
        CancellationToken token = default)
    {
        await using var connection = await _source.OpenConnectionAsync(token);
        return await new SqlSession(connection, null).ExecuteAsync(sql, parameters, token);
    }

    public async Task<List<T>> QueryAsync<T>(string sql, Func<DbDataReader, T> map,
        IReadOnlyDictionary<string, object?>? parameters = null, CancellationToken token = default)
    {
        await using var connection = await _source.OpenConnectionAsync(token);
        return await new SqlSession(connection, null).QueryAsync(sql, map, parameters, token);
    }

    public async Task PingAsync(CancellationToken token = default) =>
        await QueryAsync("SELECT 1", row => row.GetValue(0), token: token);

    public async Task TransactionAsync(Func<SqlSession, CancellationToken, Task> work,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var connection = await _source.OpenConnectionAsync(token);
        await using var transaction = await connection.BeginTransactionAsync(token);
        await work(new SqlSession(connection, transaction), token);
        token.ThrowIfCancellationRequested();
        // Disposal rolls back uncommitted work. Once started, let commit finish.
        await transaction.CommitAsync(CancellationToken.None);
    }
}

public sealed class SqlSession
{
    private readonly DbConnection _connection;
    private readonly DbTransaction? _transaction;

    internal SqlSession(DbConnection connection, DbTransaction? transaction)
    {
        _connection = connection;
        _transaction = transaction;
    }

    private void Bind(DbCommand command, string sql, IReadOnlyDictionary<string, object?>? parameters)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);
        command.CommandText = sql;
        command.Transaction = _transaction;
        if (parameters == null) return;
        foreach (var (name, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
    }

    public async Task<int> ExecuteAsync(string sql, IReadOnlyDictionary<string, object?>? parameters = null,
        CancellationToken token = default)
    {
        await using var command = _connection.CreateCommand();
        Bind(command, sql, parameters);
        return await command.ExecuteNonQueryAsync(token);
    }

    public async Task<List<T>> QueryAsync<T>(string sql, Func<DbDataReader, T> map,
        IReadOnlyDictionary<string, object?>? parameters = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        await using var command = _connection.CreateCommand();
        Bind(command, sql, parameters);
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<T>();
        while (await reader.ReadAsync(token)) rows.Add(map(reader));
        return rows;
    }
}
