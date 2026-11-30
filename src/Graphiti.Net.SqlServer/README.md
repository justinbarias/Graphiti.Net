# Graphiti.Net.SqlServer

Graphiti.Net.SqlServer is the SQL Server driver for [Graphiti.Net](https://www.nuget.org/packages/Graphiti.Net).
Graphiti.Net is a .NET 10 port of [Graphiti](https://github.com/getzep/graphiti), the temporal context graph library by Zep.

This is an early preview. Upstream Graphiti has no SQL Server driver, so this driver is not a port. It keeps the graph in plain tables and sends no Cypher.
Graphiti.Net is an independent project, and Zep does not maintain or endorse it.
This package needs the same version of Graphiti.Net, and NuGet installs that version for you.

## What you need

- SQL Server 2025 with full-text search installed. The driver uses the `vector` type and the full-text functions.
- A database. The driver creates its tables in the schema `graphiti` of that database.
- A host project with `InvariantGlobalization` set to `false`, which is the default. `Microsoft.Data.SqlClient` does not run in the invariant mode.

Nobody tested the driver on Azure SQL Database.

## Install

```bash
dotnet add package Graphiti.Net.SqlServer --prerelease
```

## Use

Register Graphiti with your chat client and your embedding generator, add the SQL Server driver, and resolve `IGraphiti` from the service provider of your host.
Call `BuildIndicesAndConstraintsAsync` once. It creates the tables and the indexes.

```csharp
using Graphiti;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

static void Register(IServiceCollection services, IChatClient chat, IEmbeddingGenerator<string, Embedding<float>> embeddings)
{
    services
        .AddGraphiti(options =>
        {
            options.Llm.Model = "your-chat-model";
            options.Embedding.Model = "your-embedding-model";
        })
        .UseChatClient(_ => chat)
        .UseEmbeddingGenerator(_ => embeddings)
        .AddSqlServer(options =>
        {
            options.ConnectionString = "Server=localhost,1433;Database=graphiti;User Id=your-user;Password=your-password;Encrypt=True";
        });
}

static async Task RunAsync(IServiceProvider provider)
{
    var graphiti = provider.GetRequiredService<IGraphiti>();
    await graphiti.BuildIndicesAndConstraintsAsync();

    await graphiti.AddEpisodeAsync(new EpisodeInput
    {
        Name = "note-1",
        Content = "Alice joined Acme on 1 March 2026.",
        SourceDescription = "example",
        ReferenceTime = DateTimeOffset.UtcNow,
        Source = EpisodeType.Text,
    });

    foreach (var fact in await graphiti.SearchAsync("Where does Alice work?"))
    {
        Console.WriteLine(fact.Fact);
    }
}
```

## Limits of the preview

- SQL Server adds a change to a full-text index after the write. A full-text search waits until the index holds each earlier write: about 3 seconds after a write. If the index does not hold each write after `SqlServerOptions.FullTextWaitSeconds` (30 by default), the search throws `TimeoutException`.
- The full-text rank is not the Lucene score of Neo4j, so a search can return its results in another order. A search finds only the words of the query, as in Neo4j: "shoes" does not find "shoe". Version `0.1.0-preview.2` also finds other forms of a word, and its searches can use up the memory of the server during a large ingestion.
- A full-text search finds nothing in a text with no spaces between words, for example Japanese.
- A `uuid` holds at most 255 characters and a `group_id` at most 128. Neither can end with a space.
- The schema can change in a later preview, with no migration.

The [spike report](https://github.com/justinbarias/Graphiti.Net/blob/main/docs/design-docs/sqlserver-driver-spike-report.md) has the evidence and each known limit.

## More

- [Source code and documentation](https://github.com/justinbarias/Graphiti.Net)
- [Quickstart example](https://github.com/justinbarias/Graphiti.Net/tree/main/examples/Quickstart), with the section "Run on SQL Server"
- [Security policy](https://github.com/justinbarias/Graphiti.Net/blob/main/SECURITY.md)

Apache-2.0. See the files NOTICE and THIRD-PARTY-NOTICES.txt in this package.
