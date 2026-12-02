// The two groups of the example (plan 0009, decisions 6 and 19): a notes group that is the law group, or that a database
// takes as the law group, stops the example before any read, write, or delete.
namespace Quickstart.Tests;

public sealed class SettingsTests
{
    [Theory]
    [InlineData("online-safety-act-2021", "online-safety-notes")]
    [InlineData("law_1", "notes-1")]
    public void Two_plain_group_names_that_differ_pass(string law, string notes) =>
        Settings.ValidateGroups(law, notes);

    [Theory]
    // The same group, and two names that SQL Server takes as the same group.
    [InlineData("law", "law")]
    [InlineData("law", "LAW")]
    [InlineData("law", "law ")]
    [InlineData("law ", "notes")]
    [InlineData("law", " law")]
    [InlineData("law", "")]
    [InlineData("law", "notes\t")]
    [InlineData("law", "no tes")]
    [InlineData("law", "notes;drop")]
    [InlineData("l\u00E4w", "notes")]
    public void An_equal_group_or_a_name_with_another_character_stops_the_example(string law, string notes) =>
        Assert.Throws<QuickstartException>(() => Settings.ValidateGroups(law, notes));
}
