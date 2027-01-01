using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace StockAnalyzer.Core.Services.Notes;

/// <summary>
/// Provides connection leases for <c>INoteQueryService</c>, decoupling read-write GUI paths
/// from strictly unpooled read-only MCP/degraded paths.
/// </summary>
public interface INoteReadConnectionFactory
{
    // Strictly read-only route for detail on storage-aware hosts; read-only providers already qualify.
    internal INoteReadConnectionFactory ForDetailReads => this;

    ValueTask<NoteReadConnectionLease> AcquireAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Represents an acquired SQLite connection lease (or missing-database sentinel) for Note queries.
/// </summary>
public sealed class NoteReadConnectionLease : IAsyncDisposable
{
    public SqliteConnection? Connection { get; }

    public long SchemaVersion { get; }

    public bool IsWritable { get; }

    public bool IsDatabaseMissing { get; }

    public NoteReadConnectionLease(
        SqliteConnection? connection,
        long schemaVersion,
        bool isWritable,
        bool isDatabaseMissing)
    {
        Connection = connection;
        SchemaVersion = schemaVersion;
        IsWritable = isWritable;
        IsDatabaseMissing = isDatabaseMissing;
    }

    public ValueTask DisposeAsync()
    {
        return Connection is not null ? Connection.DisposeAsync() : ValueTask.CompletedTask;
    }
}
