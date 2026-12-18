using FluentAssertions;
using Loadout.Cli.Commands;
using Loadout.Core.Delivery;
using Loadout.Core.Git;
using Loadout.Core.Teams;
using Loadout.Models.Delivery;
using Loadout.Models.Projects;
using Loadout.Models.Results;
using Loadout.Models.Tasks;
using Loadout.Models.Teams;
using Loadout.Tests.Fakes;
using Loadout.Tests.Unit;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// The daemon's side of a team's queue: starting the next item in an open
/// window, reading how it went, landing it, noticing its merge, and saying
/// what the window did.
/// </summary>
/// <remarks>
/// Against a real queue file, a real task list and real schedules; git, gh,
/// the processes and the run journal are doubles, because the thing under test
/// is what the queue does with what they say.
/// </remarks>
public sealed class TeamQueueDriverTests : IDisposable
{
    private readonly TemporaryWorkspace _space = new();
    private readonly QueueService _queues;
    private readonly ScheduleService _schedules;
    private readonly Journal _journal = new();
    private readonly FakeGit _git;
    private readonly StubProcessLauncher _launcher = new("https://github.com/o/website/pull/42\n");
    private readonly FakeProcessInspector _processes = new();
    private string _state = "OPEN";
    private readonly Clock _clock = new(Local(0, 23));
    private readonly LandingService _landings;
    private readonly TeamQueueDriver _driver;
    private readonly List<string> _said = [];
    private readonly List<(string Title, string Detail)> _told = [];

    public TeamQueueDriverTests()
    {
        var repository = _space.Scratch("website");

        _queues = new QueueService(_space.Paths, _space.Yaml);
        _schedules = new ScheduleService(_space.Paths, _space.Yaml);
        _git = new FakeGit(repository) { AllowPush = true };
        _git.Commits["refs/remotes/origin/HEAD"] = "abc123";
        _landings = new LandingService(_space.Paths, _space.Yaml, _clock);

        _launcher.Answering = request => request.Arguments is ["pr", "view", ..]
            ? new Loadout.Platform.Abstractions.ProcessOutcome(0, $"{{\"state\":\"{_state}\"}}", string.Empty)
            : null;
        _driver = new TeamQueueDriver(
            _queues, _schedules, _space.Tasks, _journal, new FakeProjects("website", repository), _git,
            _launcher, _processes, new FixedHosts(new GhRepositoryHost(_launcher, new StubResolver("gh"))), _landings,
            Delivery(new GhRepositoryHost(_launcher, new StubResolver("gh"))), _space.Workspace,
            _space.Paths, _clock);
    }

    public void Dispose() => _space.Dispose();

    private DeliveryService Delivery(IRepositoryHost host) =>
        new(_landings, new FakeProjects("website", _space.Scratch("website")), _git, new FixedHosts(host),
            new LocalSquash(new StubProcessLauncher(string.Empty), new StubResolver("git")), _space.Tasks, _clock);

    private int StateReads => _launcher.Requests.Count(one => one.Arguments is ["pr", "view", ..]);

    private static DateTimeOffset Local(int day, int hour)
    {
        var at = DateTime.Today.AddDays(day).AddHours(hour);

        return new DateTimeOffset(at, TimeZoneInfo.Local.GetUtcOffset(at));
    }

    private async Task ReadyAsync(
        bool draftPullRequests = false, string queueMode = "", string itemMode = "", string projectMode = "")
    {
        (await _space.Workspace.WriteProjectAsync(new ProjectManifest
        {
            Slug = "website",
            Name = "website",
            Delivery = new ProjectDelivery { PrMode = projectMode },
        })).Succeeded.Should().BeTrue();
        await _space.Tasks.DeclareAsync(
            "website", "login", TaskState.Open, "nigel", "Fix the login", doneWhen: ["the suite passes"]);

        (await _schedules.SaveAsync(new TeamSchedule
        {
            Id = "queue-builders",
            Team = "builders",
            Kind = TeamSchedule.QueueKind,
            At = new TimeOnly(22, 0),
            Length = TimeSpan.FromHours(8),
            Autonomy = "supervised",
        })).Succeeded.Should().BeTrue();

        (await _queues.UpdateAsync("builders", queue =>
        {
            queue.Items.Add(new QueueItem { Task = "login", Project = "website", PrMode = itemMode });
            queue.Settings.DraftPullRequests = draftPullRequests;
            queue.Settings.PrMode = queueMode;

            return null;
        })).Succeeded.Should().BeTrue();
    }

