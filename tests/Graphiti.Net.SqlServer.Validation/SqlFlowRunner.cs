namespace Graphiti.SqlServer.Validation;

using System.Text.Json;
using System.Text.Json.Nodes;
using Graphiti.Core;
using Graphiti.Core.LlmClient;
using Graphiti.Internal;
using Graphiti.JudgeHost;
using Graphiti.JudgeHost.Core;
using Graphiti.JudgeHost.Flow;
using Graphiti.PyCompat;
using Microsoft.Data.SqlClient;
using Dict = OrderedDictionary<string, object?>;

/// <summary>
/// Runs one flow case of the judge on the SQL Server driver: the steps of <c>FlowRunner</c> of the judge host, with
/// three differences. The driver is <see cref="SqlServerDriver"/>. No query is recorded, because the driver sends
/// no Cypher. The graph dump reads the tables and gives the nodes and the edges in the form of the Neo4j dump.
/// </summary>
internal static class SqlFlowRunner
{
    private const string DefaultConnection =
        "Server=localhost,1433;Database=graphiti_judge;User Id=sa;TrustServerCertificate=True;Encrypt=True";

    internal static async ValueTask<JsonNode> RunAsync(JsonElement scenario)
    {
        var recorder = new FlowRecorder();
        List<string> groups = [scenario.GetProperty("group").GetString()!];
        if (scenario.TryGetProperty("extra_groups", out var extra))
        {
            groups.AddRange(extra.EnumerateArray().Select(g => g.GetString()!));
        }

        string? repliesPath = scenario.TryGetProperty("replies", out var replies) && replies.ValueKind == JsonValueKind.String && replies.GetString() is { Length: > 0 } name
            ? Path.Combine(Directory.GetCurrentDirectory(), "port", "judge", "replies", name + ".jsonl")
            : null;

        var driver = new SqlServerDriver(ConnectionString(), JudgeEmbedding.Dimension);

        // GRAPHITI_SQLSERVER_FULLTEXT selects the form of the full-text search (plan 0008, task 5): "exact" is the
        // exact-term form, and "free" is the FREETEXTTABLE form. With no value, the default of the driver holds.
        driver.Store.FullTextExactTerms = Environment.GetEnvironmentVariable("GRAPHITI_SQLSERVER_FULLTEXT") switch
        {
            "exact" => true,
            "free" => false,
            _ => driver.Store.FullTextExactTerms,
        };
        await PrepareDatabaseAsync(driver, groups);

        List<object?> returns = [];
        GraphitiCore? graphiti = null;
        var decoder = new FlowDecoder(Bindings.Registry, returns, () => graphiti);
        var keywords = new Dict(StringComparer.Ordinal)
        {
            ["graph_driver"] = driver,
            ["llm_client"] = new ChatClientLlmClient(
                new FlowChatClient(recorder, repliesPath),
                new LLMConfig(apiKey: "judge", model: "judge-medium", smallModel: "judge-small")),
            ["embedder"] = new EmbeddingGeneratorEmbedder(new FlowEmbeddingGenerator(recorder)),
            ["cross_encoder"] = new CrossEncoderBridge(new FlowCrossEncoder(recorder)),
        };
        if (scenario.TryGetProperty("graphiti", out var extras))
        {
            foreach (var (key, value) in (Dict)decoder.Decode(extras)!)
            {
                keywords[key] = value;
            }
        }

        graphiti = FlowCalls.Construct(keywords);

        var entries = new List<(JsonObject Entry, StepCapture Capture)>();
        List<JsonNode> missing = [];
        JsonObject graph;
        try
        {
            foreach (var step in scenario.GetProperty("steps").EnumerateArray())
            {
                var capture = recorder.Reset();
                var entry = new JsonObject { ["call"] = step.TryGetProperty("call", out var call) ? call.GetString() : "parallel" };
                var watch = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    object? value;
                    if (step.TryGetProperty("parallel", out var parallel))
                    {
                        var calls = parallel.EnumerateArray().Select(part => Bind(graphiti, part, decoder)).ToList();
                        value = await Asyncio.GatherAsync(calls.Select(c => (Func<Task<object?>>)(() => FlowCalls.InvokeAsync(c))).ToList());
                    }
                    else
                    {
                        value = await FlowCalls.InvokeAsync(Bind(graphiti, step, decoder));
                    }

                    returns.Add(value);
                    entry["ret"] = Codec.Encode(value);
                }
#pragma warning disable CA1031 // The judge host catches each exception of a step and writes its class name.
                catch (Exception error)
#pragma warning restore CA1031
                {
                    if (Environment.GetEnvironmentVariable("JUDGE_VERBOSE") is { Length: > 0 })
                    {
                        await Console.Error.WriteLineAsync(error.ToString());
                    }

                    returns.Add(null);
                    entry["error"] = FlowRunner.ErrorName(error);
                    entry["error_text"] = error.GetType().Name + ": " + error.Message;
                }

                // The time of the step, for the report of the validation script. The judge has no such key.
                entry["elapsed_ms"] = watch.ElapsedMilliseconds;
                missing.AddRange(recorder.Missing);
                entries.Add((entry, capture));
            }

            graph = await DumpGraphAsync(driver, groups);
        }
        finally
        {
            // GRAPHITI_VALIDATION_KEEP=1 leaves the data of the case in the database, to examine one case by hand.
            if (Environment.GetEnvironmentVariable("GRAPHITI_VALIDATION_KEEP") != "1")
            {
                await driver.Store.DeleteNodesByGroupIdsAsync(null, SqlServerStore.AllNodeTables, groups, CancellationToken.None);
            }
        }

