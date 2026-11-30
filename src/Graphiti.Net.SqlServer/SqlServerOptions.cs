namespace Graphiti;

/// <summary>
/// The connection of the SQL Server driver that <c>AddSqlServer</c> builds. The driver needs SQL Server 2025 or
/// Azure SQL Database, with full-text search installed.
/// </summary>
public sealed class SqlServerOptions
{
    /// <summary>
    /// Gets or sets the connection string of <c>Microsoft.Data.SqlClient</c>. It must have a value. The database of
    /// the string holds the tables of Graphiti in the schema <c>graphiti</c>.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// Gets or sets the count of dimensions of an embedding, from 1 to 1998. The vector columns have this size, and
    /// the embedding generator of Graphiti must give vectors of the same size. Null uses
    /// <see cref="EmbeddingOptions.Dimensions"/>.
    /// </summary>
    public int? EmbeddingDimensions { get; set; }

    /// <summary>
    /// Gets or sets the longest time in seconds that a full-text search waits for the full-text index to hold each
    /// committed change. The default is 30. When the time passes and the index still lacks a change, the search throws
    /// <see cref="TimeoutException"/>. The value 0 turns the wait off: a search then reads what the index holds at
    /// that moment, and a row of a write just before it can be missing.
    /// </summary>
    public int FullTextWaitSeconds { get; set; } = 30;
}