    private Task PassAsync(bool firing = true) =>
        _driver.PassAsync(firing, _said.Add, (title, detail) =>
        {
            _told.Add((title, detail));

            return Task.CompletedTask;
        }, CancellationToken.None);

    private async Task<TeamQueue> QueueAsync() => (await _queues.LoadAsync("builders")).Value!;

    private async Task<TaskItem> TaskAsync() =>
        (await _space.Tasks.ListAsync("website")).Value!.Single(one => one.Id == "login");

    [Fact]
    public async Task In_an_open_window_the_next_item_starts_as_its_own_process_in_its_own_worktree()
    {
        await ReadyAsync();

        await PassAsync();

        var started = _launcher.Background!;
        started.Arguments.Should().ContainInOrder("team", "run", "builders", "Fix the login");
        started.Arguments.Should().ContainInOrder("--project", "website", "--task", "login");
        started.Arguments.Should().Contain(["--work-in", "--non-interactive"]);
        started.Arguments.Should().ContainInOrder("--autonomy", "supervised");

        var queue = await QueueAsync();
        queue.Items.Should().BeEmpty();
        queue.WindowOpened.Should().Be(Local(0, 22));

        var run = queue.Runs.Single();
        run.Pid.Should().Be(5151);
        run.Branch.Should().StartWith("queue/login-");
        run.Worktree.Should().Contain(run.Branch.Replace('/', '-'));
        started.WorkingDirectory.Should().Be(run.Worktree);
    }

    [Fact]
    public async Task A_prerequisite_whose_capability_is_now_there_closes_and_what_waited_starts_in_the_same_pass()
    {
        var repository = _space.Scratch("website");
        var projects = new FakeProjects("website", repository);
        var profiles = new Loadout.Core.Capabilities.CapabilityProfiles(
            _space.Workspace,
            _space.Yaml,
            new NoGitHub(),
            _ => Task.FromResult(Loadout.Core.Triggers.TriggerCredential.Missing),
            _clock);
        var offers = new Loadout.Core.Capabilities.CapabilityOffers(profiles, projects, _space.Tasks, _journal, _space.Workspace, _space.Yaml, _clock);
        var driver = new TeamQueueDriver(
            _queues, _schedules, _space.Tasks, _journal, projects, _git,
            _launcher, _processes, new FixedHosts(new GhRepositoryHost(_launcher, new StubResolver("gh"))), _landings,
            Delivery(new GhRepositoryHost(_launcher, new StubResolver("gh"))), _space.Workspace,
            _space.Paths, _clock, offers: offers);

        await ReadyAsync();

        var accepted = await offers.AcceptAsync(projects.Resolution, "login", Loadout.Core.Capabilities.CapabilityChecks.Ci, null, null, "nigel");

        accepted.Succeeded.Should().BeTrue(accepted.Error);

        Directory.CreateDirectory(Path.Combine(repository, ".github", "workflows"));
        await File.WriteAllTextAsync(Path.Combine(repository, ".github", "workflows", "ci.yml"), "on: pull_request\njobs:\n  b:\n    steps: []\n");

        await driver.PassAsync(true, _said.Add, (_, _) => Task.CompletedTask, CancellationToken.None);

        _launcher.Background.Should().NotBeNull("what it waited for is there now");
        (await _space.Tasks.ListAsync("website")).Value!.Single(task => task.Id == accepted.Value!.Prerequisite.Id).State.Should().Be(TaskState.Done);
    }

