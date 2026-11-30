namespace Microsoft.Extensions.DependencyInjection;

using Graphiti;
using Graphiti.Internal;
using Graphiti.SqlServer;
using Microsoft.Extensions.Options;

/// <summary>The registration of the SQL Server driver of Graphiti.</summary>
public static class GraphitiSqlServerBuilderExtensions
{
    /// <summary>
    /// Gives Graphiti a driver for SQL Server 2025 or Azure SQL Database that it builds from
    /// <see cref="SqlServerOptions"/>. Options with no <see cref="SqlServerOptions.ConnectionString"/> fail at the
    /// first resolution of <c>IGraphiti</c>, and at startup under the generic host. Call
    /// <c>BuildIndicesAndConstraintsAsync</c> one time to create the tables and the indexes.
    /// </summary>
    /// <param name="builder">The builder of <c>AddGraphiti</c>.</param>
    /// <param name="configure">An action that sets the options.</param>
    /// <returns>The builder.</returns>
    public static IGraphitiBuilder AddSqlServer(this IGraphitiBuilder builder, Action<SqlServerOptions> configure)
    {
        const string NoConnectionStringMessage = "SqlServerOptions.ConnectionString must have a value.";
        ArgumentNullException.ThrowIfNull(configure);
        var registration = GraphitiRegistration.Of(builder);
        builder.Services.AddOptions<SqlServerOptions>()
            .Configure(configure)
            .Validate(o => !string.IsNullOrWhiteSpace(o.ConnectionString), NoConnectionStringMessage)
            .Validate(o => o.EmbeddingDimensions is null or (>= 1 and <= 1998), "SqlServerOptions.EmbeddingDimensions must be from 1 to 1998.")
            .ValidateOnStart();
        registration.Driver = services =>
        {
            var options = services.GetRequiredService<IOptions<SqlServerOptions>>().Value;
            var connectionString = options.ConnectionString ?? throw new InvalidOperationException(NoConnectionStringMessage);
            var dimensions = options.EmbeddingDimensions
                ?? services.GetRequiredService<IOptions<GraphitiOptions>>().Value.Embedding.Dimensions;
            var driver = new SqlServerDriver(connectionString, dimensions);
            driver.Store.FullTextWaitMilliseconds = checked(Math.Max(0, options.FullTextWaitSeconds) * 1000);
            return driver;
        };
        return builder;
    }
}
