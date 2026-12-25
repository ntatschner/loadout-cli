using FluentAssertions;
using Loadout.Core.Teams;
using Loadout.Models.Instructions;
using Loadout.Models.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>Changing one thing in a team file and nothing else in it.</summary>
public sealed class TeamTextTests
{
    private const string File = """
        # Why this team exists.
        name: crew
        description: Does the work.   # in a sentence
        lead: lead
        nodes:
          # It asks, it does not do.
          lead:
            role: role.project-lead
            delegates: [builder, reviewer]
          builder: {role: role.implementer, worktree: true}

          reviewer:
            role: role.reviewer   # reads only

        rules:
          autonomy: supervised
          allow:
            - git apply   # patches
            - mkdir
          budget:
            usd: 25

          # Said last.
          gates: {outward: ask, merge: [reviewer]}
        """;

    private static TeamDefinition Parsed(string text)
    {
        var findings = new List<RuleFinding>();
        var team = TeamCatalogue.Parse(text, "crew.yaml", findings);

        findings.Should().BeEmpty();

        return team!;
    }

    private static string Set(string text, string name, params string[] values)
    {
        var field = TeamFields.Find(Parsed(text), name);
        field.Succeeded.Should().BeTrue(field.Error);

        var set = TeamText.Set(text, field.Value!, values);
        set.Succeeded.Should().BeTrue(set.Error);

        return set.Value!;
    }

    private static string Unset(string text, string name) =>
        TeamText.Unset(text, TeamFields.Find(Parsed(text), name).Value!).Value!;

    /// <summary>The lines that differ, as "- old" and "+ new", so a test sees everything a change touched.</summary>
    private static string[] Changed(string before, string after)
    {
        var (old, now) = (before.ReplaceLineEndings("\n").Split('\n'), after.ReplaceLineEndings("\n").Split('\n'));
        var head = old.Zip(now).TakeWhile(pair => pair.First == pair.Second).Count();
        var tail = old.Skip(head).Reverse().Zip(now.Skip(head).Reverse()).TakeWhile(pair => pair.First == pair.Second).Count();

        return [.. old[head..^tail].Select(line => "-" + line), .. now[head..^tail].Select(line => "+" + line)];
    }

    [Theory]
    [InlineData("autonomy", "autonomous", "-  autonomy: supervised", "+  autonomy: autonomous")]
    [InlineData("description", "Say: more", "-description: Does the work.   # in a sentence", "+description: \"Say: more\"   # in a sentence")]
    [InlineData("budget", "12.5", "-    usd: 25", "+    usd: 12.5")]
    [InlineData("nodes.reviewer.role", "role.verifier", "-    role: role.reviewer   # reads only", "+    role: role.verifier   # reads only")]
    [InlineData("nodes.builder.worktree", "false", "-  builder: {role: role.implementer, worktree: true}", "+  builder: {role: role.implementer, worktree: false}")]
    [InlineData("nodes.builder.model", "opus", "-  builder: {role: role.implementer, worktree: true}", "+  builder: {role: role.implementer, worktree: true, model: opus}")]
    public void One_value_changes_and_its_comment_stays(string field, string value, params string[] changed) =>
        Changed(File, Set(File, field, value)).Should().Equal(changed);

    [Fact]
    public void What_was_not_there_is_added_beside_what_is()
    {
        Changed(File, Set(File, "turns-per-node", "40")).Should().Equal("+    turns_per_node: 40");
        Changed(File, Set(File, "nodes.reviewer.parallel", "2")).Should().Equal("+    parallel: 2");
        Changed(File, Set(File, "allow_on_request", "npm install", "npx playwright"))
            .Should().Contain(line => line.EndsWith("  allow_on_request: [\"npm install\", \"npx playwright\"]"));
    }

    [Fact]
    public void A_list_keeps_the_comments_of_what_stays()
    {
        Changed(File, Set(File, "allow", "git apply", "touch")).Should().Equal("-    - mkdir", "+    - touch");
        Changed(File, Set(File, "merge", "reviewer", "builder"))
            .Should().Contain(line => line.EndsWith("gates: {outward: ask, merge: [reviewer, builder]}"));
        Parsed(Set(File, "allow", "mkdir", "git apply")).Rules.Allow.Should().Equal("mkdir", "git apply");
    }

    [Fact]
    public void Taking_a_field_out_takes_what_held_only_that()
    {
        Changed(File, Unset(File, "budget")).Should().Equal("-  budget:", "-    usd: 25");
        Changed(File, Unset(File, "merge")).Should().Equal("-  gates: {outward: ask, merge: [reviewer]}", "+  gates: {outward: ask}");
        Unset(File, "quiet-limit").Should().Be(File, "it was never there");

        TeamText.Unset(File, TeamFields.Find(Parsed(File), "nodes.lead.role").Value!).Failed.Should().BeTrue();
    }

    [Fact]
    public void A_node_is_added_and_taken_out()
    {
        var added = TeamText.AddNode(File, "checker", "role.verifier").Value!;

        Parsed(added).Nodes["checker"].Role.Should().Be("role.verifier");
        Changed(File, added).Should().Equal("+  checker:", "+    role: role.verifier");
        Changed(File, TeamText.RemoveNode(File, "builder").Value!).Should().Equal("-  builder: {role: role.implementer, worktree: true}");
    }