    /// <summary>A queue with no window, holding the tasks given, each ready to run.</summary>
    private async Task UnwindowedAsync(params string[] tasks)
    {
        foreach (var task in tasks)
        {
            await _space.Tasks.DeclareAsync("website", task, TaskState.Open, "nigel", $"Do {task}", doneWhen: ["the suite passes"]);
        }

        (await _queues.UpdateAsync("builders", queue =>
        {
            queue.Items.AddRange(tasks.Select(task => new QueueItem { Task = task, Project = "website" }));

            return null;
        })).Succeeded.Should().BeTrue();
    }

    [Fact]
    public async Task One_task_started_by_hand_goes_alongside_a_queued_run_in_its_own_worktree_and_leaves_the_queue()
    {
        await UnwindowedAsync("login", "other");
        (await _queues.UpdateAsync("builders", queue =>
        {
            queue.Runs.Add(new QueueRun { Task = "busy", Project = "website", State = QueueRunState.Running });

            return null;
        })).Succeeded.Should().BeTrue();

        var started = await _driver.StartAlongsideAsync("builders", new QueueItem { Task = "login", Project = "website" }, "nigel", CancellationToken.None);

        started.Succeeded.Should().BeTrue(started.Error);
        started.Value!.Branch.Should().StartWith("queue/login-");
        _launcher.Background!.Arguments.Should().ContainInOrder("--task", "login");
        _launcher.Background.Arguments.Should().Contain(["--work-in", "--non-interactive"]);
        _launcher.Background.WorkingDirectory.Should().Be(started.Value.Worktree);

        var queue = await QueueAsync();
        queue.Items.Select(one => one.Task).Should().Equal(["other"], "a task started by hand does not run twice");
        queue.Runs.Single(one => one.Task == "login").Should().Match<QueueRun>(one => one.Alongside && one.Pid == 5151);

        var again = await _driver.StartAlongsideAsync("builders", new QueueItem { Task = "login", Project = "website" }, "nigel", CancellationToken.None);

        again.Failed.Should().BeTrue("a second press while the first run is going starts nothing");
        again.Error.Should().Contain("already has a run going");
    }

    [Fact]
    public async Task A_batch_started_by_hand_starts_only_what_was_picked_one_at_a_time_and_ends_when_all_have_started()
    {
        await UnwindowedAsync("login", "picked", "also");
        _processes.MarkLive(_launcher.Started.Pid, _launcher.Started.StartedAt);
        (await _queues.UpdateAsync("builders", queue =>
        {
            queue.Drain = new QueueDrain { Tasks = ["website/picked", "website/also"], By = "nigel", StartedUtc = _clock.GetUtcNow() };

            return null;
        })).Succeeded.Should().BeTrue();

        await PassAsync();

        var queue = await QueueAsync();
        queue.Runs.Should().ContainSingle().Which.Task.Should().Be("picked", "the first picked, and nothing outside the batch");
        queue.Items.Select(one => one.Task).Should().Equal("login", "also");

        await PassAsync();

        (await QueueAsync()).Runs.Should().ContainSingle("one at a time: 'picked' is still going");

        await PassAsync(firing: false);

        (await QueueAsync()).Drain.Should().NotBeNull("a paused daemon starts nothing and ends nothing");

        (await _queues.UpdateAsync("builders", one =>
        {
            one.Runs[0].State = QueueRunState.Met;
            one.Runs[0].Landed = true;

            return null;
        })).Succeeded.Should().BeTrue();

        await PassAsync();
        await PassAsync();

        queue = await QueueAsync();
        queue.Runs.Select(one => one.Task).Should().Equal("picked", "also");
        queue.Items.Select(one => one.Task).Should().Equal(["login"], "what was not picked waits for its window");
        queue.Drain.Should().BeNull("every task in the batch has started");
        _said.Should().Contain(line => line.Contains("has started all of its tasks"));
    }

