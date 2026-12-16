using FluentAssertions;
using Loadout.Agents.Teams;
using Loadout.Core.Git;
using Loadout.Core.Teams;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// A run picked up again builds in the worktrees its nodes already have, so
/// the SDK they pin is checked as well as the checkout's.
/// </summary>
/// <remarks>
/// On 16 Dec 2026 a resume was refused for the checkout's stale pin while its
/// own worktrees pinned an installed SDK, and once the checkout was fixed a
/// run whose worktrees still pinned the missing one would have started and
/// failed to build in every node.
/// </remarks>
public sealed partial class TeamRunnerTests
{
    [Fact]
    public async Task A_resumed_run_whose_node_worktree_pins_a_missing_sdk_starts_nothing()
    {
        var (team, first, branch, git, repo) = await SpentWithWorktreeAsync(worktreePins: "10.0.403");
        var asked = _launcher.Requests.Count;

        var result = await ResumeWithSdkAsync(team, first, git, repo);

        result.Failed.Should().BeTrue();
        result.Error.Should().Contain("10.0.403").And.Contain(branch);
        _launcher.Requests.Should().HaveCount(asked, "no node should find out by failing to build");
    }

    [Fact]
    public async Task A_resumed_run_whose_node_worktrees_pin_an_installed_sdk_carries_on()
    {
        var (team, first, _, git, repo) = await SpentWithWorktreeAsync(worktreePins: "10.0.405");

        // Another run's tree on this machine is not this run's to build in.
        var other = Path.Combine(_root, "another-run");
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "global.json"), """{ "sdk": { "version": "10.0.403", "rollForward": "disable" } }""");
        git.Linked.Add(new GitWorktree(other, "teams-another-run-implementer", IsPrimary: false));
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.02m), Result(LeadDone(), 0.03m));

        var result = await ResumeWithSdkAsync(team, first, git, repo);

        result.Failed.Should().BeFalse(result.Error);
    }

    private async Task<(Models.Teams.TeamDefinition Team, TeamRunOutcome First, string Branch, FakeGit Git, string Repo)>
        SpentWithWorktreeAsync(string worktreePins)
    {
        var (team, first) = await SpentAsync("lead-1");
        await RunControl.SetBudgetAsync(first.Directory!, 5m);

        var (resumption, why) = RunResumption.Read(new RunJournal(_paths), first.RunId);
        resumption.Should().NotBeNull(why);
        var branch = resumption!.Branches.Values.Single();

        var repo = Path.Combine(_root, "checkout");
        var tree = Path.Combine(_root, "tree");
        Directory.CreateDirectory(repo);
        Directory.CreateDirectory(tree);
        File.WriteAllText(Path.Combine(repo, "global.json"), """{ "sdk": { "version": "10.0.405", "rollForward": "disable" } }""");
        File.WriteAllText(Path.Combine(tree, "global.json"), $$"""{ "sdk": { "version": "{{worktreePins}}", "rollForward": "disable" } }""");

        var git = new FakeGit(repo);
        git.Linked.Add(new GitWorktree(tree, branch, IsPrimary: false));

        return (team, first, branch, git, repo);
    }

    private async Task<Models.Results.OperationResult<TeamRunOutcome>> ResumeWithSdkAsync(
        Models.Teams.TeamDefinition team, TeamRunOutcome first, FakeGit git, string repo) =>
        await new TeamRunner(
                _launcher, _paths, TimeProvider.System, new FakeProjects("demo", repo), git: git, sdks: new FixedSdks(["10.0.405"]))
            .RunAsync(
                new TeamRunRequest("demo", team, await SpecialistsAsync(), "Add --since to loadout usage.", "supervised",
                    MaxRounds: 10, Offline: true, Resuming: first.RunId),
                _console);
}
