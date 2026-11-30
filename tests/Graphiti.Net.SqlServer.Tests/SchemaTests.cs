namespace Graphiti.SqlServer.Tests;

using Microsoft.Data.SqlClient;

[Collection(SqlServerFixtureGroup.Name)]
public sealed class SchemaTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    [Fact]
    public async Task The_schema_script_runs_two_times_and_refuses_another_embedding_dimension()
    {
        // The fixture already ran the script one time.
        await Driver.BuildIndicesAndConstraintsAsync(cancellationToken: Ct);
        await Driver.BuildIndicesAndConstraintsAsync(deleteExisting: true, Ct);

        var other = new SqlServerDriver(Fixture.ConnectionString, 8);
        var error = await Assert.ThrowsAsync<SqlException>(() => other.BuildIndicesAndConstraintsAsync(cancellationToken: Ct));
        Assert.Equal(50002, error.Number);

        // The refused run changed nothing: the first driver still saves and reads a vector of its dimension.
        var group = NewGroup();
        var node = Entity($"{group}-n", group, embedding: Vector(1));
        await Graph.NodeSaveAsync(node, Driver, Ct);
        await Graph.NodeLoadEmbeddingsAsync(node, Driver, Ct);
        Assert.Equal(SqlServerFixture.Dimensions, node.NameEmbedding!.Count);
    }
}