    [Fact]
    public void Every_field_the_scaffold_and_every_shipped_team_can_be_given_reads_back()
    {
        var texts = new List<string> { TeamFiles.Scaffold("crew"), File, "name: crew\nlead: lead\nnodes:\n  lead: {role: role.project-lead}" };
        var assembly = typeof(TeamCatalogue).Assembly;

        foreach (var name in assembly.GetManifestResourceNames().Where(one => one.Contains(".Teams.Catalogue.") && one.EndsWith(".yaml")))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            texts.Add(reader.ReadToEnd());
        }

        texts.Should().HaveCountGreaterThan(5);

        foreach (var text in texts)
        {
            var node = Parsed(text).Nodes.Keys.First();

            foreach (var name in TeamFields.Names.Select(one => one.Replace("<node>", node)))
            {
                var field = TeamFields.Find(Parsed(text), name).Value!;
                string[] value = field.Kind switch
                {
                    TeamFieldKind.List => ["one: two", "it's \"three\""],
                    TeamFieldKind.Number or TeamFieldKind.Money => ["7"],
                    TeamFieldKind.Flag => ["true"],
                    TeamFieldKind.Pairs => ["department=sales: north", "desk=2"],
                    _ => ["say: # this"],
                };

                var set = Set(text, name, value);
                Read(Parsed(set), field).Should().Equal(value, $"{name} in {text}");

                if (!field.Required)
                {
                    Read(Parsed(Unset(set, name)), field).Should().NotEqual(value);
                }
            }
        }
    }

    /// <summary>Reads a field from the team the runner would be given, so a path that names nothing it reads fails.</summary>
    private static IEnumerable<string> Read(TeamDefinition team, TeamField field)
    {
        object? at = team;

        foreach (var step in field.Path)
        {
            at = at is Dictionary<string, TeamNode> nodes
                ? nodes[step]
                : at!.GetType().GetProperty(string.Concat(step.Split('_').Select(one => char.ToUpperInvariant(one[0]) + one[1..])))!.GetValue(at);
        }

        return at switch
        {
            null => [],
            string one => [one],
            Dictionary<string, string> pairs => pairs.Select(one => $"{one.Key}={one.Value}"),
            IEnumerable<string> many => many,
            bool flag => [flag ? "true" : "false"],
            _ => [Convert.ToString(at, System.Globalization.CultureInfo.InvariantCulture)!],
        };
    }

    [Fact]
    public void Parameters_are_written_whole_unless_a_comment_would_go()
    {
        var plain = File.Replace("    role: role.reviewer   # reads only", "    role: role.reviewer\n    parameters:\n      desk: 1");
        var noted = plain.Replace("desk: 1", "desk: 1   # by the door\n      floor: 2");

        Parsed(Set(plain, "nodes.reviewer.parameters", "department=support")).Nodes["reviewer"].Parameters
            .Should().ContainSingle().Which.Value.Should().Be("support");
        TeamText.Set(noted, TeamFields.Find(Parsed(noted), "nodes.reviewer.parameters").Value!, ["desk=2"]).Failed.Should().BeTrue();
        TeamText.Set(plain, TeamFields.Find(Parsed(plain), "nodes.reviewer.parameters").Value!, ["desk=2", "desk=3"]).Error.Should().Contain("twice");
    }

    [Fact]
    public void Windows_line_endings_are_kept() =>
        Set(File.ReplaceLineEndings("\r\n"), "autonomy", "manual").Should().Be(File.Replace("autonomy: supervised", "autonomy: manual").ReplaceLineEndings("\r\n"));

    [Fact]
    public void A_value_shared_by_an_anchor_is_left_for_a_person()
    {
        const string shared = "name: crew\nlead: lead\nnodes:\n  lead: &one\n    role: role.project-lead\n  other: *one\n";

        var set = TeamText.Set(shared, TeamFields.Find(Parsed(shared), "nodes.other.role").Value!, ["role.reviewer"]);

        set.Failed.Should().BeTrue("changing one would change both");
    }

    [Theory]
    [InlineData("budget", "0")]
    [InlineData("budget", "-3")]
    [InlineData("turns-per-node", "many")]
    [InlineData("nodes.lead.worktree", "yes")]
    [InlineData("autonomy", " ")]
    [InlineData("nodes.lead.parameters", "department")]
    [InlineData("nodes.lead.parameters", "=sales")]
    [InlineData("nodes.lead.parameters", "department=")]
    public void A_value_the_field_cannot_hold_is_refused(string field, string value) =>
        TeamText.Set(File, TeamFields.Find(Parsed(File), field).Value!, [value]).Failed.Should().BeTrue();

    [Theory]
    [InlineData("name")]
    [InlineData("gates.outward")]
    [InlineData("nodes.nobody.role")]
    [InlineData("nodes.lead")]
    [InlineData("wall-clock")]
    [InlineData("stop_when")]
    public void What_is_not_a_field_is_refused(string field) =>
        TeamFields.Find(Parsed(File), field).Failed.Should().BeTrue();
}
