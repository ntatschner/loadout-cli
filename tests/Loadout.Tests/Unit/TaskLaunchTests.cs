using FluentAssertions;
using Loadout.Core.Tasks;
using Loadout.Models.Tasks;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// What launching a team on a task does: refused, started with warnings, or
/// pointed at the run already on it, and how a batch reads the same answer.
/// </summary>
public sealed class TaskLaunchTests
{
    private static readonly TaskItem[] List =
    [
        new() { Id = "fix-login", Title = "Fix the login", State = TaskState.Open, DoneWhen = ["The login works"] },
        new() { Id = "vague", Title = "Make it nicer", State = TaskState.Open, DoneWhen = [" "] },
        new() { Id = "shipped", Title = "Shipped", State = TaskState.Done, DoneWhen = ["x"] },
    ];

    [Fact]
    public void A_task_with_done_when_and_no_run_starts_cleanly()
    {
        var launch = TaskLaunches.Assess("FIX-LOGIN", "web", List, []);

        launch.Should().BeOfType<TaskLaunch.Allowed>()
            .Which.Warnings.Should().BeEmpty();
        launch.LeftOut.Should().BeNull("a clean start goes into a batch");
    }

    [Fact]
    public void A_task_with_no_done_when_starts_with_a_warning_and_is_left_out_of_a_batch()
    {
        var launch = TaskLaunches.Assess("vague", "web", List, []);

        launch.Should().BeOfType<TaskLaunch.Allowed>()
            .Which.Warnings.Should().ContainSingle().Which.Should().Contain("has no done-when");
        launch.LeftOut.Should().Contain("no done-when");
    }

    [Fact]
    public void What_the_old_rule_refused_is_still_refused()
    {
        var launch = TaskLaunches.Assess("shipped", "web", List, []);

        launch.Should().BeOfType<TaskLaunch.Refused>().Which.Reason.Should().Contain("is done");
        launch.LeftOut.Should().Contain("is done");
    }

    [Fact]
    public void A_run_still_going_is_offered_instead_of_a_second_one()
    {
        var launch = TaskLaunches.Assess("fix-login", "web", List, [new ExistingRun("20261209-1000-abcd", "web", "fix-login", Blocked: false)]);

        var existing = launch.Should().BeOfType<TaskLaunch.Existing>().Subject;
        existing.Run.RunId.Should().Be("20261209-1000-abcd");
        existing.Offer.Should().Contain("loadout team status 20261209-1000-abcd");
        launch.LeftOut.Should().Contain("20261209-1000-abcd", "a batch says which run it left the task to");
    }

    [Fact]
    public void A_blocked_run_is_offered_with_the_command_that_deals_with_it()
    {
        var launch = TaskLaunches.Assess("fix-login", "web", List, [new ExistingRun("r1", "WEB", "Fix-Login", Blocked: true)]);

        launch.Should().BeOfType<TaskLaunch.Existing>()
            .Which.Offer.Should().Contain("loadout team blocked show r1");
    }

    [Fact]
    public void A_run_going_is_offered_before_a_blocked_one_on_the_same_task()
    {
        var launch = TaskLaunches.Assess("fix-login", "web", List,
        [
            new ExistingRun("old", "web", "fix-login", Blocked: true),
            new ExistingRun("new", "web", "fix-login", Blocked: false),
        ]);

        launch.Should().BeOfType<TaskLaunch.Existing>().Which.Run.RunId.Should().Be("new");
    }

    [Fact]
    public void A_run_on_the_same_task_id_in_another_project_does_not_count()
    {
        TaskLaunches.Assess("fix-login", "web", List, [new ExistingRun("r1", "api", "fix-login", Blocked: false)])
            .Should().BeOfType<TaskLaunch.Allowed>();
    }

    [Fact]
    public void Runs_to_check_are_those_going_on_a_task_and_those_blocked_with_a_dead_one_counted_once()
    {
        var going = Summary("going", running: true, task: "fix-login");
        var finished = Summary("finished", running: false, task: "fix-login");
        var noTask = Summary("free", running: true, task: null);
        var dead = Summary("dead", running: true, task: "vague");

        var runs = TaskLaunches.From(
            [going, finished, noTask, dead],
            [new Loadout.Core.Teams.BlockedRun(
                dead, "dead", Loadout.Core.Teams.BlockedCap.None, null, 1,
                new Loadout.Core.Teams.BlockedSuggestion(Loadout.Core.Teams.BlockedAction.CarryOn, "", ""), [], null)]);

        runs.Should().BeEquivalentTo(
        [
            new ExistingRun("going", "web", "fix-login", Blocked: false),
            new ExistingRun("dead", "web", "vague", Blocked: true),
        ]);
    }

