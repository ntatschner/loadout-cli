using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Loadout.Models;
using Xunit;

namespace Loadout.Tests.Contract;

/// <summary>
/// <c>loadout team status</c> in plain words: one line for each live run when
/// no run is named, a run's story from a time with <c>--since</c>, and the
/// same words in <c>--json</c>.
/// </summary>
/// <remarks>
/// Two runs are planted as journals: one still going, one finished. Output is
/// compared with all whitespace collapsed, because redirected output wraps at
/// 80 columns. <c>LOADOUT_LOCAL</c> keeps a daemon on this machine from
/// answering in the launcher's place.
/// </remarks>
[Collection(ContractCollection.Name)]
public sealed class TeamStatusNarrativeContractTests
{
    private const string Live = "20261007-0900-ab12";
    private const string Ended = "20261006-0900-cd34";

    [BuiltCliFact]
    public async Task A_named_run_tells_its_current_round_without_debugging_details()
    {
        using var loadout = await PlantAsync();

        var shown = await loadout.RunAsync("team", "status", Live);

        shown.ExitCode.Should().Be(0, shown.StandardError);
        Words(shown.StandardOutput).Should()
            .Contain("iterating-project on storefront")
            .And.Contain("lead was working: writing the contract test")
            .And.Contain("$0.42")
            .And.NotContain("exchange(s)")
            .And.NotContain(loadout.Home);

        var detailed = await loadout.RunAsync("team", "status", Live, "--verbose");
        detailed.ExitCode.Should().Be(0, detailed.StandardError);
        Words(detailed.StandardOutput).Should().Contain("exchange(s)").And.Contain("journal:");
    }

