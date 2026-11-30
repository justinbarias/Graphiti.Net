namespace Graphiti.SqlServer.Tests;

using Graphiti.Core;
using Graphiti.Core.Driver;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;

/// <summary>
/// The SQL Server of the tests: the container of <c>spikes/sqlserver</c> on <c>localhost,1433</c>, and the database
/// <c>graphiti_tests</c>. The fixture makes the database when it does not exist, and it applies the schema one time.
/// <c>GRAPHITI_SQLSERVER_CONNECTION</c> gives a full connection string. If it is not set, <c>MSSQL_SA_PASSWORD</c> gives
/// the password of the user <c>sa</c>.
/// </summary>
public sealed class SqlServerFixture : IAsyncLifetime
{
    /// <summary>The dimension of each vector column of the test database.</summary>
    internal const int Dimensions = 1024;

    private const string DefaultConnection =
        "Server=localhost,1433;Database=graphiti_tests;User Id=sa;TrustServerCertificate=True;Encrypt=True";

    // The databases of the validation host and of the quick start. A test run must not write to them.
    private static readonly string[] ForeignDatabases = ["graphiti_judge", "graphiti_quickstart", "master", "model", "msdb", "tempdb"];

    internal string ConnectionString { get; private set; } = string.Empty;

    internal SqlServerDriver Driver { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        ConnectionString = ReadConnectionString();
        var database = new SqlConnectionStringBuilder(ConnectionString).InitialCatalog;
        if (database.Length == 0 || ForeignDatabases.Contains(database, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The tests need a database of their own, and '{database}' is not one. Use the database graphiti_tests.");
        }

        var master = new SqlConnectionStringBuilder(ConnectionString) { InitialCatalog = "master", ConnectTimeout = 10 };
        try
        {
            await using var connection = new SqlConnection(master.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "IF DB_ID(@name) IS NULL BEGIN DECLARE @sql nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(@name); EXEC (@sql); END";
            command.Parameters.Add(new SqlParameter("@name", System.Data.SqlDbType.NVarChar, 128) { Value = database });
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException ex)
        {
            throw new InvalidOperationException(
                $"SQL Server is not usable at {master.DataSource} as user '{master.UserID}'. Start the container "
                + "graphitinet-sqlserver-spike, load spikes/sqlserver/.env, then run the tests again.",
                ex);
        }

        Driver = new SqlServerDriver(ConnectionString, Dimensions);
        await Driver.BuildIndicesAndConstraintsAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string ReadConnectionString()
    {
        if (Environment.GetEnvironmentVariable("GRAPHITI_SQLSERVER_CONNECTION") is { Length: > 0 } full)
        {
            return full;
        }

        if (Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD") is not { Length: > 0 } password)
        {
            throw new InvalidOperationException(
                "The tests need a SQL Server. Set MSSQL_SA_PASSWORD (the file spikes/sqlserver/.env has it) or "
                + "GRAPHITI_SQLSERVER_CONNECTION, then run the tests again.");
        }

        return new SqlConnectionStringBuilder(DefaultConnection) { Password = password }.ConnectionString;
    }
}

[CollectionDefinition(Name)]
public sealed class SqlServerFixtureGroup : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "sql server";
}

/// <summary>
/// The base of each test class. A test gets group ids of its own with the prefix <c>t_</c>, and the end of the test
/// deletes each row of those groups.
/// </summary>
public abstract class SqlServerTest(SqlServerFixture fixture) : IAsyncLifetime
{
    private readonly List<string> groups = [];

    internal SqlServerFixture Fixture { get; } = fixture;

    internal SqlServerDriver Driver => Fixture.Driver;

    internal GraphOperationsInterface Graph => Fixture.Driver.GraphOperationsInterface!;

    internal SearchInterface Search => Fixture.Driver.SearchInterface!;

    internal static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (groups.Count > 0)
        {
            await Driver.Store.DeleteNodesByGroupIdsAsync(null, SqlServerStore.AllNodeTables, groups, CancellationToken.None);
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Writes a measured value to the output of the test. If <c>GRAPHITI_SQLSERVER_TESTS_REPORT</c> names a file, the
    /// line also goes to that file.
    /// </summary>
    internal static void Report(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("GRAPHITI_SQLSERVER_TESTS_REPORT") is { Length: > 0 } path)
        {
            File.AppendAllText(path, line + Environment.NewLine);
        }
    }

    internal string NewGroup()
    {
        var group = $"t_{Guid.NewGuid():N}";
        groups.Add(group);
        return group;
    }

    /// <summary>A word of 18 letters that no other row has. A full-text word breaker keeps it as one word.</summary>
    internal static string NewWord() =>
        "zq" + string.Concat(Guid.NewGuid().ToString("N")[..16].Select(c => (char)(c <= '9' ? 'g' + (c - '0') : c)));

    internal static PyDateTime At(string iso) => PyDateTime.FromIsoFormat(iso);

    internal static readonly PyDateTime Created = PyDateTime.FromIsoFormat("2024-03-01T10:00:00+00:00");

    /// <summary>A vector of the test dimension with the given first numbers and zero after them.</summary>
    internal static List<double> Vector(params double[] first)
    {
        var vector = new double[SqlServerFixture.Dimensions];
        first.CopyTo(vector, 0);
        return [.. vector];
    }

    internal static EntityNode Entity(string uuid, string group, string? name = null, List<double>? embedding = null, List<string>? labels = null) =>
        new()
        {
            Uuid = uuid,
            Name = name ?? uuid,
            GroupId = group,
            CreatedAt = Created,
            NameEmbedding = embedding,
            Labels = labels ?? [],
        };

    internal static EpisodicNode Episode(string uuid, string group, string content = "content") =>
        new()
        {
            Uuid = uuid,
            Name = uuid,
            GroupId = group,
            CreatedAt = Created,
            Source = EpisodeType.Message,
            SourceDescription = "chat",
            Content = content,
            ValidAt = Created,
        };

    internal static CommunityNode Community(string uuid, string group, string? name = null, List<double>? embedding = null) =>
        new() { Uuid = uuid, Name = name ?? uuid, GroupId = group, CreatedAt = Created, NameEmbedding = embedding };

    internal static SagaNode Saga(string uuid, string group) =>
        new() { Uuid = uuid, Name = uuid, GroupId = group, CreatedAt = Created };

    internal static EntityEdge Relation(
        string uuid, string group, string source, string target, string name = "RELATES", string? fact = null, List<double>? embedding = null) =>
        new()
        {
            Uuid = uuid,
            GroupId = group,
            SourceNodeUuid = source,
            TargetNodeUuid = target,
            CreatedAt = Created,
            Name = name,
            Fact = fact ?? uuid,
            FactEmbedding = embedding,
        };
}
