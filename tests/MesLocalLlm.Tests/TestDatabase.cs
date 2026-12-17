using System.Collections.Concurrent;
using MesLocalLlm.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MesLocalLlm.Tests;

/// <summary>
/// Shared relational SQLite database fixture for EF Core tests that exercise real
/// transactions, rollbacks, ExecuteDeleteAsync, cascade deletes, and unique indexes.
/// </summary>
internal sealed class TestDatabase : IDisposable
{
    private readonly string _connectionString;
    private readonly SqliteConnection _keepAlive;
    private readonly ConcurrentBag<SqliteConnection> _connections = [];

    public TestDatabase()
    {
        var dbName = $"mes_test_{Guid.NewGuid():N}";
        _connectionString = $"Data Source={dbName};Mode=Memory;Cache=Shared";
        _keepAlive = new SqliteConnection(_connectionString);
        _keepAlive.Open();

        using var db = CreateContext();
        db.Database.EnsureCreated();
    }

    public AppDbContext CreateContext(params IInterceptor[] interceptors)
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA foreign_keys = ON;";
            pragma.ExecuteNonQuery();
        }
        _connections.Add(conn);

        var builder = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(conn);

        if (interceptors.Length > 0)
        {
            builder.AddInterceptors(interceptors);
        }

        return new AppDbContext(builder.Options);
    }

    public void Dispose()
    {
        while (_connections.TryTake(out var conn))
        {
            conn.Dispose();
        }

        _keepAlive.Dispose();
    }
}
