using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace Loadout.Tests.Contract;

/// <summary>
/// Changing a team of yours from the built command line: that each command
/// reaches the file, that what a run would refuse is refused first, and that a
/// team that is not yours is left alone.
/// </summary>
[Collection(ContractCollection.Name)]
public sealed class TeamSetContractTests
{
    private const string Crew = """
        # Why this team exists.
        name: crew
        description: Does the work.
        lead: lead
        nodes:
          lead:
            role: role.project-lead
            delegates: [reviewer]
          reviewer:
            role: role.reviewer   # reads only
        rules:
          autonomy: supervised
          gates:
            merge: [reviewer]

        """;

    [BuiltCliFact]
    public async Task A_team_is_changed_a_field_and_a_node_at_a_time()
    {
        using var loadout = new LoadoutProcess();
        var file = await CrewAsync(loadout);

        await RunAsync(loadout, "team", "set", "crew", "allow-on-request", "npm install", "npx playwright install");
        await RunAsync(loadout, "team", "set", "crew", "nodes.reviewer.model", "opus");
        await RunAsync(loadout, "team", "set", "crew", "nodes.reviewer.parameters", "department=support");
        await RunAsync(loadout, "team", "set", "crew", "capabilities", "remedies");
        await RunAsync(loadout, "team", "node", "add", "crew", "checker", "--role", "role.verifier");
        await RunAsync(loadout, "team", "set", "crew", "merge", "checker", "reviewer");

        var shown = (await loadout.RunAsync("team", "show", "crew", "--json")).Json();

        shown.GetProperty("origin").GetString().Should().Be("workspace");
        shown.TryGetProperty("fixedBecause", out _).Should().BeFalse("it can be changed");
        Words(shown.GetProperty("rules").GetProperty("allowOnRequest")).Should().Equal("npm install", "npx playwright install");
        Words(shown.GetProperty("rules").GetProperty("gates").GetProperty("merge")).Should().Equal("checker", "reviewer");

        var nodes = shown.GetProperty("nodes").EnumerateArray().ToDictionary(one => one.GetProperty("name").GetString()!);
        Words(nodes["lead"].GetProperty("delegates")).Should().Equal("reviewer", "checker");
        nodes["reviewer"].GetProperty("model").GetString().Should().Be("opus");
        nodes["reviewer"].GetProperty("parameters").GetProperty("department").GetString().Should().Be("support");
        Words(shown.GetProperty("capabilities")).Should().Equal("remedies");
        Words(nodes["reviewer"].GetProperty("allowed")).Should().Contain("Bash(git log:*)");
        Words(nodes["reviewer"].GetProperty("denied")).Should().NotBeEmpty();

        await RunAsync(loadout, "team", "node", "remove", "crew", "checker");
        await RunAsync(loadout, "team", "unset", "crew", "allow-on-request");
        await RunAsync(loadout, "team", "unset", "crew", "nodes.reviewer.model");
        await RunAsync(loadout, "team", "unset", "crew", "nodes.reviewer.parameters");
        await RunAsync(loadout, "team", "unset", "crew", "capabilities");

        (await File.ReadAllTextAsync(file)).Should().Be(Crew, "every change was taken back, and nothing else was touched");
    }

    [BuiltCliFact]
    public async Task What_a_run_would_refuse_is_refused_before_it_is_written()
    {
        using var loadout = new LoadoutProcess();
        var file = await CrewAsync(loadout);

        foreach (var (words, exit) in new (string[], int)[]
        {
            (["team", "set", "crew", "nodes.reviewer.role", "role.nobody"], 2),
            (["team", "set", "crew", "allow-on-request", "git push"], 2),
            (["team", "set", "crew", "autonomy", "sometimes"], 2),
            (["team", "set", "crew", "capabilities", "telepathy"], 2),
            (["team", "set", "crew", "wall-clock", "4h"], 2),
            (["team", "set", "crew", "budget", "lots"], 2),
            (["team", "node", "remove", "crew", "lead"], 2),
            (["team", "node", "remove", "crew", "reviewer"], 2),
            (["team", "set", "iterating-project", "budget", "5"], 9),
        })
        {
            var refused = await loadout.RunAsync(words);

            refused.ExitCode.Should().Be(exit, $"{string.Join(' ', words)}: {refused.StandardOutput}{refused.StandardError}");
        }

        var preview = await loadout.RunAsync("team", "set", "crew", "budget", "5", "--dry-run", "--json");

        preview.ExitCode.Should().Be(0, preview.StandardError);
        preview.Json().GetProperty("changed").GetBoolean().Should().BeTrue();
        (await File.ReadAllTextAsync(file)).Should().Be(Crew);
        Directory.GetFiles(Path.GetDirectoryName(file)!).Should().ContainSingle();
    }

    private static string[] Words(JsonElement list) => [.. list.EnumerateArray().Select(one => one.GetString()!)];

    private static async Task RunAsync(LoadoutProcess loadout, params string[] words)
    {
        var run = await loadout.RunAsync(words);

        run.ExitCode.Should().Be(0, $"{string.Join(' ', words)}: {run.StandardOutput}{run.StandardError}");
    }

    private static async Task<string> CrewAsync(LoadoutProcess loadout)
    {
        var root = (await loadout.RunAsync("workspace", "status", "--json")).Json().GetProperty("localPath").GetString()!;
        var teams = Path.Combine(root, "global", "teams");

        Directory.CreateDirectory(Path.Combine(root, "projects"));
        Directory.CreateDirectory(teams);

        var file = Path.Combine(teams, "crew.yaml");
        await File.WriteAllTextAsync(file, Crew);

        return file;
    }
}
