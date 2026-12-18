using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Loadout.Tests.Contract;

/// <summary>
/// Launching a team on a task from outside the process: a task with a run
/// already on it is pointed at that run, whichever way the launch is asked for.
/// </summary>
[Collection(ContractCollection.Name)]
public sealed class TaskLaunchContractTests
{
    private const string Team = "iterating-project";
    private const string Run = "20261209-1000-a1b2";

    [BuiltCliFact]
    public async Task Team_run_for_a_task_that_already_has_a_run_going_points_at_it_and_starts_nothing()
    {
        using var loadout = new LoadoutProcess();
        var project = await TaskTraceContractTests.Registered(loadout, "repository");

        (await loadout.RunAsync(
                "task", "declare", "notes", "open", "--title", "Notes", "--done-when", "they read well", "--project", project))
            .ExitCode.Should().Be(0);

        await GoingAsync(loadout, project, "notes");

        var run = await loadout.RunAsync(
            "team", "run", Team, "Write the notes", "--project", project, "--task", "notes", "--non-interactive");

        run.ExitCode.Should().Be(13, "a run is already doing what was asked: " + run.StandardError);
        Words(run.StandardError).Should().Contain($"already has run {Run}").And.Contain($"loadout team status {Run}");
    }

    [BuiltCliFact]
    public async Task Launching_a_task_that_already_has_a_run_going_offers_that_run_and_starts_nothing()
    {
        using var loadout = new LoadoutProcess();
        var project = await TaskTraceContractTests.Registered(loadout, "repository");

        (await loadout.RunAsync(
                "task", "declare", "notes", "open", "--title", "Notes", "--done-when", "they read well", "--project", project))
            .ExitCode.Should().Be(0);

        await GoingAsync(loadout, project, "notes");

        var launch = await loadout.RunAsync("team", "launch", Team, "--task", $"{project}/notes", "--json");

        launch.ExitCode.Should().Be(13, launch.StandardError);
        var existing = launch.Json().GetProperty("existing");
        existing.GetProperty("run").GetString().Should().Be(Run);
        existing.GetProperty("offer").GetString().Should().Contain($"loadout team status {Run}");
        launch.Json().GetProperty("launched").GetBoolean().Should().BeFalse();

        var queue = await loadout.RunAsync("team", "queue", "list", Team, "--json");

        queue.Json().GetProperty("runs").GetArrayLength().Should().Be(0, "nothing was started beside the queue");
    }

    [BuiltCliFact]
    public async Task The_run_a_queue_starts_in_a_worktree_is_not_refused_by_the_queues_own_record_of_it()
    {
        // Found by trying it for real: the queue records the run as starting
        // before the process it starts has named itself, and that process
        // then found the record, took it for another run on the task, and
        // refused, so every run the queue started ended before it began.
        using var loadout = new LoadoutProcess();
        var project = await TaskTraceContractTests.Registered(loadout, "repository");
        var worktree = Path.Combine(loadout.Home, "repository");

        (await loadout.RunAsync(
                "task", "declare", "notes", "open", "--title", "Notes", "--done-when", "they read well", "--project", project))
            .ExitCode.Should().Be(0);

        var queues = Path.Combine(await StateAsync(loadout), "teams", "queues");
        Directory.CreateDirectory(queues);
        await File.WriteAllLinesAsync(Path.Combine(queues, $"{Team}.yaml"),
        [
            "schema_version: 1",
            "items: []",
            "runs:",
            "- task: notes",
            $"  project: {project}",
            "  run_id: ''",
            "  state: Running",
            $"  started_utc: {DateTimeOffset.UtcNow.AddSeconds(-5):O}",
            "  started_by: someone",
            $"  worktree: '{worktree}'",
            "  branch: queue/notes-1",
            "  alongside: true",
        ]);

        var itself = await loadout.RunAsync(
            "team", "run", Team, "Write the notes", "--project", project, "--task", "notes",
            "--work-in", worktree, "--non-interactive", "--dry-run");

        // Past the check either way. A dry run still asks the agent launcher,
        // after every check of the command's own, so where no agent is
        // installed, as on CI, it ends there instead (5) - which only a run
        // the check let through can reach.
        itself.ExitCode.Should().BeOneOf(
            [0, 5], "the run in that worktree is the one the queue started: " + itself.StandardError);
        Words(itself.StandardError).Should().NotContain("already has a run");

        var another = await loadout.RunAsync(
            "team", "run", Team, "Write the notes", "--project", project, "--task", "notes", "--non-interactive", "--dry-run");

        another.ExitCode.Should().Be(13, "a run anywhere else on the task is a second run: " + another.StandardError);
    }

