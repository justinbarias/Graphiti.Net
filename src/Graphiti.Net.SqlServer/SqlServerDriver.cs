namespace Graphiti.SqlServer;

using System.Globalization;
using System.Reflection;
using Graphiti.Core.Driver;
using Graphiti.Core.Driver.Operations;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;

/// <summary>
/// A graph driver on SQL Server 2025 or Azure SQL Database. It has no upstream class.
/// The core calls the two hook interfaces of the driver contract before it runs Cypher, and this driver gives both.
/// A Cypher text reaches this driver only from a core function that has no hook. <see cref="CypherShim"/> answers the
/// few texts that it knows, and each other text throws <see cref="NotSupportedException"/>.
/// </summary>
internal sealed class SqlServerDriver : GraphDriver
{
    private readonly SqlServerOperations operations;

    internal SqlServerDriver(string connectionString, int embeddingDimensions)
    {
        if (embeddingDimensions is < 1 or > 1998)
        {
            throw new ArgumentOutOfRangeException(nameof(embeddingDimensions), "A vector column of SQL Server holds 1 to 1998 dimensions.");
        }

        // The core reads the provider only where it builds Cypher. No Cypher of the core runs on this driver, so the
        // driver keeps the default member and the enum of the port does not change.
        Provider = GraphProvider.Neo4j;
        Database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        Db = new SqlServerDb(connectionString);
        Store = new SqlServerStore(Db, embeddingDimensions);
        EmbeddingDimensions = embeddingDimensions;
        GraphOperationsInterface = new SqlServerGraphOperations(Store);
        SearchInterface = new SqlServerSearchInterface(Store);
        operations = new SqlServerOperations(Store);
    }

    internal override string PythonName => "SqlServerDriver";

    internal SqlServerDb Db { get; }

    internal SqlServerStore Store { get; }

    internal int EmbeddingDimensions { get; }

    internal override EntityNodeOperations EntityNodeOps => operations.EntityNodes;

    internal override EpisodeNodeOperations EpisodeNodeOps => operations.EpisodeNodes;

    internal override CommunityNodeOperations CommunityNodeOps => operations.CommunityNodes;

    internal override SagaNodeOperations SagaNodeOps => operations.SagaNodes;

    internal override EntityEdgeOperations EntityEdgeOps => operations.EntityEdges;

    internal override EpisodicEdgeOperations EpisodicEdgeOps => operations.EpisodicEdges;

    internal override CommunityEdgeOperations CommunityEdgeOps => operations.CommunityEdges;

    internal override HasEpisodeEdgeOperations HasEpisodeEdgeOps => operations.HasEpisodeEdges;

    internal override NextEpisodeEdgeOperations NextEpisodeEdgeOps => operations.NextEpisodeEdges;

    internal override SearchOperations SearchOps => operations.Search;

    internal override GraphMaintenanceOperations GraphOps => operations.Graph;

    internal override async Task<(List<OrderedDictionary<string, object?>> Records, object? Summary, object? Keys)> ExecuteQueryAsync(
        string cypherQuery,
        OrderedDictionary<string, object?> parameters,
        CancellationToken cancellationToken = default)
    {
        var records = await CypherShim.RunAsync(Store, null, cypherQuery, parameters, cancellationToken);
        return (records, null, null);
    }

    internal override GraphDriverSession Session(string? database = null) => new SqlServerSession(this);

    internal override async Task TransactionAsync(Func<Transaction, Task> body, CancellationToken cancellationToken = default)
    {
        await using var session = new SqlServerSession(this);
        await session.ExecuteWriteAsync(body, cancellationToken);
    }