    [Fact]
    public async Task A_batch_held_at_the_cap_on_runs_waiting_says_so_on_the_queue()
    {
        await UnwindowedAsync("picked");
        (await _queues.UpdateAsync("builders", queue =>
        {
            queue.Settings.HeldCap = 1;
            queue.Runs.Add(new QueueRun { Task = "asking", Project = "website", State = QueueRunState.Held, Landed = false });
            queue.Drain = new QueueDrain { Tasks = ["website/picked"], By = "nigel", StartedUtc = _clock.GetUtcNow() };

            return null;
        })).Succeeded.Should().BeTrue();

        await _driver.DrainAsync("builders", firing: true, CancellationToken.None);

        var queue = await QueueAsync();
        queue.Drain!.Waiting.Should().Contain("waiting for an answer");
        queue.Items.Should().ContainSingle("nothing started");
    }

    private sealed class NoGitHub : Loadout.Core.Triggers.IGitHubReads
    {
        public Task<Loadout.Core.Triggers.GitHubReply> GetAsync(Loadout.Core.Triggers.TriggerCredential credential, string path, string? etag, CancellationToken ct) =>
            throw new InvalidOperationException("No token, so GitHub is never asked.");
    }

    [Fact]
    public async Task A_task_whose_requirement_is_not_done_is_not_started_and_says_what_it_waits_for()
    {
        await ReadyAsync();
        await _space.Tasks.DeclareAsync("website", "ci", TaskState.Open, "nigel", "Add CI");
        (await _space.Tasks.RequireAsync("website", "login", [new TaskLink { Project = "website", Id = "ci" }], []))
            .Succeeded.Should().BeTrue();

        await PassAsync();

        _launcher.Background.Should().BeNull("an unattended run waits for what its task requires");
        (await QueueAsync()).Items.Should().ContainSingle();

        // A pass that starts nothing says nothing, as one held by 'after'
        // does; the waiting list is where the hold is shown, and why.
        var waiting = await WaitingRoom.ReadAsync(null, _space.Tasks, ["website"], _clock.Now);
        var login = waiting.Single(one => one.Id == "login");
        login.Held.Should().BeTrue();
        login.Because.Should().Be("waits for ci, which is open");
    }

    [Fact]
    public async Task Once_the_requirement_is_done_the_next_pass_starts_it()
    {
        await ReadyAsync();
        await _space.Tasks.DeclareAsync("website", "ci", TaskState.Open, "nigel", "Add CI");
        await _space.Tasks.RequireAsync("website", "login", [new TaskLink { Project = "website", Id = "ci" }], []);
        await PassAsync();

        await _space.Tasks.DeclareAsync("website", "ci", TaskState.Done, "nigel");
        await PassAsync();

        _launcher.Background!.Arguments.Should().ContainInOrder("--task", "login");
    }

    [Fact]
    public async Task A_paused_daemon_starts_nothing_but_still_marks_the_window_open()
    {
        await ReadyAsync();

        await PassAsync(firing: false);

        _launcher.Background.Should().BeNull();
        (await QueueAsync()).Items.Should().ContainSingle();
        (await QueueAsync()).WindowOpened.Should().NotBeNull();
    }

    [Fact]
    public async Task Outside_the_window_nothing_starts()
    {
        await ReadyAsync();
        _clock.Now = Local(0, 12);

        await PassAsync();

        _launcher.Background.Should().BeNull();
    }

    [Fact]
    public async Task A_run_waiting_on_a_gate_is_held_and_the_next_item_may_start()
    {
        await ReadyAsync();
        await PassAsync();

        var run = (await QueueAsync()).Runs.Single();
        _processes.MarkLive(run.Pid, run.PidStarted!.Value);
        _journal.Add(QueueSettlingTests.Summary("r1", null, finished: false, gates:
            [new PendingAsk("g", "lead", "project-lead", "Bash", "git push", _clock.Now)]) with { Started = _clock.Now });

        await _space.Tasks.DeclareAsync("website", "docs", TaskState.Open, "nigel", "Write the docs", doneWhen: ["it reads well"]);
        await _queues.UpdateAsync("builders", queue =>
        {
            queue.Items.Add(new QueueItem { Task = "docs", Project = "website" });

            return null;
        });

        await PassAsync();

        var queue = await QueueAsync();
        queue.Runs.Should().HaveCount(2);
        queue.Runs[0].State.Should().Be(QueueRunState.Held);
        queue.Runs[0].RunId.Should().Be("r1");
        queue.Runs[1].Task.Should().Be("docs");
    }