    [BuiltCliFact]
    public async Task A_tasks_row_says_which_run_is_going_on_it_and_no_other_row_does()
    {
        using var loadout = new LoadoutProcess();
        var project = await TaskTraceContractTests.Registered(loadout, "repository");

        foreach (var id in new[] { "notes", "quiet" })
        {
            (await loadout.RunAsync("task", "declare", id, "open", "--title", $"Do {id}", "--project", project))
                .ExitCode.Should().Be(0);
        }

        await GoingAsync(loadout, project, "notes");

        var listed = await loadout.RunAsync("task", "list", "--project", project, "--json");

        listed.ExitCode.Should().Be(0, listed.StandardError);
        var rows = listed.Json().GetProperty("tasks").EnumerateArray().ToDictionary(row => row.GetProperty("id").GetString()!);
        var run = rows["notes"].GetProperty("run");
        run.GetProperty("id").GetString().Should().Be(Run);
        run.GetProperty("state").GetString().Should().Be("going");
        rows["quiet"].TryGetProperty("run", out var none).Should().BeFalse("nothing is running on it, and --json leaves nulls out: " + none);

        var text = await loadout.RunAsync("task", "list", "--project", project);

        Words(text.StandardOutput).Should().Contain($"run {Run} going");
    }

    [BuiltCliFact]
    public async Task A_task_with_no_done_when_would_start_with_a_warning()
    {
        using var loadout = new LoadoutProcess();
        var project = await TaskTraceContractTests.Registered(loadout, "repository");

        (await loadout.RunAsync("task", "declare", "vague", "open", "--title", "Make it nicer", "--project", project))
            .ExitCode.Should().Be(0);

        var launch = await loadout.RunAsync("team", "launch", Team, "--task", "vague", "--project", project, "--dry-run");

        launch.ExitCode.Should().Be(0, launch.StandardError);
        Words(launch.StandardOutput).Should().Contain("has no done-when").And.Contain("would start on " + Team);
    }

    [BuiltCliFact]
    public async Task A_batch_leaves_out_each_task_with_a_run_or_no_done_when_saying_why_and_queues_the_rest_in_order()
    {
        using var loadout = new LoadoutProcess();
        var project = await TaskTraceContractTests.Registered(loadout, "repository");

        foreach (var (id, doneWhen) in new (string, string?)[] { ("second", "it reads well"), ("busy", "it is done"), ("vague", null), ("first", "it works") })
        {
            (await loadout.RunAsync(
                    [
                        "task", "declare", id, "open", "--title", $"Do {id}", "--project", project,
                        .. doneWhen is null ? (string[])[] : ["--done-when", doneWhen],
                    ]))
                .ExitCode.Should().Be(0);
        }

        await GoingAsync(loadout, project, "busy");

        var launch = await loadout.RunAsync(
            "team", "launch", Team, "--project", project,
            "--task", "second", "--task", "busy", "--task", "vague", "--task", "first", "--dry-run", "--json");

        launch.ExitCode.Should().Be(0, launch.StandardError);
        var json = launch.Json();
        json.GetProperty("queued").EnumerateArray().Select(one => one.GetString())
            .Should().Equal([$"{project}/second", $"{project}/first"], "in the order picked");

        var left = json.GetProperty("leftOut").EnumerateArray().ToList();
        left.Select(one => one.GetProperty("task").GetString()).Should().Equal("busy", "vague");
        left[0].GetProperty("run").GetString().Should().Be(Run);
        left[1].GetProperty("reason").GetString().Should().Contain("no done-when");
    }

    [BuiltCliFact]
    public async Task A_batch_where_nothing_can_start_queues_nothing_and_says_so()
    {
        using var loadout = new LoadoutProcess();
        var project = await TaskTraceContractTests.Registered(loadout, "repository");

        (await loadout.RunAsync("task", "declare", "vague", "open", "--title", "Vague", "--project", project)).ExitCode.Should().Be(0);
        (await loadout.RunAsync("task", "declare", "also", "open", "--title", "Also", "--project", project)).ExitCode.Should().Be(0);

        var launch = await loadout.RunAsync("team", "launch", Team, "--project", project, "--task", "vague", "--task", "also");

        launch.ExitCode.Should().Be(2);
        Words(launch.StandardOutput).Should().Contain("Left out 'vague'").And.Contain("Left out 'also'");
        Words(launch.StandardError).Should().Contain("nothing was queued");

        var stop = await loadout.RunAsync("team", "queue", "stop", Team);

        stop.ExitCode.Should().Be(0, stop.StandardError);
        Words(stop.StandardOutput).Should().Contain("nothing to stop");
    }

    /// <summary>Writes a run that started a few minutes ago on the task and has not finished.</summary>
    internal static async Task GoingAsync(LoadoutProcess loadout, string project, string task, string run = Run)
    {
        var directory = Path.Combine(await StateAsync(loadout), "teams", "runs", run);

        Directory.CreateDirectory(directory);

        var started = DateTimeOffset.UtcNow.AddMinutes(-3);

        await File.WriteAllLinesAsync(
            Path.Combine(directory, "journal.jsonl"),
            [JsonSerializer.Serialize(new
            {
                at = started,
                run,
                node = (string?)null,
                kind = "run.started",
                data = new { team = Team, goal = "Write the notes", project, task },
            })]);
    }

    internal static string Words(string text) =>
        string.Join(' ', text.Split((char[])[' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    private static async Task<string> StateAsync(LoadoutProcess loadout)
    {
        var doctor = await loadout.RunAsync("doctor", "--json");

        return doctor.Json()
            .GetProperty("checks")
            .EnumerateArray()
            .First(check => check.GetProperty("name").GetString() == "State")
            .GetProperty("detail")
            .GetString()!;
    }
}
