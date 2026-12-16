using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>Commands allowed before a run starts: what each comes to, and what is refused.</summary>
public sealed class RunAllowancesTests
{
    [Theory]
    [InlineData("git apply", "Bash(git apply:*)")]
    [InlineData("  mkdir  ", "Bash(mkdir:*)")]
    [InlineData("git restore:*", "Bash(git restore:*)")]
    [InlineData("Bash(dotnet test:*)", "Bash(dotnet test:*)")]
    [InlineData("PowerShell(Get-ChildItem:*)", "PowerShell(Get-ChildItem:*)")]
    public void A_command_comes_to_the_rule_don_t_ask_again_would_have_made(string asked, string rule)
    {
        var (rules, refused) = RunAllowances.Parse([asked]);

        refused.Should().BeEmpty();
        rules.Should().Equal(rule);
    }

    [Theory]
    [InlineData("git push", "outward_allowed_when_autonomous")]
    [InlineData("gh pr create", "outward_allowed_when_autonomous")]
    [InlineData("git status && rm -rf .", "chains commands")]
    [InlineData("Bash(cd src; rm x:*)", "chains commands")]
    [InlineData("Bash(*)", "every command")]
    [InlineData("Write(src/*)", "not a shell command")]
    public void What_would_widen_a_run_past_its_keys_is_refused_and_said_why(string asked, string because)
    {
        var (rules, refused) = RunAllowances.Parse([asked]);

        rules.Should().BeEmpty();
        refused.Should().ContainSingle().Which.Because.Should().Contain(because);
        RunAllowances.Explain(refused).Should().Contain($"'{asked}' cannot be allowed");
    }

    [Fact]
    public void Blanks_are_dropped_and_each_rule_is_given_once()
    {
        var (rules, refused) = RunAllowances.Parse(["git apply", " ", "Bash(git apply:*)", "mkdir"]);

        refused.Should().BeEmpty();
        rules.Should().Equal("Bash(git apply:*)", "Bash(mkdir:*)");
    }
}
