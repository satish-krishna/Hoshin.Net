using System.Text.Json;
using Hoshin.Workflow.Documents;
using Xunit;

namespace Hoshin.Tests.Unit;

/// <summary>A plan task may list the public signatures its scaffold step writes; a task without the list has none.</summary>
public sealed class PlanSignaturesTests
{
    private static readonly string SkillsDir = Path.Combine(
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..")),
        "skills");

    private static PlanReadResult Read(string extraFields)
    {
        var text = $$"""
            ```jsonc
            { "layout": 2,
              "system": "demo" }
            ```

            # Plan: Signatures

            ## Tasks

            ### T1: Add the greeter

            ```jsonc
            { "id": "T1",
              "kind": "no-test", "updates": ["config/app.json"], "repo": "app"{{extraFields}} }
            ```

            #### Tests

            None.
            """;
        return TestServices.PlanReader.Read(text, "plan.md");
    }

    [Fact]
    public void Task_without_signatures_reads_as_empty()
    {
        var result = Read("");

        Assert.Empty(result.Problems);
        Assert.Empty(result.Document.Tasks[0].Signatures);
    }

    [Fact]
    public void Task_signatures_are_read_in_order()
    {
        var result = Read(""", "signatures": ["public interface IGreeter { string Greet(string name); }", "public sealed class Greeter : IGreeter"]""");

        Assert.Empty(result.Problems);
        Assert.Equal(
            ["public interface IGreeter { string Greet(string name); }", "public sealed class Greeter : IGreeter"],
            result.Document.Tasks[0].Signatures);

        using var json = JsonDocument.Parse(result.ToJson());
        var written = json.RootElement.GetProperty("document").GetProperty("tasks")[0].GetProperty("signatures");
        Assert.Equal(2, written.GetArrayLength());
    }

    [Fact]
    public void Empty_signature_string_is_a_problem()
    {
        var result = Read(""", "signatures": ["public sealed class Greeter", ""]""");

        Assert.Contains(result.Problems, p => p.Message.Contains("signatures", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("plan")]
    [InlineData("fix")]
    public void Authoring_skills_tell_the_author_when_to_list_signatures(string skill)
    {
        var text = File.ReadAllText(Path.Combine(SkillsDir, skill, "procedure.md"));

        Assert.Contains("`signatures`", text, StringComparison.Ordinal);
    }
}
