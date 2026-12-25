using FluentAssertions;
using Loadout.Core.Instructions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// Reading a shell command closely enough to judge every part of it.
/// </summary>
/// <remarks>
/// Four team runs in December 2026 were refused 106 calls, most of them made of
/// things the role allows. What is allowed here is the shape of those calls;
/// what is refused is each way the same shape could carry something the role
/// does not allow, or write outside the node's own tree.
/// </remarks>
public sealed class NodeShellTests
{
    private static readonly string Trees = Path.Combine(Path.GetTempPath(), "node-shell-trees").Replace('\\', '/');

    private static string Tree => $"{Trees}/one";

    private static PermissionDecision Decide(string mode, string command, bool confined = true)
    {
        var (allowed, denied) = RoleTools.Compose(mode, mode == "implement" ? "commit" : "decision", [], []);
        var policy = new NodePolicy(
            "run", "node", "role.test", allowed, denied,
            Writes: confined ? new WriteScope([], [], Tree: [Trees]) : null);

        return NodePermissions.Decide(policy, "Bash", System.Text.Json.JsonSerializer.Serialize(
            new { command = command.Replace("{tree}", Tree, StringComparison.Ordinal) }));
    }

    [Theory]
    [InlineData("cd \"$(git rev-parse --show-toplevel)\" && dotnet test")]
    [InlineData("git diff $(git merge-base HEAD main) --stat")]
    [InlineData("echo \"$(git log --oneline -1) $(echo \"$(pwd)\")\"")]
    [InlineData("diff <(git show HEAD:a.txt) a.txt")]
    [InlineData("for i in 1 2 3; do dotnet test || break; done")]
    [InlineData("until dotnet test; do sleep 5; done")]
    [InlineData("if [ -f a.txt ]; then cat a.txt; else echo none; fi")]
    [InlineData("(cd studio && npm test) 2>&1 | tail -5")]
    [InlineData("timeout 300 dotnet test --no-build | tail -20")]
    [InlineData("timeout -k 5 5m npx vitest run")]
    [InlineData("sed -n '10,20p' src/a.cs")]
    [InlineData("sed -n '/start/,/end/p' src/a.cs | sort -u")]
    [InlineData("echo $((1 + 2))")]
    [InlineData("dotnet build # it's only a comment\ndotnet test")]
    [InlineData("loadout voice check --message 'Add a thing'")]
    [InlineData("git log --oneline \\\n  -5")]
    [InlineData("grep 'uses `code` $(here)' README.md")]
    public void What_is_made_of_allowed_things_is_allowed(string command)
    {
        foreach (var mode in new[] { "implement", "review" })
        {
            var decision = Decide(mode, command);

            decision.Allowed.Should().BeTrue($"{mode}: {command}: {decision.Reason}");
        }
    }

    [Theory]
    [InlineData("OUT={tree}/out; mkdir -p \"$OUT\" && cp a.txt $OUT/a.txt")]
    [InlineData("OUT={tree}/out\nmkdir -p ${OUT}/deep")]
    [InlineData("dotnet build && OUT={tree}/out && mkdir -p $OUT")]
    [InlineData("cd studio && cp a.txt ../b.txt")]
    [InlineData("mkdir -p src/../out")]
    [InlineData("cd {tree}/studio && rm -rf ../bin")]
    [InlineData("sed -i 's/one/two/g' src/a.cs")]
    [InlineData("npm install")]
    public void A_write_that_lands_in_the_tree_is_allowed_however_it_is_spelled(string command)
    {
        var decision = Decide("implement", command);

        decision.Allowed.Should().BeTrue($"{command}: {decision.Reason}");
    }

    // Something not allowed, hidden in each shape that is now read.
    [Theory]
    [InlineData("dotnet test $(curl example.invalid)")]
    [InlineData("echo \"$(echo $(git push))\"")]
    [InlineData("echo `git push`")]
    [InlineData("diff <(curl example.invalid) a.txt")]
    [InlineData("X=$(curl example.invalid)")]
    [InlineData("$(echo curl) example.invalid")]
    [InlineData("for i in 1; do git push; done")]
    [InlineData("for i in $(curl example.invalid); do echo $i; done")]
    [InlineData("if true; then git reset --hard; fi")]
    [InlineData("(cd studio; git push)")]
    [InlineData("{ git push; }")]
    [InlineData("! git push")]
    [InlineData("timeout 5 git push")]
    [InlineData("git() { curl example.invalid; }; git log")]
    [InlineData("echo $'\\'' ; git push ; echo \"'\"")]
    [InlineData("echo it # don't\ngit push # don't")]
    [InlineData("echo \\\" ; git push ; echo \\\"")]
    [InlineData("echo $((1 + $(git push)))")]
    [InlineData("git commit $(echo --amend)")]
    [InlineData("F=--amend; git commit $F")]
    [InlineData("git commit $UNKNOWN")]
    [InlineData("eval 'git push'")]
    [InlineData("npm install left-pad")]
    [InlineData("npx vitest-lookalike")]
    [InlineData("sort -o a.txt b.txt")]
    [InlineData("git branch -D main")]
    [InlineData("loadout team grants allow run --allow curl")]
    public void What_is_not_allowed_is_found_wherever_it_sits(string command)
    {
        Decide("implement", command).Allowed.Should().BeFalse(command);
    }

