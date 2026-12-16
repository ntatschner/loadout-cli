using FluentAssertions;
using Loadout.Core.Teams;
using Loadout.Models.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>The rules a finished run hands its work over by, without a run.</summary>
public sealed class RunDeliveryTests
{
    [Theory]
    [InlineData("autonomous", new[] { "git push" }, true)]
    [InlineData("autonomous", new[] { " git push " }, true)]
    [InlineData("autonomous", new[] { "git push --force" }, false)]
    [InlineData("autonomous", new[] { "gh pr create" }, false)]
    [InlineData("autonomous", new string[0], false)]
    [InlineData("supervised", new[] { "git push" }, false)]
    [InlineData("manual", new[] { "git push" }, false)]
    public void Only_an_autonomous_run_given_git_push_pushes_without_asking(string autonomy, string[] outward, bool unasked) =>
        RunDelivery.MayPushUnasked(autonomy, outward).Should().Be(unasked);

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("pull-request", true)]
    [InlineData("Checkout", true)]
    [InlineData("main", false)]
    public void Deliver_takes_two_words(string? word, bool known) =>
        RunDelivery.IsKnown(word).Should().Be(known);

    [Fact]
    public void Only_checkout_merges_into_the_checkout()
    {
        var team = new TeamDefinition();
        RunDelivery.IntoCheckout(team).Should().BeFalse("delivering a branch is the default");

        team.Rules.Gates.Deliver = "checkout";
        RunDelivery.IntoCheckout(team).Should().BeTrue();
    }

    [Fact]
    public void A_title_is_the_goal_s_first_line_cut_to_what_a_list_shows()
    {
        RunDelivery.Title("Fix the thing.\nAnd explain it at length.", "R1").Should().Be("Fix the thing.");
        RunDelivery.Title(new string('a', 100), "R1").Should().HaveLength(70).And.EndWith("…");
        RunDelivery.Title("  ", "R1").Should().Be("Team run R1");
    }

    [Fact]
    public void A_body_carries_what_a_reviewer_who_did_not_watch_would_ask()
    {
        var final = new Report("lead", ReportStatus.Done, "Added --since and a test.", [], [], []);

        var body = RunDelivery.Body(
            "Add --since.", "R1", "iterating-project", final,
            ["the suite passes", "docs name it"],
            new Dictionary<string, string> { ["the suite passes"] = "met" },
            ["teams-R1-implementer-1", "teams-R1-implementer-2"],
            1.5m);

        body.Should().StartWith("Add --since.")
            .And.Contain("Added --since and a test.")
            .And.Contain("- the suite passes (met)")
            .And.Contain("- docs name it")
            .And.Contain("team run R1, team iterating-project, at $1.50")
            .And.Contain("Combines teams-R1-implementer-1, teams-R1-implementer-2")
            .And.Contain("draft");
    }
}