    [Fact]
    public void A_queue_run_that_has_started_and_not_yet_named_itself_counts_and_says_where_to_follow_it()
    {
        var starting = new Loadout.Models.Teams.QueueRun
        {
            Task = "fix-login", Project = "web", Branch = "queue/fix-login-1", State = Loadout.Models.Teams.QueueRunState.Running,
        };
        var ended = new Loadout.Models.Teams.QueueRun { Task = "vague", Project = "web", State = Loadout.Models.Teams.QueueRunState.Met };
        var named = new Loadout.Models.Teams.QueueRun
        {
            Task = "fix-login", Project = "web", RunId = "going", State = Loadout.Models.Teams.QueueRunState.Running,
        };

        var runs = TaskLaunches.From(
            [Summary("going", running: true, task: "fix-login")], [], [("builders", starting), ("builders", ended), ("builders", named)]);

        runs.Should().HaveCount(2, "the ended run does not count, and the named one is counted once, from its journal");

        var launch = TaskLaunches.Assess("fix-login", "web", List, [runs[1]]);

        launch.Should().BeOfType<TaskLaunch.Existing>()
            .Which.Offer.Should().Contain("already has a run starting on branch queue/fix-login-1")
            .And.Contain("loadout team queue list builders");
    }

    private static Loadout.Core.Teams.RunSummary Summary(string id, bool running, string? task) => new(
        id, $"runs/{id}", "team-for-tasks", "goal", "supervised",
        DateTimeOffset.UnixEpoch, running ? null : DateTimeOffset.UnixEpoch, running ? null : "met",
        0m, 1, [], [], [], Project: "web", Task: task);

    [Fact]
    public void A_refusal_comes_before_an_existing_run()
    {
        TaskLaunches.Assess("shipped", "web", List, [new ExistingRun("r1", "web", "shipped", Blocked: true)])
            .Should().BeOfType<TaskLaunch.Refused>();
    }

    [Fact]
    public void A_run_on_a_task_is_said_as_going_starting_or_waiting_for_you()
    {
        TaskLaunches.Said(new ExistingRun("r1", "web", "a", Blocked: false)).Should().Be("run r1 going");
        TaskLaunches.Said(new ExistingRun("r2", "web", "a", Blocked: true)).Should().Be("run r2 waiting for you");
        TaskLaunches.Said(new ExistingRun("", "web", "a", Blocked: false, Branch: "queue/a-1")).Should().Be("a run starting on queue/a-1");
    }

    [Fact]
    public void The_run_on_a_task_is_the_one_going_before_one_waiting_and_none_from_another_project()
    {
        IReadOnlyList<ExistingRun> runs =
        [
            new("waiting", "web", "a", Blocked: true),
            new("going", "web", "A", Blocked: false),
            new("elsewhere", "api", "b", Blocked: false),
        ];

        TaskLaunches.On(runs, "web", "a")!.RunId.Should().Be("going");
        TaskLaunches.On(runs, "web", "b").Should().BeNull();
    }

    [Fact]
    public void A_run_is_not_checked_against_the_queues_record_of_itself_but_is_against_every_other()
    {
        var here = Path.Combine(Path.GetTempPath(), "worktrees", "notes-1");
        IReadOnlyList<ExistingRun> runs =
        [
            new("", "web", "notes", Blocked: false, "builders", "queue/notes-1", here + Path.DirectorySeparatorChar),
            new("", "web", "notes", Blocked: false, "builders", "queue/notes-2", Path.Combine(Path.GetTempPath(), "worktrees", "notes-2")),
            new("r1", "web", "other", Blocked: false),
        ];

        TaskLaunches.Besides(runs, here).Select(run => run.Branch).Should().Equal("queue/notes-2", null);
        TaskLaunches.Besides(runs, null).Should().HaveCount(3, "a run given no worktree is checked against all of them");
    }
}
