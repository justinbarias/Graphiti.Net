# Graphiti.Net

Graphiti.Net is a .NET 10 port of [Graphiti](https://github.com/getzep/graphiti), the temporal context graph library by Zep.
It builds a graph of entities and facts from episodes of text. Each fact has dates that tell when it was true.

This is a preview. The port follows Graphiti 0.32.0. Graphiti.Net is an independent project, and Zep does not maintain or endorse it.
The public surface can still change between previews.

This package holds the core: the `IGraphiti` interface, the options, the search types, and the registration with dependency injection.
It uses a chat client and an embedding generator of `Microsoft.Extensions.AI`, which your application supplies.
It needs a graph driver. The package [Graphiti.Net.Neo4j](https://www.nuget.org/packages/Graphiti.Net.Neo4j) is the driver for Neo4j.

## Install

```bash
dotnet add package Graphiti.Net --prerelease
```

## Use

Register Graphiti and a driver, then resolve `IGraphiti`. The README of the Neo4j package shows the registration.
This sample adds one episode and searches for facts.

```csharp
using Graphiti;

static async Task RunAsync(IGraphiti graphiti)
{
    await graphiti.BuildIndicesAndConstraintsAsync();

    await graphiti.AddEpisodeAsync(new EpisodeInput
    {
        Name = "note-1",
        Content = "Alice joined Acme on 1 March 2026.",
        SourceDescription = "example",
        ReferenceTime = DateTimeOffset.UtcNow,
        Source = EpisodeType.Text,
    });

    var facts = await graphiti.SearchAsync("Where does Alice work?");
    foreach (var fact in facts)
    {
        Console.WriteLine($"{fact.Fact} (valid from {fact.ValidAt})");
    }
}
```

## More

- [Source code and documentation](https://github.com/justinbarias/Graphiti.Net)
- [Quickstart example](https://github.com/justinbarias/Graphiti.Net/tree/main/examples/Quickstart)
- [Security policy](https://github.com/justinbarias/Graphiti.Net/blob/main/SECURITY.md)

Apache-2.0. See the files NOTICE and THIRD-PARTY-NOTICES.txt in this package.