    [Fact]
    public async Task A_met_run_with_the_grant_pushes_opens_a_draft_and_leaves_the_task_blocked_pointing_at_it()
    {
        await ReadyAsync(draftPullRequests: true);
        await PassAsync();

        var run = (await QueueAsync()).Runs.Single();
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });

        await PassAsync();

        _git.Pushed.Should().Equal(run.Branch);

        var gh = _launcher.Requests.Single(one => one.Executable == "gh" && one.Arguments is ["pr", "create", ..]);
        gh.Arguments.Should().ContainInOrder("pr", "create", "--draft", "--head", run.Branch);
        gh.Arguments.Should().Contain(one => one.Contains("- the suite passes", StringComparison.Ordinal));

        var landed = (await QueueAsync()).Runs.Single();
        landed.State.Should().Be(QueueRunState.Met);
        landed.PullRequest.Should().Be("https://github.com/o/website/pull/42");
        landed.Landed.Should().BeTrue();
        _git.Removed.Should().Contain(run.Worktree);

        var task = await TaskAsync();
        task.State.Should().Be(TaskState.Blocked);
        task.History.Last().Reason.Should().Contain("Draft pull request: https://github.com/o/website/pull/42");
    }

    [Fact]
    public async Task A_met_run_without_the_grant_pushes_nothing_and_says_where_the_branch_is()
    {
        await ReadyAsync(draftPullRequests: false);
        await PassAsync();

        var run = (await QueueAsync()).Runs.Single();
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });

        await PassAsync();

        _git.Pushed.Should().BeEmpty();
        _launcher.Requests.Should().NotContain(one => one.Executable == "gh");
        (await TaskAsync()).History.Last().Reason.Should().Contain($"on branch {run.Branch}, kept on this machine");
    }

    [Fact]
    public async Task A_project_set_to_ready_opens_a_pull_request_that_is_not_a_draft()
    {
        await ReadyAsync(projectMode: "ready");
        await PassAsync();

        var run = (await QueueAsync()).Runs.Single();
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });

        await PassAsync();

        _git.Pushed.Should().Equal(run.Branch);

        var gh = _launcher.Requests.Single(one => one.Executable == "gh" && one.Arguments is ["pr", "create", ..]);
        gh.Arguments.Should().ContainInOrder("pr", "create", "--head", run.Branch);
        gh.Arguments.Should().NotContain("--draft");

        (await QueueAsync()).Runs.Single().PullRequest.Should().Be("https://github.com/o/website/pull/42");
        (await TaskAsync()).History.Last().Reason.Should().Contain("Pull request: https://github.com/o/website/pull/42");
    }

    [Fact]
    public async Task Only_the_runs_own_branch_gets_a_pull_request_and_a_node_branch_left_unmerged_waits_as_pending()
    {
        await ReadyAsync(projectMode: "ready");
        await PassAsync();

        var run = (await QueueAsync()).Runs.Single();
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with
        {
            Started = _clock.Now,
            Nodes =
            [
                new RunNode("implementer-1", "implementer", "done", 3, 1m, _clock.Now, Branch: "teams/r1/implementer-1"),
                new RunNode("implementer-2", "implementer", "done", 3, 1m, _clock.Now, Branch: "teams/r1/implementer-2"),
                new RunNode("reviewer", "reviewer", "done", 1, 0.2m, _clock.Now),
            ],
            Merged = ["teams/r1/implementer-1"],
        });

        await PassAsync();

        _git.Pushed.Should().Equal(run.Branch);
        _launcher.Requests.Where(one => one.Executable == "gh" && one.Arguments is ["pr", "create", ..]).Should().ContainSingle()
            .Which.Arguments.Should().ContainInOrder("pr", "create", "--head", run.Branch);

        var landings = (await _landings.LoadAsync("website")).Value!.Landings;
        landings.Select(one => (one.Branch, one.State, one.Node)).Should().BeEquivalentTo(
        [
            (run.Branch, LandingState.Ready, string.Empty),
            ("teams/r1/implementer-2", LandingState.Pending, "implementer-2"),
        ]);
        landings.Single(one => one.Branch == run.Branch).PullRequest.Should().Be("https://github.com/o/website/pull/42");
        landings.Single(one => one.Node == "implementer-2").Why.Should().Contain($"Not merged into {run.Branch}");
    }

    [Fact]
    public async Task A_met_run_with_no_pull_request_asked_for_leaves_its_branch_pending()
    {
        await ReadyAsync();
        await PassAsync();

        var run = (await QueueAsync()).Runs.Single();
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });

        await PassAsync();

        var landing = (await _landings.LoadAsync("website")).Value!.Landings.Should().ContainSingle().Subject;
        landing.Branch.Should().Be(run.Branch);
        landing.State.Should().Be(LandingState.Pending);
        landing.Task.Should().Be("login");
        landing.Why.Should().Contain("kept on this machine");
    }

    [Fact]
    public async Task Without_gh_the_branch_is_not_pushed_for_a_pull_request_that_could_never_open()
    {
        var driver = new TeamQueueDriver(
            _queues, _schedules, _space.Tasks, _journal, new FakeProjects("website", _space.Scratch("website")), _git,
            _launcher, _processes, new FixedHosts(new GhRepositoryHost(_launcher, new StubResolver(null))), _landings,
            Delivery(new GhRepositoryHost(_launcher, new StubResolver(null))), _space.Workspace,
            _space.Paths, _clock);

        await ReadyAsync(projectMode: "ready");
        await driver.PassAsync(true, _said.Add, (_, _) => Task.CompletedTask, CancellationToken.None);
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });

        await driver.PassAsync(true, _said.Add, (_, _) => Task.CompletedTask, CancellationToken.None);

        _git.Pushed.Should().BeEmpty();
        (await TaskAsync()).History.Last().Reason.Should().Contain("(gh) is not on PATH");
    }

    [Fact]
    public async Task The_queue_saying_none_overrides_a_project_set_to_ready_and_says_which_level_decided()
    {
        await ReadyAsync(queueMode: "none", projectMode: "ready");
        await PassAsync();
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });

        await PassAsync();

        _git.Pushed.Should().BeEmpty();
        _launcher.Requests.Should().NotContain(one => one.Executable == "gh");
        (await TaskAsync()).History.Last().Reason.Should().Contain("the queue asks for no pull request");
    }

    [Fact]
    public async Task A_queued_task_asking_for_ready_overrides_a_queue_granted_drafts()
    {
        await ReadyAsync(draftPullRequests: true, itemMode: "ready");
        await PassAsync();

        var run = (await QueueAsync()).Runs.Single();
        run.PrMode.Should().Be("ready", "the item's mode has to outlive the item, which leaves the queue when its run starts");
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });

        await PassAsync();

        _launcher.Requests.Single(one => one.Executable == "gh" && one.Arguments is ["pr", "create", ..]).Arguments.Should().NotContain("--draft");
    }

    [Fact]
    public async Task A_failed_run_blocks_the_task_with_the_run_and_the_reason_and_is_not_queued_again()
    {
        await ReadyAsync();
        await PassAsync();
        _journal.Add(QueueSettlingTests.Summary("r1", "over budget", finished: true) with { Started = _clock.Now });

        await PassAsync();

        var task = await TaskAsync();
        task.State.Should().Be(TaskState.Blocked);
        task.History.Last().Reason.Should().Be("Queued run r1 failed: over budget. Not tried again.");
        task.History.Last().By.Should().Be("team builders queue, run r1");
        (await QueueAsync()).Items.Should().BeEmpty();
        _launcher.Requests.Count(one => one == _launcher.Background).Should().Be(1, "nothing was started again");
    }

    [Fact]
    public async Task A_run_whose_process_died_is_failed_rather_than_stopping_the_queue_for_good()
    {
        await ReadyAsync();
        await PassAsync();
        _journal.Add(QueueSettlingTests.Summary("r1", null, finished: false) with { Started = _clock.Now });

        // The process the queue started is not marked live, so it has gone.
        await PassAsync();

        var run = (await QueueAsync()).Runs.Single();
        run.State.Should().Be(QueueRunState.Failed);
        run.Reason.Should().Be("stopped with the process running it");
    }

    [Fact]
    public async Task A_merged_draft_marks_its_task_done()
    {
        await ReadyAsync(draftPullRequests: true);
        await PassAsync();
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });
        await PassAsync();

        (await TaskAsync()).State.Should().Be(TaskState.Blocked);

        _state = "MERGED";
        _clock.Now += TeamQueueDriver.MergeEvery;

        await PassAsync();

        var task = await TaskAsync();
        task.State.Should().Be(TaskState.Done);
        task.History.Last().Reason.Should().Contain("pull request was merged");
        (await _landings.LoadAsync("website")).Value!.Landings.Single().State.Should().Be(LandingState.Merged);
    }

    [Fact]
    public async Task Merges_are_not_asked_about_more_often_than_every_quarter_hour()
    {
        await ReadyAsync(draftPullRequests: true);
        await PassAsync();
        _journal.Add(QueueSettlingTests.Summary("r1", "done", finished: true) with { Started = _clock.Now });
        await PassAsync();
        await PassAsync();

        var asked = StateReads;
        _clock.Now += TimeSpan.FromMinutes(5);
        await PassAsync();

        StateReads.Should().Be(asked);
    }

    [Fact]
    public async Task When_the_window_closes_it_says_once_what_it_did()
    {
        await ReadyAsync();
        await PassAsync();
        _journal.Add(QueueSettlingTests.Summary("r1", "over budget", finished: true, cost: 4m) with { Started = _clock.Now });
        await PassAsync();

        _clock.Now = Local(1, 7);
        await PassAsync();
        await PassAsync();

        _told.Should().ContainSingle();
        _told[0].Title.Should().Be("builders' queue window: 1 run(s), $4.00");
        _told[0].Detail.Should().Contain("login: blocked - over budget (run r1)");
        (await QueueAsync()).WindowOpened.Should().BeNull();
    }

    [Fact]
    public async Task A_full_held_cap_starts_nothing_more()
    {
        await ReadyAsync();
        await _queues.UpdateAsync("builders", queue =>
        {
            queue.Settings.HeldCap = 1;
            queue.Runs.Add(new QueueRun { Task = "x", Project = "website", State = QueueRunState.Held, StartedUtc = _clock.Now, Landed = false });

            return null;
        });

        await PassAsync();

        _launcher.Background.Should().BeNull();
    }

    /// <summary>A clock the test moves.</summary>
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();
    }

    /// <summary>A journal holding whatever runs the test says exist.</summary>
    private sealed class Journal : IRunJournal
    {
        private readonly List<RunSummary> _runs = [];

        public void Add(RunSummary run)
        {
            _runs.RemoveAll(one => one.RunId == run.RunId);
            _runs.Insert(0, run);
        }

        public IReadOnlyList<string> List(int limit = 20) => [.. _runs.Take(limit).Select(one => one.RunId)];

        public OperationResult<IReadOnlyList<RunEvent>> Read(string runId) =>
            OperationResult<IReadOnlyList<RunEvent>>.Fail("not kept");

        public OperationResult<RunSummary> Summarise(string runId) =>
            _runs.FirstOrDefault(one => one.RunId == runId) is { } run
                ? OperationResult<RunSummary>.Ok(run)
                : OperationResult<RunSummary>.Fail("no such run");

        public string DirectoryOf(string runId) => Path.Combine(Path.GetTempPath(), runId);

        public OperationResult<RunForgotten> Forget(string runId, bool force = false) =>
            OperationResult<RunForgotten>.Fail("not kept");
    }
}
