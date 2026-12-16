using FluentAssertions;
using Loadout.Agents.Teams;
using Loadout.Models.Agents;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// The line a run's journal keeps for what a node is doing, read from the
/// tool it called.
/// </summary>
public sealed class TeamProgressDescribeTests
{
    [Fact]
    public void A_tool_call_is_told_by_its_name_and_target()
    {
        TeamRunner.Progress.Describe(new HeadlessToolUse("", "Read", """{"file_path":"calc/__init__.py"}""", false))
            .Should().Be("Read calc/__init__.py");
    }

    [Fact]
    public void The_structured_report_is_told_as_writing_the_report()
    {
        // Claude Code's tool for a schema-bound answer. A real run's story
        // read "lead was working: StructuredOutput", a name nobody watching
        // has any reason to know.
        TeamRunner.Progress.Describe(new HeadlessToolUse("", "StructuredOutput", """{"status":"done"}""", false))
            .Should().Be("writing its report");
    }
}
