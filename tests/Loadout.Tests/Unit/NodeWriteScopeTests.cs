using System.Text.Json;
using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// Where a node's file writes may land, whatever its rules allow.
/// </summary>
/// <remarks>
/// The tool catalogue's registry is safe only while a node can write nothing
/// of it but drafts and inbox: its verify records, audit log, heads and
/// version directories are files, and a node that could write them could
/// forge any of them. A role allowed <c>Write</c> used to be allowed it
/// everywhere, so the gate told any implementing node yes.
/// </remarks>
public sealed class NodeWriteScopeTests
{
    private static readonly string State = Path.Combine(Path.GetTempPath(), "loadout-scope-state");
    private static readonly string Catalogue = Path.Combine(State, "tools");
    private static readonly string Drafts = Path.Combine(Catalogue, "drafts");
    private static readonly string Inbox = Path.Combine(Catalogue, "inbox");
    private static readonly string Tree = Path.Combine(Path.GetTempPath(), "loadout-scope-tree");

    private static WriteScope Everyone() => new([Catalogue], [Drafts, Inbox]);

    private static WriteScope CatalogueWriter() => new([Catalogue], [Drafts, Inbox], [Drafts, Inbox]);

    /// <summary>An implementer as the roles ship it: Write and Edit, with nothing about where.</summary>
    private static NodePolicy Implementer(WriteScope? writes) => new(
        "20261207-1200-aaaa",
        "implementer/1",
        "role.implementer",
        ["Read", "Edit", "Write", "MultiEdit", "NotebookEdit", "Bash(echo :*)", "Bash(dotnet test:*)"],
        ["Bash(git push:*)"],
        Writes: writes);

    private static NodePolicy Creator() => new(
        "20261207-1200-aaaa",
        "creator",
        "role.tool-creator",
        ["Read", "Write", "Edit", "Bash(loadout tools show:*)"],
        ["Bash(loadout tools trust:*)"],
        Writes: CatalogueWriter());

    private static string File(string path) => JsonSerializer.Serialize(new { file_path = path });

    private static string Command(string command) => JsonSerializer.Serialize(new { command });

    public static TheoryData<string, string> ForgedRecords() => new()
    {
        { "Write", Path.Combine(Catalogue, "verified", "fix-it.yaml") },
        { "Edit", Path.Combine(Catalogue, "audit.jsonl") },
        { "MultiEdit", Path.Combine(Catalogue, "fix-it", "versions", "1", "manifest.yaml") },
        { "Write", Path.Combine(Catalogue, "heads.json") },

        // Climbing out of drafts is still the catalogue.
        { "Write", Path.Combine(Drafts, "..", "verified", "fix-it.yaml") },

        // A sibling whose name starts like drafts is not drafts.
        { "Write", Path.Combine(Catalogue, "drafts-old", "x.yaml") },
    };

    [Theory]
    [MemberData(nameof(ForgedRecords))]
    public void A_role_that_writes_cannot_write_the_catalogue_outside_drafts_and_inbox(string tool, string path)
    {
        var decision = NodePermissions.Decide(Implementer(Everyone()), tool, File(path));

        decision.Allowed.Should().BeFalse(decision.Reason);
        decision.Rule.Should().Be(NodePermissions.WriteScopeRule, "a forged record is not a question for a person");
        NodePermissions.Askable(Implementer(Everyone()) with { Ask = true }, decision).Should().BeFalse();
    }

    [Fact]
    public void A_notebook_in_the_catalogue_is_refused_by_its_own_path_name()
    {
        var input = JsonSerializer.Serialize(new { notebook_path = Path.Combine(Catalogue, "verified", "x.ipynb") });

        NodePermissions.Decide(Implementer(Everyone()), "NotebookEdit", input).Allowed.Should().BeFalse();
    }

    [Fact]
    public void What_a_person_agreed_to_does_not_reach_past_the_scope()
    {
        // "Yes, and don't ask again" for an edit is agreed to for the tool as
        // a whole, so it cannot be what lets a node into the catalogue.
        var policy = Implementer(Everyone()) with { Allow = ["Read"], Agreed = ["Write"] };

        NodePermissions.Decide(policy, "Write", File(Path.Combine(Catalogue, "verified", "x.yaml")))
            .Allowed.Should().BeFalse();
        NodePermissions.Decide(policy, "Write", File(Path.Combine(Tree, "src", "x.cs")))
            .Allowed.Should().BeTrue();
    }

    [Theory]
    [InlineData("drafts")]
    [InlineData("inbox")]
    public void Drafts_and_inbox_stay_writable(string open)
    {
        var path = Path.Combine(Catalogue, open, "fix-it", "manifest.yaml");

        NodePermissions.Decide(Implementer(Everyone()), "Write", File(path)).Allowed.Should().BeTrue();
        NodePermissions.Decide(Creator(), "Write", File(path)).Allowed.Should().BeTrue();
    }

