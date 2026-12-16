using System.Text.Json;
using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// Shell commands that write the files their arguments name, held to the same
/// scope as the file tools and to the places a node's tree can be.
/// </summary>
/// <remarks>
/// <para>
/// The scope used to read only the file tools and <c>&gt;</c>. The
/// implementer was allowed <c>Bash(cp :*)</c>, and <c>cp x
/// &lt;state&gt;/tools/verified/</c> got past it, because <c>cp</c> writes by
/// its last argument and nothing read that.
/// </para>
/// <para>
/// Ten runs then failed for want of exactly these commands - <c>git
/// apply</c>, <c>git restore</c>, <c>mkdir</c> - so they are allowed to
/// implementing roles, and the arguments are what is checked.
/// </para>
/// </remarks>
public sealed class NodeShellWritesTests
{
    private static readonly string State = Path.Combine(Path.GetTempPath(), "loadout-shell-state");
    private static readonly string Catalogue = Path.Combine(State, "tools");
    private static readonly string Drafts = Path.Combine(Catalogue, "drafts");
    private static readonly string Inbox = Path.Combine(Catalogue, "inbox");
    private static readonly string Worktrees = Path.Combine(State, "worktrees");
    private static readonly string Team = Path.Combine(State, "teams", "work", "iterating-project");

    /// <summary>Somewhere no node's tree is: beside the state directory, not in it.</summary>
    private static readonly string Elsewhere = Path.Combine(Path.GetTempPath(), "loadout-shell-elsewhere");

    private static WriteScope Scope() => new([Catalogue], [Drafts, Inbox], Tree: [Worktrees, Team]);

    private static NodePolicy Implementer(WriteScope? writes = null) => new(
        "20261216-1200-aaaa",
        "implementer/1",
        "role.implementer",
        [
            "Read", "Edit", "Write",
            "Bash(cp :*)", "Bash(mv :*)", "Bash(rm :*)", "Bash(mkdir :*)", "Bash(touch :*)",
            "Bash(git apply:*)", "Bash(git restore:*)", "Bash(git checkout -- :*)",
            "Bash(dotnet build:*)", "Bash(echo :*)",
        ],
        ["Bash(git push:*)"],
        Writes: writes ?? Scope());

    private static string Command(string command) => JsonSerializer.Serialize(new { command });

    private static string Slashed(string path) => path.Replace('\\', '/');

    private static PermissionDecision Decide(string command) =>
        NodePermissions.Decide(Implementer(), "Bash", Command(command));

    [Fact]
    public void Copying_into_the_catalogue_is_refused()
    {
        var verified = Slashed(Path.Combine(Catalogue, "verified"));

        var decision = Decide($"cp fix-it.yaml {verified}/");

        decision.Allowed.Should().BeFalse(decision.Reason);
        decision.Rule.Should().Be(NodePermissions.WriteScopeRule, "a forged record is not a question for a person");
    }

    public static TheoryData<string> IntoTheCatalogue() => new()
    {
        "mv notes.txt {verified}/x.yaml",
        "mkdir -p {verified}/fix-it",
        "touch {verified}/x.yaml",
        "rm -rf {verified}",
        "cp -t {verified} a.yaml",
        "cp --target-directory={verified} a.yaml",
        "git -C {verified} restore x",
        "git --work-tree={verified} checkout -- x",
    };

    [Theory]
    [MemberData(nameof(IntoTheCatalogue))]
    public void Every_way_of_naming_the_catalogue_by_argument_is_refused(string template)
    {
        var decision = Decide(template.Replace("{verified}", Slashed(Path.Combine(Catalogue, "verified"))));

        decision.Allowed.Should().BeFalse(decision.Reason);
    }

    [Theory]
    [InlineData("mkdir -p {path}/x")]
    [InlineData("rm -rf {path}")]
    [InlineData("cp a.txt {path}/a.txt")]
    public void A_write_outside_every_place_a_node_s_tree_can_be_is_refused(string template)
    {
        var decision = Decide(template.Replace("{path}", Slashed(Elsewhere)));

        decision.Allowed.Should().BeFalse(decision.Reason);
        decision.Rule.Should().Be(NodePermissions.WriteScopeRule);
    }

    [Theory]
    [InlineData("mkdir -p src/Teams/New")]
    [InlineData("rm -rf bin obj")]
    [InlineData("mv old.cs new.cs")]
    [InlineData("touch src/a.cs")]
    [InlineData("cp src/a.cs src/b.cs")]
    [InlineData("git apply --check fix.patch")]
    [InlineData("git restore -- src/Loadout.Cli/packages.lock.json")]
    [InlineData("git checkout -- src/a.cs")]
    [InlineData("cd src && mkdir New")]
    [InlineData("mkdir -p out && dotnet build -o out")]
    public void Writing_in_the_node_s_own_tree_is_allowed(string command)
    {
        var decision = Decide(command);

        decision.Allowed.Should().BeTrue(decision.Reason);
    }

