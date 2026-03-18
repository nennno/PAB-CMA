using System.Data;
using Dapper;
using Microsoft.Data.SqlClient;

namespace PAB.CMA;

public interface IConnectionFactory
{
    IDbConnection Create();
}

public class SqlConnectionFactory : IConnectionFactory
{
    private readonly string _connectionString;
    public SqlConnectionFactory(string connectionString) => _connectionString = connectionString;
    public IDbConnection Create() => new SqlConnection(_connectionString);
}

public interface IClickDbExecutor
{
    Task ExecuteInTransactionAsync(Func<IDbConnection, IDbTransaction, Task> action, CancellationToken ct);
}

public class DapperClickDbExecutor : IClickDbExecutor
{
    private readonly IConnectionFactory _factory;

    public DapperClickDbExecutor(IConnectionFactory factory)
    {
        _factory = factory;
    }

    public async Task ExecuteInTransactionAsync(Func<IDbConnection, IDbTransaction, Task> action, CancellationToken ct)
    {
        await using var conn = (SqlConnection)_factory.Create();
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await action(conn, tx);
            await tx.CommitAsync(ct);
        }
        catch
        {
            try { await tx.RollbackAsync(ct); } catch {}
            throw;
        }
    }
}
