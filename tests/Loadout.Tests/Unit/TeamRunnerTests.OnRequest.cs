using FluentAssertions;
using Loadout.Agents.Teams;
using Loadout.Core.Teams;
using Loadout.Models.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// A lead that turns a command on for its run, within what its team agreed to
/// beforehand, and a node whose permission tool was not there when it started.
/// </summary>
public sealed partial class TeamRunnerTests
{
    private static Report LeadAsksToAllow(params string[] commands) =>
        LeadAsks() with { Questions = [new ReportQuestion("Let the nodes install packages?", ["allow it", "stop"], "allow it", commands)] };

    private async Task<TeamDefinition> OnRequestTeamAsync(params string[] agreed)
    {
        var team = await IteratingProjectAsync();
        team.Rules.AllowOnRequest = [.. agreed];

        return team;
    }

    [Fact]
    public async Task An_autonomous_lead_turns_on_a_command_its_team_agreed_to_and_every_role_is_given_it()
    {
        var team = await OnRequestTeamAsync("npm install");

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsksToAllow("npm install left-pad"), 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync(team, autonomy: "autonomous")).Value!;

        outcome.Ended.Should().Be("done");

        foreach (var role in team.Nodes.Values.Select(node => node.Role))
        {
            RunGrants.For(outcome.Directory!, role).Should().Equal(["Bash(npm install left-pad:*)"], "what was asked for, not the wider rule");
        }

        (await JournalAsync(outcome)).Should().ContainSingle(line => line.Contains("\"kind\":\"run.allowed\""))
            .Which.Should().Contain("\"by\":\"recommendation\"");
        _launcher.Written("role.project-lead")[0].Should().Contain("commands you may turn on: `npm install`");
        _launcher.Written("role.project-lead")[1].Should().Contain("may now run");
    }

    [Theory]
    [InlineData("npm publish")]
    [InlineData("npm installer")]
    [InlineData("git push")]
    [InlineData("npm install && curl example.invalid")]
    public async Task An_autonomous_run_stops_where_the_command_was_not_agreed_to(string asked)
    {
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsksToAllow("npm install", asked), 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync(await OnRequestTeamAsync("npm install"), autonomy: "autonomous")).Value!;

        outcome.Ended.Should().Be("stopped at a decision");
        RunGrants.In(outcome.Directory!).Should().BeEmpty("part of a decision is not taken");
        outcome.Warnings.Should().Contain(one => one.Contains(asked) && one.Contains("allow_on_request"));
        (await JournalAsync(outcome)).Should().Contain(line => line.Contains("\"kind\":\"decision\"") && line.Contains("\"by\":\"nobody\""));
    }

    [Fact]
    public async Task A_person_is_shown_the_commands_and_choosing_the_recommendation_allows_them()
    {
        string? shown = null;
        _console.Decide = question =>
        {
            shown = question.Question;

            return question.Recommendation;
        };

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsksToAllow("npx playwright", "git push"), 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync()).Value!;

        shown.Should().Contain("npx playwright").And.Contain("git push");
        RunGrants.For(outcome.Directory!, "role.implementer").Should().Equal(["Bash(npx playwright:*)"], "a push is never allowed this way");
    }

    [Fact]
    public async Task Choosing_anything_else_allows_nothing()
    {
        _console.Decide = question => question.Options[1];
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadAsksToAllow("npx playwright"), 0.05m), Result(LeadDone(), 0.09m));

        var outcome = (await RunAsync()).Value!;

        RunGrants.In(outcome.Directory!).Should().BeEmpty();
    }

    private const string Unready =
        "Error: MCP tool mcp__loadout__loadout_permission (passed via --permission-prompt-tool) not found. Available MCP tools: none";

    [Fact]
    public async Task A_node_whose_permission_tool_was_not_there_is_started_again_with_the_same_brief()
    {
        _launcher.Error("role.project-lead", Unready);
        _launcher.Script("role.project-lead");
        _launcher.Script("role.project-lead");
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().Be("done");
        _launcher.Requests.Should().HaveCount(3);

        var written = _launcher.Written("role.project-lead");
        written.Distinct().Should().ContainSingle("it is given what it was given before");

        (await JournalAsync(outcome)).Count(line => line.Contains("\"kind\":\"node.retried\"") && line.Contains("\"how\":\"again\"")).Should().Be(2);
    }

    [Fact]
    public async Task A_node_whose_permission_tool_never_comes_is_not_started_for_ever()
    {
        _launcher.Error("role.project-lead", Unready);

        for (var i = 0; i < 5; i++)
        {
            _launcher.Script("role.project-lead");
        }

        var outcome = (await RunAsync()).Value!;

        outcome.Ended.Should().NotBe("done");
        _launcher.Requests.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_node_that_fails_for_another_reason_is_not_started_again()
    {
        _launcher.Error("role.project-lead", "Error: not signed in");
        _launcher.Script("role.project-lead");
        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m));

        (await RunAsync()).Value!.Ended.Should().NotBe("done");
        _launcher.Requests.Should().ContainSingle();
    }
}