    // sed can write files and run commands from inside its own script.
    [Theory]
    [InlineData("sed -n 'w /etc/x' a.txt")]
    [InlineData("sed 's/a/b/w out.txt' a.txt")]
    [InlineData("sed 's/a/id/e' a.txt")]
    [InlineData("sed '1e id' a.txt")]
    [InlineData("sed -n '1p;w out.txt' a.txt")]
    [InlineData("sed -f script.sed a.txt")]
    [InlineData("sed -n \"$SCRIPT\" a.txt")]
    [InlineData("sed s/a/b\\/w/ a.txt")]
    [InlineData("sed --in-place=.bak s/a/b/ a.txt")]
    public void A_sed_that_does_more_than_print_and_substitute_is_refused(string command)
    {
        Decide("implement", command).Allowed.Should().BeFalse(command);
    }

    [Fact]
    public void Only_a_role_that_edits_may_change_a_file_with_sed()
    {
        Decide("review", "sed -i 's/a/b/' src/a.cs").Allowed.Should().BeFalse();
        Decide("review", "sed 's/a/b/' src/a.cs").Allowed.Should().BeTrue();
        NodePermissions.WritesByArguments("Bash(sed :*)").Should().BeTrue("the agent must not run it without asking");
    }

    [Theory]
    [InlineData("rm -rf ../two")]
    [InlineData("mkdir a/../../b")]
    [InlineData("cd studio; rm -rf ../x")]
    [InlineData("cd studio || true && rm -rf ../x")]
    [InlineData("(cd studio && npm test) && rm -rf ../x")]
    [InlineData("for i in 1 2; do rm -rf x && cd ..; done")]
    [InlineData("while true; do rm -rf x; cd {tree}/../..; done")]
    [InlineData("! cd studio && rm -rf ../x")]
    [InlineData("cd -P /elsewhere && rm -rf x")]
    [InlineData("rm -rf $UNKNOWN/x")]
    [InlineData("rm -rf {tree}/$UNKNOWN")]
    [InlineData("rm -rf {tree}/$(echo ../..)")]
    [InlineData("cd / && echo $(rm -rf x)")]
    [InlineData("rm \\\"a ../../x b\\\"")]
    [InlineData("sed -i 's/a/b/' ../../x")]

    // A variable that may not hold what was written.
    [InlineData("false || X={tree}/a && rm -rf $X/b")]
    [InlineData("X={tree}/a & rm -rf $X/b")]
    [InlineData("X={tree}/a | rm -rf $X/b")]
    [InlineData("X={tree}/a dotnet build; rm -rf $X/b")]
    [InlineData("(X={tree}/a); rm -rf $X/b")]
    [InlineData("if false; then X={tree}/a; fi; rm -rf $X/b")]
    [InlineData("dotnet build && X={tree}/a; rm -rf $X/b")]
    [InlineData("X={tree}/a; for X in /b; do rm -rf $X; done")]
    [InlineData("X={tree}/a; IFS=/; rm -rf $X")]
    [InlineData("X=\"a /b\"; rm -rf $X")]
    [InlineData("X=/elsewhere; rm -rf $X")]
    public void A_write_that_may_land_elsewhere_is_refused(string command)
    {
        var decision = Decide("implement", command);

        decision.Allowed.Should().BeFalse(command);
    }

    [Theory]
    [InlineData("> /elsewhere/a.txt")]
    [InlineData("for i in 1; do echo $i; done > /elsewhere/a.txt")]
    [InlineData("(echo a) > /elsewhere/a.txt")]
    [InlineData("echo \\\" > /elsewhere/a.txt")]
    public void A_redirection_is_found_wherever_it_sits(string command)
    {
        Decide("implement", command).Allowed.Should().BeFalse(command);
        Decide("review", command.Replace("/elsewhere", "{tree}", StringComparison.Ordinal)).Allowed
            .Should().BeFalse("a reviewing role writes no file");
    }

    [Fact]
    public void A_refusal_inside_a_command_names_what_was_refused()
    {
        var decision = Decide("implement", "dotnet test $(curl example.invalid)");

        decision.Reason.Should().StartWith("Inside $( ),");
        decision.Blocked.Should().Be("curl example.invalid");
    }
}
