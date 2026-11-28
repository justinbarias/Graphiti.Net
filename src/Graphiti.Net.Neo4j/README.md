# Graphiti.Net.Neo4j

Graphiti.Net.Neo4j is the Neo4j driver for [Graphiti.Net](https://www.nuget.org/packages/Graphiti.Net).
Graphiti.Net is a .NET 10 port of [Graphiti](https://github.com/getzep/graphiti), the temporal context graph library by Zep.

This is a preview. The port follows Graphiti 0.32.0. Graphiti.Net is an independent project, and Zep does not maintain or endorse it.
This package needs the same version of Graphiti.Net, and NuGet installs that version for you.

## Install

```bash
dotnet add package Graphiti.Net.Neo4j --prerelease
```

## Use

Register Graphiti with your chat client and your embedding generator, add the Neo4j driver, and resolve `IGraphiti` from the service provider of your host.
Graphiti builds no index at start, so call `BuildIndicesAndConstraintsAsync` once.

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
        .AddNeo4j(options =>
        {
            options.Uri = "bolt://localhost:7687";
            options.User = "neo4j";
            options.Password = "your-password";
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

## More

- [Source code and documentation](https://github.com/justinbarias/Graphiti.Net)
- [Quickstart example](https://github.com/justinbarias/Graphiti.Net/tree/main/examples/Quickstart)
- [Security policy](https://github.com/justinbarias/Graphiti.Net/blob/main/SECURITY.md)

Apache-2.0. See the files NOTICE and THIRD-PARTY-NOTICES.txt in this package.
