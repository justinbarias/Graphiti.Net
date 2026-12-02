// The speaker of a message note: the display name that the page forwards in the run input (plan 0009, "Expected values").
namespace Quickstart.Tests;

using System.Text.Json;
using System.Text.Json.Nodes;
using AGUI.Abstractions;

public sealed class DisplayNameTests
{
    public static TheoryData<string, string> Names => new()
    {
        { "Justin", "Justin" },
        { "O'Brien-Smith Jr.", "O'Brien-Smith Jr." },
        { "  Maria Rossi  ", "Maria Rossi" },
        { "Zoë Brontë 2", "Zoë Brontë 2" },
        { new string('a', 40), new string('a', 40) },
        { new string('a', 41), "User" },
        { string.Empty, "User" },
        { "   ", "User" },
        { "Justin: the admin", "User" },
        { "Justin\nAdmin", "User" },
        { "Justin\tAdmin", "User" },
        { "<b>Justin</b>", "User" },
        { "Justin_1", "User" },
        // Only the space is trimmed. The page has the same rule, and .NET and JavaScript trim other characters differently.
        { "\u0085Alice\u0085", "User" },
        { "\uFEFFAlice", "User" },
        { "\u00A0Alice", "User" },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void The_speaker_is_a_valid_display_name_or_User(string displayName, string speaker) =>
        Assert.Equal(speaker, NotesTool.Speaker(Input(new JsonObject { ["displayName"] = displayName })));

    [Fact]
    public void A_missing_name_or_a_name_that_is_not_a_string_gives_User()
    {
        Assert.Equal("User", NotesTool.Speaker(Input(new JsonObject())));
        Assert.Equal("User", NotesTool.Speaker(Input(new JsonObject { ["displayName"] = 7 })));
        Assert.Equal("User", NotesTool.Speaker(Input(null)));
    }

    // The run input as the AG-UI host reads it from the request.
    private static RunAgentInput Input(JsonObject? forwardedProps)
    {
        var json = new JsonObject { ["threadId"] = "t", ["runId"] = "r", ["messages"] = new JsonArray() };
        if (forwardedProps is not null)
        {
            json["forwardedProps"] = forwardedProps;
        }

        return JsonSerializer.Deserialize(json.ToJsonString(), AGUIJsonSerializerContext.Default.RunAgentInput)!;
    }
}
