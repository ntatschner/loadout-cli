using System.Text.Json;
using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Contract;

/// <summary>
/// Changing a run's autonomy and widening what its nodes may do, while it goes,
/// through the commands Studio types.
/// </summary>
[Collection(ContractCollection.Name)]
public sealed class TeamPostureContractTests
{
    private const string Run = "20261217-1200-abcd";

    /// <summary>The output with the console's line wrapping taken back out: redirected, it wraps at 80 columns.</summary>
    private static string Unwrapped(string output) =>
        System.Text.RegularExpressions.Regex.Replace(output, @"\s+", " ");

    /// <summary>A run that started supervised and is still going, written by hand.</summary>
    private static async Task<string> GoingAsync(LoadoutProcess loadout, bool finished = false)
    {
        var doctor = (await loadout.RunAsync("doctor", "--json")).Json();
        var state = doctor.GetProperty("checks").EnumerateArray()
            .First(check => check.GetProperty("name").GetString() == "State").GetProperty("detail").GetString()!;

        var directory = Path.Combine(state, "teams", "runs", Run);
        Directory.CreateDirectory(directory);
        var now = DateTimeOffset.UtcNow;

        var lines = JsonSerializer.Serialize(new
        {
            at = now.AddMinutes(-5), run = Run, node = (string?)null, kind = "run.started",
            data = new { team = "fixer", goal = "Fix it.", autonomy = "supervised", project = "app" },
        }) + "\n";

        if (finished)
        {
            lines += JsonSerializer.Serialize(new
            {
                at = now.AddMinutes(-1), run = Run, node = (string?)null, kind = "run.finished",
                data = new { ended = "done" },
            }) + "\n";
        }

        await File.WriteAllTextAsync(Path.Combine(directory, "journal.jsonl"), lines);

        return directory;
    }

    [BuiltCliFact]
    public async Task A_running_run_s_autonomy_is_changed_said_and_not_changed_twice()
    {
        using var loadout = new LoadoutProcess();
        var directory = await GoingAsync(loadout);

        var dry = await loadout.RunAsync("team", "autonomy", Run, "--to", "autonomous", "--dry-run");
        dry.ExitCode.Should().Be(0, dry.StandardError);
        Unwrapped(dry.StandardOutput).Should().Contain("Nothing was written");
        File.Exists(Path.Combine(directory, RunControl.AutonomyFile)).Should().BeFalse("a dry run changes nothing");

        var changed = await loadout.RunAsync("team", "autonomy", Run, "--to", "autonomous", "--json");
        changed.ExitCode.Should().Be(0, changed.StandardError);
        var said = changed.Json();
        said.GetProperty("applied").GetBoolean().Should().BeTrue();
        said.GetProperty("was").GetString().Should().Be("supervised");
        RunControl.Autonomy(directory).Should().Be("autonomous");

        var again = await loadout.RunAsync("team", "autonomy", Run, "--to", "autonomous", "--json");
        again.ExitCode.Should().Be(0, again.StandardError);
        again.Json().GetProperty("applied").GetBoolean().Should().BeFalse("it is already autonomous");
    }

    [BuiltCliFact]
    public async Task An_autonomy_that_is_not_one_or_a_finished_run_is_refused()
    {
        using var loadout = new LoadoutProcess();
        var directory = await GoingAsync(loadout, finished: true);

        var reckless = await loadout.RunAsync("team", "autonomy", Run, "--to", "reckless");
        reckless.ExitCode.Should().Be(2, reckless.StandardOutput);
        Unwrapped(reckless.StandardError).Should().Contain("manual, supervised, autonomous");

        var finished = await loadout.RunAsync("team", "autonomy", Run, "--to", "autonomous");
        finished.ExitCode.Should().Be(2, finished.StandardOutput);
        Unwrapped(finished.StandardError).Should().Contain("team resume");
        File.Exists(Path.Combine(directory, RunControl.AutonomyFile)).Should().BeFalse();
    }

    [BuiltCliFact]
    public async Task A_command_and_a_tool_are_allowed_for_every_role_while_the_run_goes()
    {
        using var loadout = new LoadoutProcess();
        var directory = await GoingAsync(loadout);

        var allowed = await loadout.RunAsync("team", "grants", "allow", Run, "--allow", "git apply", "--allow", "WebFetch");
        allowed.ExitCode.Should().Be(0, allowed.StandardError);
        Unwrapped(allowed.StandardOutput).Should().Contain("every role");

        RunGrants.InForce(directory, "role.implementer").Should().Equal("Bash(git apply:*)", "WebFetch");

        var listed = (await loadout.RunAsync("team", "grants", Run, "--json")).Json().GetProperty("grants").EnumerateArray().ToList();
        listed.Select(one => one.GetProperty("role").GetString()).Should().AllBe(RunGrants.EveryRole);

        var one = await loadout.RunAsync("team", "grants", "allow", Run, "--allow", "mkdir", "--role", "role.reviewer");
        one.ExitCode.Should().Be(0, one.StandardError);
        RunGrants.For(directory, "role.reviewer").Should().Equal("Bash(mkdir:*)");
        RunGrants.InForce(directory, "role.implementer").Should().NotContain("Bash(mkdir:*)");
    }

    [BuiltCliFact]
    public async Task What_would_reach_past_a_run_s_keys_is_refused_and_nothing_written()
    {
        using var loadout = new LoadoutProcess();
        var directory = await GoingAsync(loadout);

        foreach (var asked in (string[])["git push", "mcp__github__create_pull_request", "Agent"])
        {
            var refused = await loadout.RunAsync("team", "grants", "allow", Run, "--allow", asked);
            refused.ExitCode.Should().Be(2, refused.StandardOutput);
            Unwrapped(refused.StandardError).Should().Contain($"'{asked}' cannot be allowed");
        }

        RunGrants.In(directory).Should().BeEmpty();
    }
}