    [Fact]
    public void A_patch_from_the_team_s_directory_applies_to_the_tree()
    {
        // What run 20261213-1920-e816's implementer was refused, and the run
        // failed for: its lead had left the work as a patch in the team's
        // scratch directory.
        var patch = Slashed(Path.Combine(Team, "scratch", "d90b-impl1-base-tests.patch"));
        var tree = Slashed(Path.Combine(Worktrees, "loadout-cli", "teams-20261213-1920-e816-implementer-1"));

        var decision = Decide($"cd {tree} && git apply --check {patch} && git apply {patch}");

        decision.Allowed.Should().BeTrue(decision.Reason);
    }

    [Fact]
    public void A_scratch_directory_in_the_team_s_directory_may_be_made()
    {
        Decide($"mkdir -p {Slashed(Path.Combine(Team, "scratch", "verify"))}").Allowed.Should().BeTrue();
    }

    [Theory]
    [InlineData("cd {elsewhere} && rm -rf build")]
    [InlineData("cd .. && rm -rf build")]
    [InlineData("cd ~ && mkdir x")]
    [InlineData("cd && mkdir x")]
    [InlineData("cd - && mkdir x")]
    [InlineData("pushd {elsewhere} && touch x")]
    public void A_relative_write_after_moving_somewhere_else_is_refused(string template)
    {
        var decision = Decide(template.Replace("{elsewhere}", Slashed(Elsewhere)));

        decision.Allowed.Should().BeFalse(decision.Reason);
    }

    [Fact]
    public void A_relative_write_after_moving_into_a_tree_lands_in_that_tree()
    {
        var tree = Slashed(Path.Combine(Worktrees, "loadout-cli", "some-branch"));

        Decide($"cd {tree} && rm -rf bin").Allowed.Should().BeTrue();
        Decide($"cd {tree} && rm -rf ../../../tools/verified").Allowed.Should().BeFalse();
    }

    [Fact]
    public void A_rooted_path_that_is_not_a_full_path_is_refused()
    {
        // On Windows, Git Bash's /c/Users/... is rooted but not fully
        // qualified, and used to be read as relative to the node's tree.
        var decision = Decide("mkdir -p /somewhere/else");

        decision.Allowed.Should().BeFalse(decision.Reason);
    }

    [Fact]
    public void A_redirection_to_a_rooted_path_is_held_to_the_tree_as_well()
    {
        Decide("echo x > /somewhere/else.txt").Allowed.Should().BeFalse();
    }

    [Fact]
    public void Without_a_tree_a_scope_still_guards_the_catalogue()
    {
        // A policy written before trees were carried still refuses the
        // catalogue by argument, and judges anywhere else on its rules alone.
        var old = Implementer(new WriteScope([Catalogue], [Drafts, Inbox]));

        NodePermissions.Decide(old, "Bash", Command($"cp a {Slashed(Path.Combine(Catalogue, "verified"))}/"))
            .Allowed.Should().BeFalse();
        NodePermissions.Decide(old, "Bash", Command($"mkdir -p {Slashed(Elsewhere)}"))
            .Allowed.Should().BeTrue();
    }

    [Fact]
    public void A_person_agreeing_to_a_command_does_not_reach_past_the_scope()
    {
        var policy = Implementer() with { Allow = ["Read"], Agreed = ["Bash(cp :*)"] };

        NodePermissions.Decide(policy, "Bash", Command($"cp a {Slashed(Path.Combine(Catalogue, "verified"))}/"))
            .Allowed.Should().BeFalse();
    }

    [Theory]
    [InlineData("Bash(cp :*)", true)]
    [InlineData("Bash(mv :*)", true)]
    [InlineData("Bash(rm :*)", true)]
    [InlineData("Bash(mkdir :*)", true)]
    [InlineData("Bash(touch :*)", true)]
    [InlineData("Bash(git apply:*)", true)]
    [InlineData("Bash(git restore:*)", true)]
    [InlineData("Bash(git checkout -- :*)", true)]
    [InlineData("Bash(git commit:*)", false)]
    [InlineData("Bash(git status:*)", false)]
    [InlineData("Bash(dotnet test:*)", false)]
    [InlineData("Bash(cat :*)", false)]
    [InlineData("Read", false)]
    public void Only_the_commands_that_write_by_argument_are_kept_for_the_gate(string rule, bool writes)
    {
        // The agent runs what is on its own list without asking the gate, so
        // a command whose arguments have to be read cannot be on that list.
        NodePermissions.WritesByArguments(rule).Should().Be(writes);
    }
}
