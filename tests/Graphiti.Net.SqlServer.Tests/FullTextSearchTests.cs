namespace Graphiti.SqlServer.Tests;

using System.Diagnostics;
using System.Globalization;
using Graphiti.Core;
using Graphiti.Core.Search;

/// <summary>
/// A full-text index of SQL Server fills after the commit. Graphiti searches for a row directly after it saves the
/// row, so each search here runs directly after its save, with no wait in the test.
/// </summary>
[Collection(SqlServerFixtureGroup.Name)]
public sealed class FullTextSearchTests(SqlServerFixture fixture) : SqlServerTest(fixture)
{
    private static readonly SearchFilters NoFilter = new();

    [Fact]
    public async Task A_search_directly_after_the_save_finds_a_node_an_edge_an_episode_and_a_community()
    {
        var group = NewGroup();
        var (nodeWord, summaryWord, edgeWord, episodeWord, communityWord) = (NewWord(), NewWord(), NewWord(), NewWord(), NewWord());
        var (a, b) = ($"{group}-a", $"{group}-b");

        var node = Entity(a, group, name: $"Alice {nodeWord} of Wonderland");
        node.Summary = $"A summary with {summaryWord} in it.";
        await Graph.NodeSaveAsync(node, Driver, Ct);
        Assert.Equal([a], (await Search.NodeFulltextSearchAsync(Driver, nodeWord, NoFilter, [group], 10, Ct)).Select(n => n.Uuid));
        Assert.Equal([a], (await Search.NodeFulltextSearchAsync(Driver, summaryWord, NoFilter, [group], 10, Ct)).Select(n => n.Uuid));

        await Graph.NodeSaveAsync(Entity(b, group), Driver, Ct);
        await Graph.EdgeSaveAsync(Relation($"{group}-edge", group, a, b, "KNOWS", $"Alice met Bob at the {edgeWord} party."), Driver, Ct);
        Assert.Equal([$"{group}-edge"], (await Search.EdgeFulltextSearchAsync(Driver, edgeWord, NoFilter, [group], 10, Ct)).Select(e => e.Uuid));

        await Graph.EpisodicNodeSaveAsync(Episode($"{group}-episode", group, $"user: do you know {episodeWord}?"), Driver, Ct);
        Assert.Equal(
            [$"{group}-episode"],
            (await Search.EpisodeFulltextSearchAsync(Driver, episodeWord, NoFilter, [group], 10, Ct)).Select(e => e.Uuid));

        await Graph.CommunityNodeSaveAsync(Community($"{group}-community", group, name: $"The {communityWord} club"), Driver, Ct);
        Assert.Equal(
            [$"{group}-community"],
            (await Search.CommunityFulltextSearchAsync(Driver, communityWord, [group], 10, Ct)).Select(c => c.Uuid));

        // A word that no row has, and a query with no word.
        Assert.Empty(await Search.NodeFulltextSearchAsync(Driver, NewWord(), NoFilter, [group], 10, Ct));
        Assert.Empty(await Search.NodeFulltextSearchAsync(Driver, "\"\" ?!", NoFilter, [group], 10, Ct));
    }

    [Fact]
    public async Task Fifty_searches_each_directly_after_the_save_of_a_new_node_find_the_node()
    {
        const int Runs = 50;
        var group = NewGroup();
        var found = 0;
        var times = new List<double>();
        for (var run = 0; run < Runs; run++)
        {
            var word = NewWord();
            var uuid = $"{group}-{run.ToString("D2", CultureInfo.InvariantCulture)}";
            await Graph.NodeSaveAsync(Entity(uuid, group, name: $"node {word} of run {run}"), Driver, Ct);

            var watch = Stopwatch.StartNew();
            var hits = await Search.NodeFulltextSearchAsync(Driver, word, NoFilter, [group], 10, Ct);
            times.Add(watch.Elapsed.TotalMilliseconds);
            if (hits.Count == 1 && hits[0].Uuid == uuid)
            {
                found++;
            }
        }

        times.Sort();
        var median = (times[(Runs / 2) - 1] + times[Runs / 2]) / 2;
        Report(string.Create(
            CultureInfo.InvariantCulture,
            $"full-text after a single save: {found} of {Runs} searches found the new node, search time median {median:F0} ms, maximum {times[^1]:F0} ms, minimum {times[0]:F0} ms"));
        Assert.Equal(Runs, found);
    }