    // The connections belong to the pool of the client, which the process owns.
    internal override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    // The indexes are part of the schema, and a search needs them. Neo4j builds them again in the next call.
    // This driver keeps them, so the two calls together give the same end state.
    internal override Task DeleteAllIndexesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    internal override async Task BuildIndicesAndConstraintsAsync(bool deleteExisting = false, CancellationToken cancellationToken = default)
    {
        var script = SchemaScript().Replace(
            "$(EMBEDDING_DIM)",
            EmbeddingDimensions.ToString(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);

        // The script holds a session lock and cannot run in a user transaction, so it gets a connection of its own.
        await Db.ExecuteAsync(null, script, [], cancellationToken);
    }

    internal async Task HealthCheckAsync(CancellationToken cancellationToken = default) =>
        await Db.QueryAsync(null, "SELECT 1 AS ok", [], cancellationToken);

    private static string SchemaScript()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Graphiti.SqlServer.Schema.sql")
            ?? throw new InvalidOperationException("The schema script is not in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>
/// A transaction on one connection. The operations of the driver read the connection and the transaction.
/// <paramref name="limit"/> ends each statement of the transaction when the time limit of the write function passes.
/// </summary>
internal sealed class SqlServerTransaction(
    SqlServerStore store, SqlConnection connection, SqlTransaction native, CancellationToken limit = default) : Transaction
{
    internal SqlConnection Connection { get; } = connection;

    internal SqlTransaction Native { get; } = native;

    internal CancellationToken Limit { get; } = limit;

    internal override async Task RunAsync(
        string query,
        OrderedDictionary<string, object?> parameters,
        CancellationToken cancellationToken = default) =>
        await CypherShim.RunAsync(store, this, query, parameters, cancellationToken);
}

/// <summary>A session of the driver. A write function gets one transaction, which commits when the function returns.</summary>
internal sealed class SqlServerSession(SqlServerDriver driver) : GraphDriverSession
{
    public override ValueTask DisposeAsync() => ValueTask.CompletedTask;

    internal override async Task RunAsync(
        string query,
        OrderedDictionary<string, object?> parameters,
        CancellationToken cancellationToken = default) =>
        await CypherShim.RunAsync(driver.Store, null, query, parameters, cancellationToken);

    internal override Task CloseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    internal override Task ExecuteWriteAsync(Func<Transaction, Task> func, CancellationToken cancellationToken = default) =>
        WriteAsync(func, null, cancellationToken);

    internal override Task ExecuteWriteAsync(Func<Transaction, Task> func, double timeout, CancellationToken cancellationToken = default) =>
        WriteAsync(func, Limit(timeout), cancellationToken);

    /// <summary>
    /// The time limit of a write function, with the rules of the Neo4j driver: a negative number is an error, 0 is no
    /// limit, and a limit under one millisecond is one millisecond.
    /// </summary>
    private static TimeSpan? Limit(double timeout)
    {
        if (double.IsNaN(timeout) || timeout < 0)
        {
            throw new ArgumentException("Timeout must be a positive number or 0.");
        }

        if (timeout == 0)
        {
            return null;
        }

        // A timer holds at most about 49 days. A longer limit is no limit in practice.
        var milliseconds = Math.Min(Math.Max(1, Math.Round(1000 * timeout, MidpointRounding.ToEven)), uint.MaxValue - 1);
        return TimeSpan.FromMilliseconds(milliseconds);
    }

    private async Task WriteAsync(Func<Transaction, Task> func, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var limit = timeout is { } time ? new CancellationTokenSource(time) : null;
        using var linked = limit is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        var token = linked?.Token ?? cancellationToken;

        try
        {
            await using var connection = await driver.Db.OpenAsync(token);
            var native = (SqlTransaction)await connection.BeginTransactionAsync(token);
            try
            {
                // Each statement of the transaction reads the token of the limit, so a statement that waits for a
                // lock ends at the limit. Neo4j holds the limit of a transaction on the server in the same way.
                await func(new SqlServerTransaction(driver.Store, connection, native, limit?.Token ?? CancellationToken.None));
                token.ThrowIfCancellationRequested();
                await native.CommitAsync(CancellationToken.None);
            }
            catch
            {
                try
                {
                    await native.RollbackAsync(CancellationToken.None);
                }
                catch (Exception rollback) when (rollback is InvalidOperationException or SqlException)
                {
                    // The server already ended the transaction. The first error is the one to report.
                }

                throw;
            }
            finally
            {
                await native.DisposeAsync();
            }
        }
        catch (Exception e) when (
            e is OperationCanceledException or SqlException or InvalidOperationException
            && limit is { IsCancellationRequested: true }
            && !cancellationToken.IsCancellationRequested)
        {
            // The client reports a statement that the limit ended as a cancellation or as an error of the server.
            throw new TimeoutException(
                "The write transaction did not end in " + Py.Str(timeout.GetValueOrDefault().TotalSeconds) + " seconds.", e);
        }
    }
}
