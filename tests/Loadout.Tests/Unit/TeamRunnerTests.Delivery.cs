using FluentAssertions;
using Loadout.Agents.Teams;
using Loadout.Core.Git;
using Loadout.Core.Teams;
using Loadout.Models.Teams;
using Loadout.Models.Results;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// A finished run hands its work over as one branch and, where it may, a draft
/// pull request from it, rather than merging into the person's checkout.
/// </summary>
/// <remarks>
/// Ten runs on one machine merged once between them, into a <c>main</c> that
/// then disagreed with what shipped, and none reached a pull request.
/// </remarks>
public sealed partial class TeamRunnerTests
{
    /// <summary>A gated run whose gate accepts, delivered through a host that records what it opened.</summary>
    private async Task<(TeamRunOutcome Outcome, FakeGit Git, RecordingHost Host)> DeliverAsync(
        string autonomy,
        IReadOnlyList<string>? outward = null,
        Action<FakeGit>? arrange = null,
        string? projectPath = null)
    {
        var git = new FakeGit(Path.Combine(_root, "repo")) { AllowPush = true };
        arrange?.Invoke(git);

        var host = new RecordingHost();

        ScriptAGatedRun();

        var outcome = (await RunAsync(
            autonomy: autonomy, git: git, hosts: new FixedHosts(host), outward: outward, projectPath: projectPath)).Value!;

        return (outcome, git, host);
    }

    [Fact]
    public async Task A_finished_autonomous_run_given_git_push_opens_a_draft_pull_request_and_merges_nothing()
    {
        var (outcome, git, host) = await DeliverAsync("autonomous", outward: [RunDelivery.Push]);

        var branch = "teams-" + outcome.RunId + "-implementer";

        outcome.Ended.Should().Be("done");
        git.Merges.Should().BeEmpty("the person's checkout is not where a run's work goes");
        outcome.Merged.Should().BeEmpty();
        git.Pushed.Should().Equal(branch);

        var opened = host.Opened.Should().ContainSingle().Which;
        opened.Head.Should().Be(branch);
        opened.Draft.Should().BeTrue("nobody has read it yet");
        opened.Title.Should().Be("Add --since to loadout usage.");
        opened.Body.Should().Contain(outcome.RunId);

        var summary = new RunJournal(_paths).Summarise(outcome.RunId).Value!;
        summary.Delivery.Should().Be(branch);
        summary.PullRequest.Should().Be(RecordingHost.Address);
        outcome.Warnings.Should().Contain(one => one.Contains(RecordingHost.Address));
    }

    [Fact]
    public async Task An_autonomous_run_not_given_git_push_pushes_nothing_and_says_how_to_allow_it()
    {
        var (outcome, git, host) = await DeliverAsync("autonomous");

        git.Pushed.Should().BeEmpty();
        host.Opened.Should().BeEmpty();
        _console.Confirmations.Should().NotContain(one => one.StartsWith("Push ", StringComparison.Ordinal),
            "an autonomous run has nobody to ask");

        outcome.Warnings.Should().Contain(one =>
            one.Contains("'git push'") && one.Contains("team-outward-allowed") && one.Contains(RunDelivery.Command(outcome.RunId)));

        new RunJournal(_paths).Summarise(outcome.RunId).Value!.Delivery
            .Should().Be("teams-" + outcome.RunId + "-implementer", "the branch is handed over all the same");
    }

    [Fact]
    public async Task A_supervised_run_asks_before_it_pushes_and_a_no_pushes_nothing()
    {
        _console.Confirm = what => !what.StartsWith("Push ", StringComparison.Ordinal);

        var (outcome, git, host) = await DeliverAsync("supervised");

        _console.Confirmations.Should().Contain(one => one.StartsWith("Push ", StringComparison.Ordinal));
        git.Pushed.Should().BeEmpty();
        host.Opened.Should().BeEmpty();
        outcome.Warnings.Should().Contain(one => one.Contains("because you said not to"));
    }

    [Fact]
    public async Task A_supervised_run_whose_push_is_agreed_opens_the_pull_request()
    {
        var (_, git, host) = await DeliverAsync("supervised");

        git.Pushed.Should().ContainSingle();
        host.Opened.Should().ContainSingle();
    }