    [BuiltCliFact]
    public async Task A_live_run_is_not_hidden_by_two_hundred_newer_finished_runs()
    {
        using var loadout = await PlantAsync();
        var runs = Path.Combine(State(loadout.Home), "teams", "runs");
        var finished = await File.ReadAllTextAsync(Path.Combine(runs, Ended, "journal.jsonl"));

        for (var index = 0; index < 200; index++)
        {
            var directory = Path.Combine(runs, $"20261008-0900-{index:x4}");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "journal.jsonl"), finished);
        }

        var shown = await loadout.RunAsync("team", "status");

        shown.ExitCode.Should().Be(0, shown.StandardError);
        Words(shown.StandardOutput).Should().Contain(Live);
    }

    [BuiltCliFact]
    public async Task Without_a_run_it_prints_one_line_for_each_live_run_and_nothing_else()
    {
        using var loadout = await PlantAsync();

        var shown = await loadout.RunAsync("team", "status");

        shown.ExitCode.Should().Be(0, shown.StandardError);

        var words = Words(shown.StandardOutput);

        Regex.Matches(words, Live).Count.Should().Be(1, "one line for the live run: " + words);
        words.Should().NotContain(Ended, "a finished run is not live");
        words.Should().Contain("iterating-project on storefront").And.Contain("$0.42");
        words.Should().MatchRegex(@"\d+d \d\dh", "the line carries how long the run has been going");
        words.Should().NotContain("exchange", "per-node exchange counts are for the full view");
        words.Should().NotContain(loadout.Home, "no paths");
        words.Should().NotContain("lead role.project-lead", "no node rows");
    }

    [BuiltCliFact]
    public async Task Since_tells_the_story_from_that_time_on()
    {
        using var loadout = await PlantAsync();

        var early = await loadout.RunAsync("team", "status", Live, "--since", "2026-10-07T09:00:30Z");
        var late = await loadout.RunAsync("team", "status", Live, "--since", "2026-10-07T09:00:45Z");

        early.ExitCode.Should().Be(0, early.StandardError);
        late.ExitCode.Should().Be(0, late.StandardError);

        Words(early.StandardOutput).Should()
            .Contain($"{Live}: iterating-project on storefront, supervised: Add --since")
            .And.Contain("lead finished a turn costing $0.42")
            .And.Contain("1 round · ");

        Words(late.StandardOutput).Should().NotContain(
            "finished a turn costing", "the turn ended before the time asked for");
        Words(late.StandardOutput).Should().Contain("lead was working: writing the contract test");
    }

    [BuiltCliFact]
    public async Task Since_refuses_what_is_not_a_time()
    {
        using var loadout = await PlantAsync();

        var refused = await loadout.RunAsync("team", "status", Live, "--since", "the-other-day");

        refused.ExitCode.Should().Be((int)ExitCode.InvalidArguments, refused.StandardError);
        Words(refused.StandardOutput + refused.StandardError).Should().Contain("is not a time");
    }

    [BuiltCliFact]
    public async Task Since_without_a_run_is_refused()
    {
        using var loadout = await PlantAsync();

        var refused = await loadout.RunAsync("team", "status", "--since", "14:30");

        refused.ExitCode.Should().Be((int)ExitCode.InvalidArguments, refused.StandardOutput + refused.StandardError);
        Words(refused.StandardOutput + refused.StandardError).Should().Contain("it needs a run");
    }

    [BuiltCliFact]
    public async Task Since_as_a_local_time_of_day_tells_the_story_from_then()
    {
        using var loadout = await PlantAsync();

        // A time of day is today's date on the reader's clock, so this run's
        // journal is written around the previous local minute: one event half
        // a minute before it, one ten seconds after, both already past. In the
        // first minute of the day the previous minute is yesterday's, which a
        // time of day cannot name, so wait it out.
        const string today = "20261218-0900-ef56";
        var now = DateTimeOffset.Now;

        if (now.Hour == 0 && now.Minute == 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(61 - now.Second));
            now = DateTimeOffset.Now;
        }

        var since = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, now.Offset).AddMinutes(-1);

        var directory = Path.Combine(State(loadout.Home), "teams", "runs", today);
        Directory.CreateDirectory(directory);
        await File.WriteAllLinesAsync(Path.Combine(directory, "journal.jsonl"),
        [
            Event(since.AddMinutes(-2), null, "run.started", """{"team":"iterating-project","goal":"Add --since","autonomy":"supervised","rounds":3,"project":"storefront"}"""),
            Event(since.AddMinutes(-2).AddSeconds(1), null, "round.started", """{"round":1}"""),
            Event(since.AddMinutes(-2).AddSeconds(2), "lead", "node.launched", """{"role":"role.project-lead"}"""),
            Event(since.AddSeconds(-30), "lead", "node.turn", """{"round":1,"turns":4,"cost":0.42}"""),
            Event(since.AddSeconds(10), "lead", "node.doing", """{"doing":"writing the contract test"}"""),
        ]);

        var told = await loadout.RunAsync(
            "team", "status", today, "--since", since.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture));

        told.ExitCode.Should().Be(0, told.StandardError);

        var words = Words(told.StandardOutput);

        words.Should().Contain("lead was working: writing the contract test");
        words.Should().NotContain("finished a turn costing", "the turn ended before the local time asked for");
    }

    private static string Event(DateTimeOffset at, string? node, string kind, string data) =>
        $$"""{"at":"{{at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss+00:00", System.Globalization.CultureInfo.InvariantCulture)}}","run":"r","node":{{(node is null ? "null" : $"\"{node}\"")}},"kind":"{{kind}}","data":{{data}}}""";

    [BuiltCliFact]
    public async Task Json_carries_the_summary_and_the_story_beside_every_field_it_had()
    {
        using var loadout = await PlantAsync();

        var named = (await loadout.RunAsync("team", "status", Live, "--json")).Json();
        var latest = (await loadout.RunAsync("team", "status", "--json")).Json();

        foreach (var run in new[] { named, latest })
        {
            run.GetProperty("run").GetString().Should().Be(Live);
            run.GetProperty("summary").GetString().Should()
                .StartWith("iterating-project on storefront ").And.Contain("$0.42");
            run.GetProperty("story").ValueKind.Should().Be(JsonValueKind.Array);
            run.GetProperty("story").EnumerateArray().Select(one => one.GetString())
                .Should().Contain("lead finished a turn costing $0.42", "without --since the story starts at the current round");

            // Nothing that was there before has gone.
            run.GetProperty("cost").GetDecimal().Should().Be(0.42m);
            run.GetProperty("nodes").GetArrayLength().Should().Be(1);
            run.TryGetProperty("elapsedSeconds", out _).Should().BeTrue();
        }
    }

    /// <summary>A throwaway home with a live run and a finished one.</summary>
    private static async Task<LoadoutProcess> PlantAsync()
    {
        var loadout = new LoadoutProcess();
        loadout.Environment["LOADOUT_LOCAL"] = "1";

        var runs = Path.Combine(State(loadout.Home), "teams", "runs");

        Directory.CreateDirectory(Path.Combine(runs, Live));
        await File.WriteAllLinesAsync(Path.Combine(runs, Live, "journal.jsonl"),
        [
            """{"at":"2026-10-07T09:00:00+00:00","run":"r","node":null,"kind":"run.started","data":{"team":"iterating-project","goal":"Add --since","autonomy":"supervised","rounds":3,"project":"storefront"}}""",
            """{"at":"2026-10-07T09:00:01+00:00","run":"r","node":null,"kind":"round.started","data":{"round":1}}""",
            """{"at":"2026-10-07T09:00:02+00:00","run":"r","node":"lead","kind":"node.launched","data":{"role":"role.project-lead"}}""",
            """{"at":"2026-10-07T09:00:40+00:00","run":"r","node":"lead","kind":"node.turn","data":{"round":1,"turns":4,"cost":0.42}}""",
            """{"at":"2026-10-07T09:00:50+00:00","run":"r","node":"lead","kind":"node.doing","data":{"doing":"writing the contract test"}}""",
        ]);

        Directory.CreateDirectory(Path.Combine(runs, Ended));
        await File.WriteAllLinesAsync(Path.Combine(runs, Ended, "journal.jsonl"),
        [
            """{"at":"2026-10-06T09:00:00+00:00","run":"r","node":null,"kind":"run.started","data":{"team":"iterating-project","goal":"Something older","autonomy":"autonomous","rounds":1}}""",
            """{"at":"2026-10-06T09:05:00+00:00","run":"r","node":null,"kind":"run.finished","data":{"ended":"done","outcome":"done","cost":0.1,"rounds":1}}""",
        ]);

        return loadout;
    }

    private static string Words(string text) => Regex.Replace(text, @"\s+", " ");

    /// <summary>The launcher's state directory under a throwaway home, as each platform places it.</summary>
    private static string State(string home)
    {
        if (OperatingSystem.IsWindows())
        {
            return Path.Combine(home, "Local", "Loadout");
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(home, "Library", "Application Support", "Loadout", "state");
        }

        return Path.Combine(home, "data", "loadout");
    }
}