        var steps = new JsonArray();
        foreach (var (entry, capture) in entries)
        {
            foreach (var (key, value) in recorder.Take(capture))
            {
                entry[key] = value?.DeepClone();
            }

            steps.Add(entry);
        }

        var result = new JsonObject
        {
            ["steps"] = steps,
            ["graph"] = graph,
            ["meta"] = new JsonObject
            {
                ["start"] = recorder.Started.IsoFormat(),
                ["end"] = PyDateTime.FromDateTimeOffset(DateTimeOffset.UtcNow).IsoFormat(),
            },
        };
        if (missing.Count > 0)
        {
            result["missing_replies"] = new JsonArray([.. missing.Select(m => m.DeepClone())]);
        }

        return result;
    }

    // The password comes from the environment, so that no file of the repository holds it.
    private static string ConnectionString()
    {
        var text = Environment.GetEnvironmentVariable("GRAPHITI_SQLSERVER_CONNECTION") ?? DefaultConnection;
        var builder = new SqlConnectionStringBuilder(text);
        if (string.IsNullOrEmpty(builder.Password) && Environment.GetEnvironmentVariable("MSSQL_SA_PASSWORD") is { Length: > 0 } password)
        {
            builder.Password = password;
        }

        return builder.ConnectionString;
    }

    private static FlowCalls.BoundCall Bind(GraphitiCore graphiti, JsonElement step, FlowDecoder decoder)
    {
        var path = step.GetProperty("call").GetString()!;
        var positional = step.TryGetProperty("args", out var args) ? decoder.Decode(args) : new List<object?>();
        var keywords = step.TryGetProperty("kwargs", out var kwargs) ? decoder.Decode(kwargs) : new Dict();
        return FlowCalls.Bind(
            graphiti,
            path,
            positional as List<object?> ?? throw new InvalidCastException("argument after * must be a list"),
            keywords as Dict ?? throw new InvalidCastException("argument after ** must be a mapping"));
    }

    // An empty database of its own, with the schema. The judge host does the same on Neo4j.
    private static async Task PrepareDatabaseAsync(SqlServerDriver driver, List<string> groups)
    {
        await driver.BuildIndicesAndConstraintsAsync();
        await driver.Store.DeleteNodesByGroupIdsAsync(null, SqlServerStore.AllNodeTables, groups, CancellationToken.None);
        var counts = await driver.Db.QueryAsync(
            null,
            "SELECT (SELECT COUNT_BIG(*) FROM graphiti.entity_node) + (SELECT COUNT_BIG(*) FROM graphiti.episodic_node) "
            + "+ (SELECT COUNT_BIG(*) FROM graphiti.community_node) + (SELECT COUNT_BIG(*) FROM graphiti.saga_node) AS nodes",
            [],
            CancellationToken.None);
        if ((long)counts[0]["nodes"]! != 0)
        {
            throw new InvalidOperationException(
                "The validation database holds nodes outside the groups of this case. It needs a database of its own.");
        }
    }

    private static async Task<JsonObject> DumpGraphAsync(SqlServerDriver driver, List<string> groups)
    {
        var db = driver.Db;
        var inGroups = "IN (SELECT [value] COLLATE Latin1_General_100_BIN2 FROM OPENJSON(@groups))";
        SqlParameter[] Groups() => [SqlServerDb.Json("groups", groups)];

        var nodes = new JsonArray();
        foreach (var r in await db.QueryAsync(
            null,
            "SELECT n.uuid, n.name, n.group_id, n.summary, n.created_at, n.labels AS [labels$json], n.attributes AS [attributes$json], "
            + $"CAST(n.name_embedding AS nvarchar(max)) AS [name_embedding$json] FROM graphiti.entity_node AS n WHERE n.group_id {inGroups}",
            Groups(),
            CancellationToken.None))
        {
            var labels = ((List<object?>)r["labels"]!).Cast<string>().ToList();
            var props = new Dict
            {
                ["uuid"] = r["uuid"],
                ["name"] = r["name"],
                ["group_id"] = r["group_id"],
                ["summary"] = r["summary"],
                ["created_at"] = r["created_at"],
                ["labels"] = labels.Cast<object?>().ToList(),
            };
            AddIfPresent(props, "name_embedding", r["name_embedding"]);
            foreach (var (key, value) in (Dict)r["attributes"]!)
            {
                props.TryAdd(key, value);
            }

            nodes.Add(Node(labels, props));
        }

        foreach (var r in await db.QueryAsync(
            null,
            "SELECT e.uuid, e.name, e.group_id, e.source, e.source_description, e.content, e.entity_edges AS [entity_edges$json], "
            + $"e.created_at, e.valid_at FROM graphiti.episodic_node AS e WHERE e.group_id {inGroups}",
            Groups(),
            CancellationToken.None))
        {
            nodes.Add(Node(["Episodic"], r));
        }

        foreach (var r in await db.QueryAsync(
            null,
            "SELECT c.uuid, c.name, c.group_id, c.summary, c.created_at, CAST(c.name_embedding AS nvarchar(max)) AS [name_embedding$json] "
            + $"FROM graphiti.community_node AS c WHERE c.group_id {inGroups}",
            Groups(),
            CancellationToken.None))
        {
            nodes.Add(Node(["Community"], WithoutNulls(r)));
        }

        foreach (var r in await db.QueryAsync(
            null,
            "SELECT s.uuid, s.name, s.group_id, s.created_at, s.summary, s.first_episode_uuid, s.last_episode_uuid, "
            + $"s.last_summarized_at, s.last_summarized_episode_valid_at FROM graphiti.saga_node AS s WHERE s.group_id {inGroups}",
            Groups(),
            CancellationToken.None))
        {
            nodes.Add(Node(["Saga"], WithoutNulls(r)));
        }

        var edges = new JsonArray();
        foreach (var r in await db.QueryAsync(
            null,
            "SELECT e.uuid, e.source_node_uuid, e.target_node_uuid, e.group_id, e.name, e.fact, e.episodes AS [episodes$json], "
            + "e.created_at, e.expired_at, e.valid_at, e.invalid_at, e.reference_time, e.attributes AS [attributes$json], "
            + "CAST(e.fact_embedding AS nvarchar(max)) AS [fact_embedding$json] FROM graphiti.entity_edge AS e "
            + $"JOIN graphiti.entity_node AS a ON a.uuid = e.source_node_uuid WHERE e.group_id {inGroups} OR a.group_id {inGroups}",
            Groups(),
            CancellationToken.None))
        {
            var props = WithoutNulls(r);
            props.Remove("attributes");
            foreach (var (key, value) in (Dict)r["attributes"]!)
            {
                props.TryAdd(key, value);
            }

            edges.Add(Edge("RELATES_TO", r, props));
        }

        foreach (var (type, table, sourceTable) in new[]
        {
            ("MENTIONS", "episodic_edge", "episodic_node"),
            ("HAS_MEMBER", "community_edge", "community_node"),
            ("HAS_EPISODE", "has_episode_edge", "saga_node"),
            ("NEXT_EPISODE", "next_episode_edge", "episodic_node"),
        })
        {
            foreach (var r in await db.QueryAsync(
                null,
                $"SELECT e.uuid, e.source_node_uuid, e.target_node_uuid, e.group_id, e.created_at FROM graphiti.{table} AS e "
                + $"JOIN graphiti.{sourceTable} AS a ON a.uuid = e.source_node_uuid WHERE e.group_id {inGroups} OR a.group_id {inGroups}",
                Groups(),
                CancellationToken.None))
            {
                edges.Add(Edge(type, r, new Dict { ["uuid"] = r["uuid"], ["group_id"] = r["group_id"], ["created_at"] = r["created_at"] }));
            }
        }

        return new JsonObject { ["nodes"] = nodes, ["edges"] = edges };
    }

    private static void AddIfPresent(Dict props, string key, object? value)
    {
        if (value is not null)
        {
            props[key] = value;
        }
    }

    // Neo4j stores no property with the value null.
    private static Dict WithoutNulls(Dict record)
    {
        var props = new Dict();
        foreach (var (key, value) in record)
        {
            AddIfPresent(props, key, value);
        }

        return props;
    }

    private static JsonObject Node(List<string> labels, Dict props) => new JsonObject
    {
        ["labels"] = Codec.Encode(labels.Order(StringComparer.Ordinal).ToList()),
        ["props"] = Codec.Encode(props),
    };

    private static JsonObject Edge(string type, Dict record, Dict props) => new JsonObject
    {
        ["type"] = Codec.Encode(type),
        ["source"] = Codec.Encode(record["source_node_uuid"]),
        ["target"] = Codec.Encode(record["target_node_uuid"]),
        ["props"] = Codec.Encode(props),
    };
}
