using FluentAssertions;
using Loadout.Agents.Teams;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// Commands allowed before a run starts reach every role as grants, which the
/// run's page lists and can take back.
/// </summary>
public sealed partial class TeamRunnerTests
{
    [Fact]
    public async Task Commands_allowed_up_front_are_granted_to_every_role_of_the_team()
    {
        var team = await IteratingProjectAsync();
        team.Rules.Allow = ["mkdir"];

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await new TeamRunner(_launcher, _paths, TimeProvider.System).RunAsync(
            new Loadout.Agents.Teams.TeamRunRequest("demo", team, await SpecialistsAsync(), "Add --since.", "autonomous",
                Offline: true, Allow: ["git apply"]),
            _console)).Value!;

        var roles = team.Nodes.Values.Select(node => node.Role).Distinct().ToList();

        foreach (var role in roles)
        {
            RunGrants.For(outcome.Directory!, role).Should().Equal("Bash(mkdir:*)", "Bash(git apply:*)");
        }

        (await JournalAsync(outcome)).Should().ContainSingle(line => line.Contains("\"kind\":\"run.allowed\""))
            .Which.Should().Contain("Bash(git apply:*)").And.Contain("role.implementer");
    }

    [Fact]
    public async Task A_run_with_nothing_allowed_grants_nothing()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync()).Value!;

        RunGrants.In(outcome.Directory!).Should().BeEmpty();
        (await JournalAsync(outcome)).Should().NotContain(line => line.Contains("\"kind\":\"run.allowed\""));
    }
}
