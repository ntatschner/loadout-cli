using FluentAssertions;
using Loadout.Agents.Teams.Steps;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// A run's autonomy changed while it goes: taken up between rounds and said
/// in its journal, and never taken up as manual where nobody can answer.
/// </summary>
public sealed partial class TeamRunnerTests
{
    [Fact]
    public async Task An_autonomy_set_while_the_run_goes_is_taken_up_and_journalled()
    {
        // Set as the lead starts, standing in for somebody pressing the
        // control while the run is going.
        _launcher.BeforeStart = directory =>
            File.WriteAllText(Path.Combine(directory, RunControl.AutonomyFile), "autonomous");

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync(autonomy: "supervised")).Value!;

        (await JournalAsync(outcome)).Should().ContainSingle(line => line.Contains("\"kind\":\"run.autonomy\""))
            .Which.Should().Contain("\"autonomy\":\"autonomous\"").And.Contain("\"was\":\"supervised\"");

        new RunJournal(_paths).Summarise(outcome.RunId).Value!.Autonomy.Should().Be("autonomous");
    }

    [Fact]
    public async Task An_autonomy_nobody_changed_writes_nothing()
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync(autonomy: "supervised")).Value!;

        (await JournalAsync(outcome)).Should().NotContain(line => line.Contains("\"kind\":\"run.autonomy\""));
    }

    [Fact]
    public async Task Manual_is_not_taken_up_where_nobody_can_answer()
    {
        // Manual confirms every step, and a step nobody confirms is refused:
        // taken up down a pipe, the run would refuse itself to a stop.
        _console.CanAsk = false;
        _launcher.BeforeStart = directory =>
            File.WriteAllText(Path.Combine(directory, RunControl.AutonomyFile), "manual");

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync(autonomy: "autonomous")).Value!;

        (await JournalAsync(outcome)).Should().NotContain(line => line.Contains("\"kind\":\"run.autonomy\""));
        outcome.Warnings.Should().ContainSingle(one => one == RoundLimitsStep.ManualUnwatched);
        _console.Confirmations.Should().BeEmpty();
    }

    [Fact]
    public async Task A_node_s_policy_says_whether_anybody_could_be_asked_whatever_the_autonomy()
    {
        // What lets a change of autonomy reach a node already working: its
        // policy keeps who was there, so Ask can be worked out again.
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync(autonomy: "autonomous")).Value!;

        var policy = NodePermissions.Read(Path.Combine(outcome.Directory!, NodePermissions.FileName("lead")))!;

        policy.Ask.Should().BeFalse();
        policy.Watched.Should().BeTrue();
        policy.Under("supervised").Ask.Should().BeTrue();
    }
}