    [Fact]
    public async Task A_search_directly_after_a_bulk_save_of_500_nodes_finds_each_sample_node()
    {
        const int Count = 500;
        var group = NewGroup();
        var words = Enumerable.Range(0, Count).Select(_ => NewWord()).ToList();
        var nodes = Enumerable.Range(0, Count)
            .Select(i => Entity($"{group}-{i.ToString("D3", CultureInfo.InvariantCulture)}", group, name: $"bulk node {words[i]}"))
            .ToList();

        await Driver.TransactionAsync(tx => Driver.EntityNodeOps.SaveBulkAsync(Driver, nodes, tx, cancellationToken: Ct), Ct);

        var found = 0;
        var times = new List<double>();
        int[] samples = [0, 124, 249, 374, 499];
        foreach (var i in samples)
        {
            var watch = Stopwatch.StartNew();
            var hits = await Search.NodeFulltextSearchAsync(Driver, words[i], NoFilter, [group], 10, Ct);
            times.Add(watch.Elapsed.TotalMilliseconds);
            if (hits.Count == 1 && hits[0].Uuid == nodes[i].Uuid)
            {
                found++;
            }
        }

        Report(string.Create(
            CultureInfo.InvariantCulture,
            $"full-text after a bulk save of {Count} nodes: {found} of {samples.Length} sample searches found the node, search times in ms {string.Join(", ", times.Select(t => t.ToString("F0", CultureInfo.InvariantCulture)))}"));
        Assert.Equal(samples.Length, found);
    }

    [Fact]
    public async Task Twenty_searches_at_the_same_time_each_find_the_node()
    {
        var group = NewGroup();
        var word = NewWord();
        var uuid = $"{group}-node";
        await Graph.NodeSaveAsync(Entity(uuid, group, name: $"shared {word}", embedding: Vector(1)), Driver, Ct);

        var fullText = Enumerable.Range(0, 20)
            .Select(_ => Search.NodeFulltextSearchAsync(Driver, word, NoFilter, [group], 10, Ct))
            .ToList();
        var results = await Task.WhenAll(fullText);
        Assert.All(results, hits => Assert.Equal([uuid], hits.Select(n => n.Uuid)));

        var similarity = Enumerable.Range(0, 20)
            .Select(_ => Search.NodeSimilaritySearchAsync(Driver, Vector(1), NoFilter, [group], 10, 0.5, Ct))
            .ToList();
        results = await Task.WhenAll(similarity);
        Assert.All(results, hits => Assert.Equal([uuid], hits.Select(n => n.Uuid)));
    }

    [Fact]
    public async Task The_default_form_finds_only_the_words_of_the_query_and_the_free_text_form_adds_word_forms()
    {
        var group = NewGroup();
        var (one, many, other) = ($"{group}-one", $"{group}-many", $"{group}-other");
        await Driver.EntityNodeOps.SaveBulkAsync(
            Driver,
            [Entity(one, group, name: "a red shoe"), Entity(many, group, name: "two red shoes"), Entity(other, group, name: "a blue hat")],
            null,
            cancellationToken: Ct);

        // The default form is the exact-term form: it finds only the words of the query.
        Assert.True(Driver.Store.FullTextExactTerms);
        Assert.Equal([many], (await Search.NodeFulltextSearchAsync(Driver, "shoes", NoFilter, [group], 10, Ct)).Select(n => n.Uuid));
        Assert.Equal([one], (await Search.NodeFulltextSearchAsync(Driver, "shoe", NoFilter, [group], 10, Ct)).Select(n => n.Uuid));

        // A driver of its own, so that the form holds for this test only. FREETEXTTABLE adds the word forms of each
        // word of the query, so "shoes" also finds "shoe".
        var free = new SqlServerDriver(Fixture.ConnectionString, SqlServerFixture.Dimensions);
        free.Store.FullTextExactTerms = false;
        var forms = await free.SearchInterface!.NodeFulltextSearchAsync(free, "shoes", NoFilter, [group], 10, Ct);
        Assert.Equal(new[] { many, one }.Order(), forms.Select(n => n.Uuid).Order());

        // The words of the query are joined with OR, and a quotation mark in the query is not a part of a word.
        var either = await Search.NodeFulltextSearchAsync(Driver, "\"hat\" shoes ?!", NoFilter, [group], 10, Ct);
        Assert.Equal(new[] { many, other }.Order(), either.Select(n => n.Uuid).Order());
        Assert.Empty(await Search.NodeFulltextSearchAsync(Driver, "\"\" ?!", NoFilter, [group], 10, Ct));

        // A character between two words that the word breaker cuts at does not make a phrase of them: one of the
        // words is enough, as in Lucene. A comma between two digits and a point inside a word do not cut.
        async Task<List<string>> Found(string query) =>
            (await Search.NodeFulltextSearchAsync(Driver, query, NoFilter, [group], 10, Ct)).Select(n => n.Uuid).Order().ToList();
        Assert.Equal([other], await Found("hat/nothing"));
        Assert.Equal(new[] { many, other }.Order(), await Found("(hat),shoes;nothing"));
        Assert.Equal([other], await Found("nothing@hat"));
        Assert.Empty(await Found("hat.nothing"));
        Assert.Empty(await Found("1,000"));
    }
}