    [Fact]
    public void A_node_still_writes_its_own_tree()
    {
        NodePermissions.Decide(Implementer(Everyone()), "Edit", File(Path.Combine(Tree, "src", "Program.cs")))
            .Allowed.Should().BeTrue();
    }

    [Fact]
    public void The_catalogue_writers_write_only_drafts_and_inbox()
    {
        var decision = NodePermissions.Decide(Creator(), "Write", File(Path.Combine(Tree, "src", "Program.cs")));

        decision.Allowed.Should().BeFalse(decision.Reason);
        decision.Rule.Should().Be(NodePermissions.WriteScopeRule);
        decision.Reason.Should().Contain(Drafts);
    }

    [Theory]
    [InlineData("src/Program.cs")]
    [InlineData(null)]
    public void A_write_whose_place_cannot_be_told_is_refused(string? path)
    {
        var input = path is null ? "{}" : File(path);

        NodePermissions.Decide(Implementer(Everyone()), "Write", input).Allowed.Should().BeFalse();
    }

    [Fact]
    public void A_policy_without_a_scope_judges_a_write_on_its_rules_alone()
    {
        // As every policy written before this was carried did, so a run picked
        // up again reads its old files the way they were meant.
        NodePermissions.Decide(Implementer(null), "Write", File(Path.Combine(Catalogue, "verified", "x.yaml")))
            .Allowed.Should().BeTrue();
    }

    [Fact]
    public void A_redirection_into_the_catalogue_is_refused()
    {
        var verified = Path.Combine(Catalogue, "verified", "x.yaml").Replace('\\', '/');

        var decision = NodePermissions.Decide(Implementer(Everyone()), "Bash", Command($"echo forged > {verified}"));

        decision.Allowed.Should().BeFalse(decision.Reason);
        decision.Rule.Should().Be(NodePermissions.WriteScopeRule);
    }

    [Fact]
    public void A_quoted_redirection_target_is_read_whole()
    {
        // A home directory with a space in it. Read to the first space, the
        // target was "C:/Users/Some and was judged as somewhere else entirely.
        var spaced = new WriteScope([Path.Combine(Path.GetTempPath(), "with space", "tools")], []);
        var target = Path.Combine(Path.GetTempPath(), "with space", "tools", "verified", "x.yaml").Replace('\\', '/');

        NodePermissions.Decide(Implementer(spaced), "Bash", Command($"echo forged > \"{target}\""))
            .Allowed.Should().BeFalse();
    }

    [Theory]
    [InlineData("dotnet test > results.txt")]
    [InlineData("dotnet test 2> errors/out.txt")]
    public void A_redirection_into_the_nodes_own_directory_is_still_allowed(string command)
    {
        NodePermissions.Decide(Implementer(Everyone()), "Bash", Command(command)).Allowed.Should().BeTrue();
    }

    [Theory]
    [InlineData("echo x > ../../state/tools/verified/x.yaml")]
    [InlineData("echo x > ~/state/tools/verified/x.yaml")]
    [InlineData("echo x > $LOCALAPPDATA/Loadout/state/tools/verified/x.yaml")]
    public void A_redirection_that_could_land_anywhere_is_refused(string command)
    {
        NodePermissions.Decide(Implementer(Everyone()), "Bash", Command(command)).Allowed.Should().BeFalse();
    }

    [Fact]
    public void A_catalogue_writer_redirects_only_into_drafts_and_inbox()
    {
        var draft = Path.Combine(Drafts, "fix-it.txt").Replace('\\', '/');

        NodePermissions.Decide(Creator(), "Bash", Command("loadout tools show x > notes.txt")).Allowed.Should().BeFalse();
        NodePermissions.Decide(Creator(), "Bash", Command($"loadout tools show x > {draft}")).Allowed.Should().BeTrue();
    }

    [Fact]
    public async Task A_scope_survives_the_trip_to_disk_and_back()
    {
        // The answerer is another process with nothing else to read it from.
        var directory = Path.Combine(Path.GetTempPath(), "loadout-policy-" + Guid.NewGuid().ToString("N"));

        try
        {
            var read = NodePermissions.Read(await NodePermissions.WriteAsync(directory, Creator()))!;

            read.Writes.Should().NotBeNull();
            read.Writes!.Closed.Should().Equal(Catalogue);
            read.Writes.Only.Should().Equal(Drafts, Inbox);
            NodePermissions.Decide(read, "Write", File(Path.Combine(Catalogue, "audit.jsonl"))).Allowed.Should().BeFalse();
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
