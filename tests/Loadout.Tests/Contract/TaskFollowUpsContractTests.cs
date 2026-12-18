using FluentAssertions;
using Xunit;

namespace Loadout.Tests.Contract;

/// <summary>
/// What an idea left for later, read through the real binary: each follow-up
/// under the task its idea became, on the list and on the task.
/// </summary>
[Collection(ContractCollection.Name)]
public sealed class TaskFollowUpsContractTests
{
    private static async Task<string> FamilyAsync(LoadoutProcess loadout)
    {
        var project = await TaskTraceContractTests.Registered(loadout, "repository");

        foreach (var words in new[]
        {
            new[] { "task", "declare", "explain-toggle", "done", "--title", "Fold Explain again" },
            ["task", "declare", "unrelated", "open", "--title", "Something else"],
            ["task", "declare", "check-other-explain", "open", "--title", "Check the other Explain", "--source", "idea:explain-toggle"],
            ["task", "declare", "explain-in-tui", "blocked", "--title", "Explain in the TUI"],
        })
        {
            var declared = await loadout.RunAsync([.. words, "--project", project]);

            declared.ExitCode.Should().Be(0, declared.StandardError);
        }

        // Recorded later, the way an older follow-up named in a note is put
        // under its idea: a source given to a task that had none.
        var sourced = await loadout.RunAsync(
            "task", "declare", "explain-in-tui", "blocked", "--source", "idea:explain-toggle", "--project", project);

        sourced.ExitCode.Should().Be(0, sourced.StandardError);

        return project;
    }

    [BuiltCliFact]
    public async Task Task_list_says_what_each_follow_up_sits_under_and_how_many_are_open()
    {
        using var loadout = new LoadoutProcess();
        var project = await FamilyAsync(loadout);

        var listed = await loadout.RunAsync("task", "list", "--all", "--project", project, "--json");

        listed.ExitCode.Should().Be(0, listed.StandardError);

        var tasks = listed.Json().GetProperty("tasks").EnumerateArray()
            .ToDictionary(one => one.GetProperty("id").GetString()!);

        tasks["explain-toggle"].GetProperty("followUps").GetInt32().Should().Be(2);
        tasks["check-other-explain"].GetProperty("parent").GetString().Should().Be("explain-toggle");
        tasks["explain-in-tui"].GetProperty("parent").GetString().Should().Be("explain-toggle");
        tasks["unrelated"].TryGetProperty("parent", out _).Should().BeFalse("--json leaves a null out");

        var text = await loadout.RunAsync("task", "list", "--all", "--project", project);

        text.ExitCode.Should().Be(0, text.StandardError);
        text.StandardOutput.Should().Contain("2 follow-ups open");

        var lines = text.StandardOutput.Split('\n');
        var parent = Array.FindIndex(lines, line => line.Contains("explain-toggle") && !line.Contains("follow-up"));
        var child = Array.FindIndex(lines, line => line.Contains("check-other-explain"));

        child.Should().BeGreaterThan(parent);
        lines[child].Should().StartWith("  ", "a follow-up is indented under its parent");
    }

    [BuiltCliFact]
    public async Task Task_show_lists_a_task_s_follow_ups_and_names_a_follow_up_s_parent()
    {
        using var loadout = new LoadoutProcess();
        var project = await FamilyAsync(loadout);

        var parent = await loadout.RunAsync("task", "show", "explain-toggle", "--project", project, "--json");

        parent.ExitCode.Should().Be(0, parent.StandardError);
        parent.Json().GetProperty("followUps").EnumerateArray()
            .Select(one => one.GetProperty("id").GetString())
            .Should().BeEquivalentTo(["check-other-explain", "explain-in-tui"]);

        var child = await loadout.RunAsync("task", "show", "check-other-explain", "--project", project);

        child.ExitCode.Should().Be(0, child.StandardError);
        child.StandardOutput.Should().Contain("Follow-up of").And.Contain("explain-toggle");
    }
}