    [Fact]
    public async Task A_host_that_cannot_open_one_is_asked_before_anything_is_pushed()
    {
        var git = new FakeGit(Path.Combine(_root, "repo")) { AllowPush = true };
        var host = new RecordingHost { Unavailable = "The GitHub CLI is not signed in." };

        ScriptAGatedRun();

        var outcome = (await RunAsync(
            autonomy: "autonomous", git: git, hosts: new FixedHosts(host), outward: [RunDelivery.Push])).Value!;

        git.Pushed.Should().BeEmpty("a branch is never pushed for a pull request that was never going to open");
        outcome.Warnings.Should().Contain(one => one.Contains("not signed in"));
    }

    [Fact]
    public async Task A_run_that_did_not_finish_hands_its_work_over_and_opens_nothing()
    {
        var git = new FakeGit(Path.Combine(_root, "repo")) { AllowPush = true };
        var host = new RecordingHost();

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadRequests(AskImplementer()), 0.05m),
            Result(LeadRequests() with { Status = ReportStatus.Blocked, Blocker = new ReportBlocker("stuck", "help") }, 0.06m));
        _launcher.Script("role.implementer", Init("impl-1"), Result(ImplementerDone(), 0.03m));

        var outcome = (await RunAsync(
            autonomy: "autonomous", git: git, hosts: new FixedHosts(host), outward: [RunDelivery.Push])).Value!;

        outcome.Ended.Should().Be("blocked");
        git.Pushed.Should().BeEmpty();
        host.Opened.Should().BeEmpty();
        outcome.Warnings.Should().Contain(one =>
            one.Contains("ended blocked") && one.Contains("teams-" + outcome.RunId + "-implementer"));
        new RunJournal(_paths).Summarise(outcome.RunId).Value!.Delivery.Should().NotBeNull();
    }

    [Fact]
    public async Task A_run_working_in_a_tree_of_its_own_merges_into_it_as_before()
    {
        // A queued run is given a worktree with --work-in: that tree's branch
        // is its delivery branch, and the queue opens the pull request.
        var tree = Path.Combine(_root, "queue-tree");

        var (outcome, git, host) = await DeliverAsync(
            "autonomous",
            outward: [RunDelivery.Push],
            arrange: one => one.Linked.Add(new GitWorktree(tree, "queue/task-1", IsPrimary: false)),
            projectPath: tree);

        git.Merges.Should().ContainSingle();
        outcome.Merged.Should().ContainSingle();
        git.Pushed.Should().BeEmpty();
        host.Opened.Should().BeEmpty();
    }

    [Fact]
    public async Task A_team_that_asks_for_the_checkout_merges_into_it_and_opens_nothing()
    {
        var git = new FakeGit(Path.Combine(_root, "repo")) { AllowPush = true };
        var host = new RecordingHost();

        ScriptAGatedRun();

        var outcome = (await RunAsync(
            team: await CheckoutTeamAsync(), autonomy: "autonomous", git: git, hosts: new FixedHosts(host),
            outward: [RunDelivery.Push])).Value!;

        outcome.Merged.Should().ContainSingle();
        git.Pushed.Should().BeEmpty();
        host.Opened.Should().BeEmpty();
    }

    /// <summary>A host that opens every pull request asked for, at one address, and remembers each.</summary>
    private sealed class RecordingHost : IRepositoryHost
    {
        public const string Address = "https://github.com/example/repo/pull/7";

        public List<PullRequestOpening> Opened { get; } = [];

        public string? Unavailable { get; init; }

        public string Provider => RepositoryHosts.GitHub;

        public bool OpensPullRequests => true;

        public Task<string?> UnavailableAsync(string repository, CancellationToken ct = default) =>
            Task.FromResult(Unavailable);

        public Task<OperationResult<string>> OpenAsync(string repository, PullRequestOpening opening, CancellationToken ct = default)
        {
            Opened.Add(opening);

            return Task.FromResult(OperationResult<string>.Ok(Address));
        }

        public Task<OperationResult> MarkReadyAsync(string repository, string pullRequest, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<string>> MergeWhenReadyAsync(
            string repository, string pullRequest, string subject, string body, CancellationToken ct = default) =>
            throw new NotSupportedException("a run never merges its own pull request");

        public Task<OperationResult> CloseAsync(string repository, string pullRequest, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<OperationResult<PullRequestState>> StateAsync(string repository, string pullRequest, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
