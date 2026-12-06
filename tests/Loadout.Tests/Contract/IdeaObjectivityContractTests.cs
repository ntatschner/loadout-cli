using FluentAssertions;
using Loadout.Core.Ideas;
using Loadout.Models.Ideas;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Contract;

/// <summary>
/// <c>loadout idea level</c> and <c>idea accept --yes</c> through the real
/// executable: the level an idea follows and whose it is, and a kept concern
/// that disagrees with the chosen option refusing acceptance from a script
/// until <c>--yes</c> says it was confirmed.
/// </summary>
[Collection(ContractCollection.Name)]
public sealed class IdeaObjectivityContractTests
{
    private const string Id = "status-page";

    /// <summary>
    /// A plan whose Storage layer recommends, and so chooses, a plain file,
    /// with a concern arguing for SQLite instead.
    /// </summary>
    private const string Plan =
        """{"contract":"idea/4","level":"balanced","understanding":"A private page.","questions":[],"plan":{"title":"Status page","layers":[{"name":"Storage","purpose":"Checks.","options":[{"title":"Plain file","detail":"","pros":[],"cons":[],"recommended":true},{"title":"SQLite","detail":"","pros":[],"cons":[],"recommended":false}]}],"additions":[],"concerns":[{"what":"A plain file loses checks when two writers race.","why":"Data loss.","insteadDo":"Use SQLite.","layer":"L1","option":"L1b","sources":[]}],"project":{"slug":"homelab","is_new":false,"name":"","reason":"It watches the lab."}}}""";

    [BuiltCliFact]
    public async Task Idea_level_sets_and_clears_an_ideas_own_level_and_refuses_one_that_is_not()
    {
        using var loadout = new LoadoutProcess();
        loadout.Environment["LOADOUT_LOCAL"] = "1";
        await SeedAsync(loadout, keep: false);

        var set = await loadout.RunAsync("idea", "level", Id, "challenge", "--global", "--json");
        set.ExitCode.Should().Be(0, set.StandardError);

        var level = (await Show(loadout)).GetProperty("level");
        level.GetProperty("effective").GetString().Should().Be("challenge");
        level.GetProperty("source").GetString().Should().Be("idea");
        level.GetProperty("changed").GetBoolean().Should().BeTrue("the plan there was made at balanced");

        var wrong = await loadout.RunAsync("idea", "level", Id, "harsh", "--global");
        wrong.ExitCode.Should().NotBe(0);
        (await Show(loadout)).GetProperty("level").GetProperty("effective").GetString()
            .Should().Be("challenge", "a refused level changes nothing");

        var cleared = await loadout.RunAsync("idea", "level", Id, "default", "--global");
        cleared.ExitCode.Should().Be(0, cleared.StandardError);

        level = (await Show(loadout)).GetProperty("level");
        level.GetProperty("effective").GetString().Should().Be("balanced", "an idea with no level of its own follows the machine's, balanced when unset");
        level.GetProperty("source").GetString().Should().Be("machine");
    }

    [BuiltCliFact]
    public async Task Accept_refuses_a_disagreeing_kept_concern_from_a_script_and_takes_it_with_yes()
    {
        using var loadout = new LoadoutProcess();
        loadout.Environment["LOADOUT_LOCAL"] = "1";
        var (slug, workspace) = await SeedAsync(loadout, keep: true);

        var refused = await loadout.RunAsync("idea", "accept", Id, "--global", "--to", slug, "--non-interactive");

        refused.ExitCode.Should().Be(11, "with no terminal to ask on, accept needs --yes");
        (refused.StandardError + refused.StandardOutput).Should().Contain("C1 argues for 'SQLite'").And.Contain("--yes");
        Directory.GetFiles(workspace, $"{Id}.md", SearchOption.AllDirectories).Should().BeEmpty("a refusal writes nothing");

        var accepted = await loadout.RunAsync("idea", "accept", Id, "--global", "--to", slug, "--non-interactive", "--yes");

        accepted.ExitCode.Should().Be(0, accepted.StandardError + accepted.StandardOutput);

        var task = await loadout.RunAsync("task", "show", Id, "--project", slug, "--json");
        task.ExitCode.Should().Be(0, task.StandardError);
        task.StandardOutput.Should().Contain(IdeaWork.ConstraintsHeading)
            .And.Contain("Instead: Use SQLite.", "a kept concern goes on the task as a constraint");
    }

    private static async Task<System.Text.Json.JsonElement> Show(LoadoutProcess loadout)
    {
        var shown = await loadout.RunAsync("idea", "show", Id, "--global", "--json");
        shown.ExitCode.Should().Be(0, shown.StandardError);

        return shown.Json();
    }

    /// <summary>
    /// A registered project and an idea with the plan above on the
    /// workspace-wide list, made by the real service elsewhere and copied in,
    /// because nothing but an agent's round gives an idea a plan.
    /// </summary>
    private static async Task<(string Slug, string Workspace)> SeedAsync(LoadoutProcess loadout, bool keep)
    {
        var repository = Path.Combine(loadout.Home, "homelab");
        await Repository(repository);

        var added = await loadout.RunAsync("project", "add", repository, "--json");
        added.ExitCode.Should().Be(0, added.StandardError);
        var slug = added.Json().GetProperty("id").GetString()!;

        var status = await loadout.RunAsync("workspace", "status", "--json");
        var workspace = status.Json().GetProperty("localPath").GetString()!;

        using var space = new TemporaryWorkspace();
        var place = new IdeaPlace(null, Id);

        (await space.Ideas.CaptureAsync(null, "Status page", "me", id: Id)).Succeeded.Should().BeTrue();
        (await space.Ideas.RecordReplyAsync(place, IdeaReply.Read(Plan).Value!)).Succeeded.Should().BeTrue();

        if (keep)
        {
            (await space.Ideas.JudgeAsync(place, "C1", IdeaVerdict.Keep)).Succeeded.Should().BeTrue();
        }

        var ideas = Path.Combine(workspace, "ideas");
        Directory.CreateDirectory(ideas);
        File.Copy(Path.Combine(space.Workspace.LocalPath, "ideas", $"{Id}.yaml"), Path.Combine(ideas, $"{Id}.yaml"));
        File.Copy(Path.Combine(space.Workspace.LocalPath, "tasks.yaml"), Path.Combine(workspace, "tasks.yaml"), overwrite: true);

        return (slug, workspace);
    }

    private static async Task Repository(string directory)
    {
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "README.md"), "# Homelab\n");

        await Git(directory, "init", "-q");
        await Git(directory, "remote", "add", "origin", "https://github.com/example/homelab.git");
        await Git(directory, "add", "-A");
        await Git(directory, "-c", "user.email=t@example.com", "-c", "user.name=T", "commit", "-q", "-m", "first");
    }

    private static async Task Git(string directory, params string[] arguments)
    {
        var start = new System.Diagnostics.ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = System.Diagnostics.Process.Start(start)!;

        await process.WaitForExitAsync();
    }
}
