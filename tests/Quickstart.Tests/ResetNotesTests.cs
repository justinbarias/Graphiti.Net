// The command reset-notes: it deletes the notes group and nothing else.
namespace Quickstart.Tests;

using Graphiti;
using Graphiti.E2E.Tests;

// The command reads its answer from Console.In and prints to Console.Out, which are one object for the process.
[Collection(ConsoleOutputGroup.Name)]
public sealed class ResetNotesTests
{
    [Fact]
    public async Task Reset_notes_deletes_the_notes_group_and_leaves_a_second_group_whole()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        await using var law = new GraphitiScope(NotesScript.Reply);
        var settings = NotesServer.TestSettings(law.Group, notes.Group);
        await notes.Graphiti.BuildIndicesAndConstraintsAsync(cancellationToken: ct);
        await law.Graphiti.AddEpisodeAsync(Episode("Acme Pty Ltd provides a social media service."), new AddEpisodeOptions { GroupId = law.Group }, ct);
        var tool = new NotesTool(notes.Graphiti, settings, new FixedClock(NotesServer.Now), Microsoft.Extensions.Logging.Abstractions.NullLogger<NotesTool>.Instance);
        await tool.RememberAsync(NotesTool.TextForm, "Acme Pty Ltd runs a social media service.", ct);
        await tool.RememberAsync(NotesTool.TextForm, "Acme Pty Ltd received a removal notice.", ct);
        var lawBefore = await CountsAsync(law);
        Assert.True(await notes.CountAsync("MATCH (n) WHERE n.group_id = $g RETURN count(n) AS c") >= 5);
        Assert.True(lawBefore.Nodes > 0);

        var input = Console.In;
        var output = Console.Out;
        using var answer = new StringReader("yes\n");
        using var printed = new StringWriter();
        Console.SetIn(answer);
        Console.SetOut(printed);
        try
        {
            await Commands.ResetNotesAsync(settings);
        }
        finally
        {
            Console.SetIn(input);
            Console.SetOut(output);
        }

        Assert.Contains($"group '{notes.Group}'", printed.ToString(), StringComparison.Ordinal);
        Assert.Contains("Done. 2 episodes and", printed.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, await notes.CountAsync("MATCH (n) WHERE n.group_id = $g RETURN count(n) AS c"));
        Assert.Equal(0, await notes.CountAsync("MATCH ()-[r]->() WHERE r.group_id = $g RETURN count(r) AS c"));
        Assert.Equal(lawBefore, await CountsAsync(law));
    }

    [Fact]
    public async Task Reset_notes_deletes_nothing_without_the_word_yes()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var notes = new GraphitiScope(NotesScript.Reply);
        var settings = NotesServer.TestSettings("law-" + notes.Group, notes.Group);
        await notes.Graphiti.BuildIndicesAndConstraintsAsync(cancellationToken: ct);
        var tool = new NotesTool(notes.Graphiti, settings, new FixedClock(NotesServer.Now), Microsoft.Extensions.Logging.Abstractions.NullLogger<NotesTool>.Instance);
        await tool.RememberAsync(NotesTool.TextForm, "Acme Pty Ltd runs a social media service.", ct);
        var before = await notes.CountAsync("MATCH (n) WHERE n.group_id = $g RETURN count(n) AS c");

        var input = Console.In;
        var output = Console.Out;
        using var answer = new StringReader("y\n");
        using var printed = new StringWriter();
        Console.SetIn(answer);
        Console.SetOut(printed);
        try
        {
            await Commands.ResetNotesAsync(settings);
        }
        finally
        {
            Console.SetIn(input);
            Console.SetOut(output);
        }

        Assert.Contains("Nothing was deleted.", printed.ToString(), StringComparison.Ordinal);
        Assert.Equal(before, await notes.CountAsync("MATCH (n) WHERE n.group_id = $g RETURN count(n) AS c"));
    }

    internal static EpisodeInput Episode(string content) => new()
    {
        Name = "law-1",
        Content = content,
        Source = EpisodeType.Text,
        SourceDescription = "a section of the Act",
        ReferenceTime = NotesServer.Now,
    };

    internal static async Task<(long Nodes, long Episodes, long Entities, long Edges)> CountsAsync(GraphitiScope scope) => (
        await scope.CountAsync("MATCH (n) WHERE n.group_id = $g RETURN count(n) AS c"),
        await scope.CountAsync("MATCH (n:Episodic) WHERE n.group_id = $g RETURN count(n) AS c"),
        await scope.CountAsync("MATCH (n:Entity) WHERE n.group_id = $g RETURN count(n) AS c"),
        await scope.CountAsync("MATCH ()-[r]->() WHERE r.group_id = $g RETURN count(r) AS c"));
}
