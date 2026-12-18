using FluentAssertions;
using Loadout.Cli.Commands;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Teams.Daemon;
using Loadout.Models;
using Loadout.Tui;
using Spectre.Console;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// What ending a run from the page types, and what the page is told when the
/// command refuses.
/// </summary>
/// <remarks>
/// Field by field, because a confirmation the page sends and the mapping
/// drops arrives as nothing: the command refuses a run that may still be
/// going, and the page asks again for ever. The contract test proves the
/// parser takes the line; this proves the line carries what was asked.
/// </remarks>
public sealed class DashboardActionsTests
{
    private const string Run = "20261023-1740-2677";

    private static string Typed(RunAction action)
    {
        var (command, arguments) = DashboardActions.Maps(action);

        return string.Join(' ', new[] { command }.Concat(arguments));
    }

    [Fact]
    public void Close_maps_to_team_runs_close()
    {
        Typed(new RunAction(Run, "close")).Should().Be($"team runs close {Run}");
    }

    [Fact]
    public void Confirmed_close_passes_yes()
    {
        Typed(new RunAction(Run, "close", Confirmed: true)).Should().Be($"team runs close {Run} --yes");
    }

    [Theory]
    [InlineData(ExitCode.PolicyViolation, "Something is still driving that run, so it was not ended.")]
    [InlineData(ExitCode.InvalidArguments, "That run may still be going. Confirm to end it.")]
    public async Task Close_refusal_live_run_is_worded(ExitCode code, string said)
    {
        var refused = await DashboardActions.RanAsync(
            new Refusing(code), TimeProvider.System, new RunAction(Run, "close"), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Be(said);
    }

    [Fact]
    public async Task Confirmed_close_refused_as_invalid_says_it_is_not_a_run()
    {
        var refused = await DashboardActions.RanAsync(
            new Refusing(ExitCode.InvalidArguments), TimeProvider.System, new RunAction(Run, "close", Confirmed: true), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("not a run")
            .And.Contain("terminal serving this page")
            .And.NotContain("Confirm", "it was confirmed, and asking again would loop");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Close_of_a_finished_run_says_it_has_ended_and_never_asks_to_confirm(bool confirmed)
    {
        var refused = await DashboardActions.RanAsync(
            new Refusing(ExitCode.AlreadyDone), TimeProvider.System, new RunAction(Run, "close", Confirmed: confirmed), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.ExitCode.Should().Be(ExitCode.AlreadyDone);
        refused.Error.Should().Be("That run has already ended, so there was nothing to close.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Close_refused_by_a_general_failure_names_the_owner_file_and_the_journal(bool confirmed)
    {
        var refused = await DashboardActions.RanAsync(
            new Refusing(ExitCode.GeneralFailure), TimeProvider.System, new RunAction(Run, "close", Confirmed: confirmed), Quiet(), CancellationToken.None);

        refused.Error.Should().Contain("owner file could not be read")
            .And.Contain("journal could not be written");
    }

    [Fact]
    public void Pick_up_with_answers_passes_one_joined_answer_each_in_order()
    {
        Typed(new RunAction(Run, "pickup", Answers: ["- by hand", "yes"]))
            .Should().Be($"team resume {Run} --answer=- by hand --answer=yes");
    }

    [Fact]
    public void Pick_up_without_answers_says_so()
    {
        Typed(new RunAction(Run, "pickup", WithoutAnswers: true)).Should().Be($"team resume {Run} --without-answers");
    }

    [Fact]
    public void The_page_s_answers_and_its_choice_to_carry_on_without_are_read_by_name()
    {
        using var body = System.Text.Json.JsonDocument.Parse("""{"answers":["By hand","Yes"],"withoutAnswers":true,"budget":"40"}""");

        var action = DashboardServer.ActionFrom(Run, "pickup", body.RootElement);

        action.Answers.Should().Equal("By hand", "Yes");
        action.WithoutAnswers.Should().BeTrue();
        action.Budget.Should().Be("40");
    }

    /// <summary>
    /// The control that asked for a pick-up names itself, so it can find its
    /// job again after the page is left and come back to.
    /// </summary>
    [Fact]
    public void The_page_s_origin_is_read_by_name()
    {
        using var body = System.Text.Json.JsonDocument.Parse("""{"origin":"teams/pickup/20261210-2200-f54e"}""");

        DashboardServer.ActionFrom(Run, "pickup", body.RootElement).Origin.Should().Be("teams/pickup/20261210-2200-f54e");
    }

    [Fact]
    public async Task A_pick_up_refused_for_unanswered_questions_says_to_answer_them()
    {
        var refused = await DashboardActions.RanAsync(
            new Refusing(ExitCode.TerminalRequired), TimeProvider.System, new RunAction(Run, "pickup"), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("questions only you can answer").And.Contain("carry on without answering");
    }

    [Fact]
    public void Ticking_off_a_handover_passes_one_joined_check_each_and_no_name()
    {
        Typed(new RunAction(Run, "check", Checks: ["2", "- by hand"]))
            .Should().Be($"team handover {Run} --check=2 --check=- by hand");
    }

    [Fact]
    public void The_page_s_checks_are_read_by_name()
    {
        using var body = System.Text.Json.JsonDocument.Parse("""{"checks":["1","3"]}""");

        DashboardServer.ActionFrom(Run, "check", body.RootElement).Checks.Should().Equal("1", "3");
    }

    [Fact]
    public void Revoking_a_grant_passes_the_role_and_rule_joined()
    {
        Typed(new RunAction(Run, "grant-revoke", Role: "role.implementer", Rule: "Bash(git status:*)"))
            .Should().Be($"team grants revoke {Run} --role=role.implementer --rule=Bash(git status:*)");
    }

    [Fact]
    public void The_page_s_role_and_rule_are_read_by_name()
    {
        using var body = System.Text.Json.JsonDocument.Parse("""{"role":"role.reviewer","rule":"WebFetch(https://learn.microsoft.com/*)"}""");

        var action = DashboardServer.ActionFrom(Run, "grant-revoke", body.RootElement);

        action.Role.Should().Be("role.reviewer");
        action.Rule.Should().Be("WebFetch(https://learn.microsoft.com/*)");
    }

    [Theory]
    [InlineData(null, "Edit")]
    [InlineData("role.implementer", null)]
    public async Task A_revoke_missing_its_role_or_rule_is_refused_before_anything_runs(string? role, string? rule)
    {
        var commands = new Refusing(ExitCode.Success);

        var refused = await DashboardActions.RanAsync(
            commands, TimeProvider.System, new RunAction(Run, "grant-revoke", Role: role, Rule: rule), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Be("Say which grant: its role and its rule.");
        commands.Ran.Should().BeEmpty();
    }

    [Fact]
    public void Allowing_mid_run_passes_what_to_allow_joined_and_a_role_only_where_one_was_chosen()
    {
        Typed(new RunAction(Run, "grant-allow", Rule: "git apply"))
            .Should().Be($"team grants allow {Run} --allow=git apply");
        Typed(new RunAction(Run, "grant-allow", Rule: "WebFetch", Role: "role.implementer"))
            .Should().Be($"team grants allow {Run} --allow=WebFetch --role=role.implementer");
    }

    [Fact]
    public async Task Allowing_nothing_is_refused_before_anything_runs()
    {
        var commands = new Refusing(ExitCode.Success);

        var refused = await DashboardActions.RanAsync(
            commands, TimeProvider.System, new RunAction(Run, "grant-allow", Rule: " "), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        commands.Ran.Should().BeEmpty();
    }

    [Fact]
    public void Changing_the_autonomy_passes_it_and_the_page_s_field_is_read_by_name()
    {
        Typed(new RunAction(Run, "autonomy", Autonomy: "autonomous"))
            .Should().Be($"team autonomy {Run} --to autonomous");

        using var body = System.Text.Json.JsonDocument.Parse("""{"autonomy":"supervised"}""");

        DashboardServer.ActionFrom(Run, "autonomy", body.RootElement).Autonomy.Should().Be("supervised");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("reckless")]
    public async Task An_autonomy_that_is_not_one_is_refused_before_anything_runs(string? autonomy)
    {
        var commands = new Refusing(ExitCode.Success);

        var refused = await DashboardActions.RanAsync(
            commands, TimeProvider.System, new RunAction(Run, "autonomy", Autonomy: autonomy), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("manual, supervised or autonomous");
        commands.Ran.Should().BeEmpty();
    }

    [Fact]
    public async Task A_refused_revoke_says_it_was_already_taken_back()
    {
        var refused = await DashboardActions.RanAsync(
            new Refusing(ExitCode.InvalidArguments),
            TimeProvider.System,
            new RunAction(Run, "grant-revoke", Role: "role.implementer", Rule: "Edit"),
            Quiet(),
            CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("already taken back");
    }

    [Fact]
    public void Accepting_follow_ups_names_each_and_no_name()
    {
        Typed(new RunAction(Run, "followup-accept", FollowUps: ["F1", "F3"]))
            .Should().Be($"team follow-ups accept {Run} F1 F3");
    }

    [Fact]
    public void Dismissing_a_follow_up_passes_the_reason_joined()
    {
        Typed(new RunAction(Run, "followup-dismiss", Reason: "- not needed", FollowUps: ["F2"]))
            .Should().Be($"team follow-ups dismiss {Run} F2 --why=- not needed");
    }

    [Fact]
    public void Dismissing_without_a_reason_passes_no_why()
    {
        Typed(new RunAction(Run, "followup-dismiss", FollowUps: ["F2"]))
            .Should().Be($"team follow-ups dismiss {Run} F2");
    }

    [Fact]
    public void The_page_s_follow_ups_and_reason_are_read_by_name()
    {
        using var body = System.Text.Json.JsonDocument.Parse("""{"followUps":["F1","F2"],"reason":"done elsewhere"}""");

        var action = DashboardServer.ActionFrom(Run, "followup-dismiss", body.RootElement);

        action.FollowUps.Should().Equal("F1", "F2");
        action.Reason.Should().Be("done elsewhere");
    }

    [Theory]
    [InlineData("followup-accept")]
    [InlineData("followup-dismiss")]
    public async Task A_follow_up_decision_naming_none_is_refused_before_anything_runs(string verb)
    {
        var commands = new Refusing(ExitCode.Success);

        var refused = await DashboardActions.RanAsync(
            commands, TimeProvider.System, new RunAction(Run, verb, FollowUps: []), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Be("Say which follow-up.");
        commands.Ran.Should().BeEmpty();
    }

    [Theory]
    [InlineData("followup-accept")]
    [InlineData("followup-dismiss")]
    public async Task A_refused_follow_up_decision_says_it_was_decided_or_is_not_one(string verb)
    {
        var refused = await DashboardActions.RanAsync(
            new Refusing(ExitCode.InvalidArguments), TimeProvider.System, new RunAction(Run, verb, FollowUps: ["F9"]), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("already been accepted or dismissed");
    }

    [Fact]
    public async Task A_tick_with_nothing_named_is_refused_before_anything_runs()
    {
        var commands = new Refusing(ExitCode.Success);

        var refused = await DashboardActions.RanAsync(
            commands, TimeProvider.System, new RunAction(Run, "check", Checks: []), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Be("Say which to tick off.");
        commands.Ran.Should().BeEmpty("listing the handover would succeed and read as ticked");
    }

    [Fact]
    public async Task A_refused_tick_says_it_is_not_one_handed_over()
    {
        var refused = await DashboardActions.RanAsync(
            new Refusing(ExitCode.InvalidArguments), TimeProvider.System, new RunAction(Run, "check", Checks: ["9"]), Quiet(), CancellationToken.None);

        refused.Failed.Should().BeTrue();
        refused.Error.Should().Contain("not one it handed over");
    }

    private static CommandOutput Quiet() =>
        new(AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(TextWriter.Null),
            Interactive = InteractionSupport.No,
        }), new GlobalSettings());

    private sealed class Refusing(ExitCode code) : ICommandCatalogue
    {
        public IReadOnlyList<CatalogueEntry> Commands => [];

        public List<string> Ran { get; } = [];

        public Task<int> RunAsync(string path, IReadOnlyList<string> arguments, CancellationToken ct = default)
        {
            Ran.Add(path);

            return Task.FromResult((int)code);
        }
    }
}
