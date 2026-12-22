using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// What a person said "don't ask again" to during a run, listed and taken back.
/// </summary>
/// <remarks>
/// What has to hold: the list shows what the answerer would allow, a revoke
/// makes the next call like it asked about again, a run written by an older
/// build still lists, and a revoke never loses an agreement made beside it.
/// </remarks>
public sealed class RunGrantsTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "loadout-grants-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private static NodePolicy Policy() => new(
        "20261208-1200-abcd",
        "implementer",
        "role.implementer",
        Allow: ["Read"],
        Deny: [],
        Ask: true);

    [Fact]
    public void A_run_with_nothing_agreed_lists_nothing()
    {
        RunGrants.In(_directory).Should().BeEmpty();
    }

    [Fact]
    public void Each_grant_is_listed_with_its_role_its_words_and_when()
    {
        RunGrants.Agree(_directory, "role.implementer", "Bash(git status:*)", Noon);
        RunGrants.Agree(_directory, "role.reviewer", "Edit", Noon.AddMinutes(5));

        RunGrants.In(_directory).Should().BeEquivalentTo(
            [
                new RunGrant("role.implementer", "Bash(git status:*)", AskWording.Rule("Bash(git status:*)"), Noon),
                new RunGrant("role.reviewer", "Edit", "Edit", Noon.AddMinutes(5)),
            ],
            options => options.WithStrictOrdering());
    }

    [Fact]
    public void A_revoked_grant_is_asked_about_again()
    {
        const string command = """{"command":"git status --short"}""";

        NodePermissions.Agree(_directory, "role.implementer", "Bash(git status:*)", Noon);
        NodePermissions.Decide(Policy() with { Agreed = NodePermissions.Agreed(_directory, "role.implementer") }, "Bash", command)
            .Allowed.Should().BeTrue("it was agreed to");

        RunGrants.Revoke(_directory, "role.implementer", "Bash(git status:*)", Noon.AddMinutes(1)).Should().BeTrue();

        var decision = NodePermissions.Decide(
            Policy() with { Agreed = NodePermissions.Agreed(_directory, "role.implementer") }, "Bash", command);

        decision.Allowed.Should().BeFalse();
        NodePermissions.Askable(Policy(), decision).Should().BeTrue("taking it back puts the call to a person again rather than refusing it");
        RunGrants.In(_directory).Should().BeEmpty();
    }

    [Fact]
    public void A_revoke_takes_back_only_the_rule_and_role_it_names()
    {
        RunGrants.Agree(_directory, "role.implementer", "Edit", Noon);
        RunGrants.Agree(_directory, "role.implementer", "Bash(ls:*)", Noon);
        RunGrants.Agree(_directory, "role.reviewer", "Edit", Noon);

        RunGrants.Revoke(_directory, "role.implementer", "Edit", Noon).Should().BeTrue();

        RunGrants.For(_directory, "role.implementer").Should().Equal("Bash(ls:*)");
        RunGrants.For(_directory, "role.reviewer").Should().Equal("Edit");
    }

    [Fact]
    public void Revoking_what_is_not_in_force_writes_nothing()
    {
        RunGrants.Revoke(_directory, "role.implementer", "Edit", Noon).Should().BeFalse();

        File.Exists(Path.Combine(_directory, NodePermissions.AgreedFileName("role.implementer"))).Should().BeFalse();
    }

    [Fact]
    public void Agreeing_again_after_a_revoke_puts_it_back()
    {
        RunGrants.Agree(_directory, "role.implementer", "Edit", Noon);
        RunGrants.Revoke(_directory, "role.implementer", "Edit", Noon.AddMinutes(1));
        RunGrants.Agree(_directory, "role.implementer", "Edit", Noon.AddMinutes(2));

        RunGrants.In(_directory).Should().ContainSingle()
            .Which.At.Should().Be(Noon.AddMinutes(2), "the time is when it was given this time");
    }

    [Fact]
    public void Agreeing_twice_lists_it_once_from_the_first_time()
    {
        RunGrants.Agree(_directory, "role.implementer", "Edit", Noon);
        RunGrants.Agree(_directory, "role.implementer", "Edit", Noon.AddMinutes(3));

        RunGrants.In(_directory).Should().ContainSingle().Which.At.Should().Be(Noon);

        RunGrants.Revoke(_directory, "role.implementer", "Edit", Noon.AddMinutes(4));

        RunGrants.In(_directory).Should().BeEmpty("one revoke takes it away, however often it was agreed");
    }

    [Fact]
    public void A_run_written_by_an_older_build_still_lists_and_can_be_revoked()
    {
        // Before anything but the rule was kept, each line was the rule alone,
        // and the role was only the file's name.
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            Path.Combine(_directory, NodePermissions.AgreedFileName("role.implementer")),
            "\"Bash(git status:*)\"\n\"Edit\"\n");

        RunGrants.In(_directory).Should().BeEquivalentTo(
            [
                new RunGrant("role.implementer", "Bash(git status:*)", AskWording.Rule("Bash(git status:*)"), null),
                new RunGrant("role.implementer", "Edit", "Edit", null),
            ],
            options => options.WithStrictOrdering());

        RunGrants.Revoke(_directory, "role.implementer", "Edit", Noon).Should().BeTrue();

        NodePermissions.Agreed(_directory, "role.implementer").Should().Equal("Bash(git status:*)");
    }

    [Fact]
    public void Half_a_line_from_a_write_in_progress_is_skipped()
    {
        RunGrants.Agree(_directory, "role.implementer", "Edit", Noon);
        File.AppendAllText(Path.Combine(_directory, NodePermissions.AgreedFileName("role.implementer")), "{\"revoked\":\"Ed");

        RunGrants.For(_directory, "role.implementer").Should().Equal("Edit");
    }

    [Fact]
    public void A_revoke_is_appended_so_an_agreement_made_beside_it_is_kept()
    {
        RunGrants.Agree(_directory, "role.implementer", "Edit", Noon);
        var path = Path.Combine(_directory, NodePermissions.AgreedFileName("role.implementer"));
        var before = File.ReadAllText(path);

        RunGrants.Revoke(_directory, "role.implementer", "Edit", Noon);

        File.ReadAllText(path).Should().StartWith(before, "nothing written earlier is rewritten");
    }

    [Fact]
    public void A_grant_for_every_role_reaches_every_role_s_nodes()
    {
        const string command = """{"command":"git apply fix.patch"}""";

        RunGrants.Agree(_directory, RunGrants.EveryRole, "Bash(git apply:*)", Noon);

        foreach (var role in (string[])["role.implementer", "role.reviewer"])
        {
            NodePermissions.Decide(Policy() with { Role = role, Agreed = NodePermissions.Agreed(_directory, role) }, "Bash", command)
                .Allowed.Should().BeTrue($"it was allowed for every role, {role} included");
        }

        RunGrants.In(_directory).Should().ContainSingle().Which.Role.Should().Be(RunGrants.EveryRole);
        RunGrants.Named(RunGrants.EveryRole).Should().Be("every role");
    }

    [Fact]
    public void A_role_s_own_grants_and_every_role_s_are_both_in_force_each_once()
    {
        RunGrants.Agree(_directory, "role.implementer", "Edit", Noon);
        RunGrants.Agree(_directory, RunGrants.EveryRole, "Edit", Noon);
        RunGrants.Agree(_directory, RunGrants.EveryRole, "WebFetch", Noon);

        RunGrants.InForce(_directory, "role.implementer").Should().Equal("Edit", "WebFetch");
        RunGrants.InForce(_directory, "role.reviewer").Should().Equal("Edit", "WebFetch");
        RunGrants.For(_directory, "role.reviewer").Should().BeEmpty("a role's own file holds only its own");
    }

    [Fact]
    public void An_every_role_grant_is_taken_back_under_every_role_and_not_under_one()
    {
        RunGrants.Agree(_directory, RunGrants.EveryRole, "Edit", Noon);

        RunGrants.Revoke(_directory, "role.implementer", "Edit", Noon)
            .Should().BeFalse("it was not given to that role, and a revoke there would take nothing back");
        RunGrants.Revoke(_directory, RunGrants.EveryRole, "Edit", Noon).Should().BeTrue();

        RunGrants.InForce(_directory, "role.implementer").Should().BeEmpty();
    }
}
