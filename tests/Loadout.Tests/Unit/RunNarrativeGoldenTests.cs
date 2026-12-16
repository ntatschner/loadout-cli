using System.Runtime.CompilerServices;
using System.Text;
using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// What a run's narrative says, pinned against journals at a fixed clock.
/// </summary>
/// <remarks>
/// <para>
/// The replay journals are what real runner scenarios write, normalised to
/// <c>&lt;t+N&gt;</c> milliseconds after an epoch and <c>&lt;run&gt;</c>; the
/// fixtures under <c>Narrative/</c> are written by hand for the states the
/// replays never reach: an owner gone, a projected overrun, a spent budget, a
/// question waiting.
/// </para>
/// <para>
/// Liveness and waiting questions are case data, not read from disk, so the
/// expected text depends on nothing but the journal and the clock. To accept
/// new text, run with <c>LOADOUT_ACCEPT_NARRATIVE=1</c> and read the diff.
/// </para>
/// </remarks>
public sealed class RunNarrativeGoldenTests
{
    private static readonly DateTimeOffset Epoch = new(2026, 10, 7, 9, 0, 0, TimeSpan.Zero);

    private const string RunId = "20261007-0900-gold";

    public static TheoryData<string> Cases => [.. All.Keys];

    private static readonly Dictionary<string, Case> All = new(StringComparer.Ordinal)
    {
        // Replays: milliseconds apart, so read a minute on.
        ["one-round-done"] = Replay(),
        ["folded-asks"] = Replay(),
        ["quiet-rounds"] = Replay(),
        ["budget-raised"] = Replay(),
        ["run-paused"] = Replay(),

        // Written by hand, in minutes.
        ["not-responding"] = new(
            "Narrative",
            Epoch.AddMinutes(30),
            Epoch.AddMinutes(4),
            new Liveness.NotResponding(new RunOwner(4242, Epoch.AddDays(-1), "BOX", Epoch))),
        ["projected-overrun"] = new("Narrative", Epoch.AddMinutes(12), Epoch.AddMinutes(10), new Liveness.Live()),
        ["spent-mid-round"] = new("Narrative", Epoch.AddMinutes(12), Epoch.AddMinutes(10), new Liveness.Live()),
        ["budget-spent-ending"] = new("Narrative", Epoch.AddMinutes(20), Epoch.AddMinutes(10), new Liveness.Finished()),
        ["finished"] = new("Narrative", Epoch.AddHours(2), Epoch.AddMinutes(5), new Liveness.Finished()),
        ["asking-gate"] = new(
            "Narrative",
            Epoch.AddMinutes(50),
            Epoch.AddMinutes(20),
            new Liveness.Live(),
            [new PendingAsk("q-1", "implementer/1", "role.implementer", "Bash", "dotnet test", Epoch.AddMinutes(46))]),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Renders_as_expected(string name)
    {
        var one = All[name];
        var events = Events(Path.Combine(Here(), one.Folder, Source(one.Folder, name)));
        var run = RunJournal.Fold(RunId, Path.Combine(Path.GetTempPath(), "loadout-narrative-none"), events);

        if (one.Gates is { } gates)
        {
            run = run with { Gates = gates };
        }

        var reasons = RunAttention.For(run, one.Now, one.Liveness);
        var narration = RunNarrative.For(run, events, one.Now, one.Liveness, reasons);
        var since = RunNarrative.Story(run, events, one.Now, one.Since);

        var text = new StringBuilder()
            .Append("headline: ").AppendLine(narration.Headline)
            .Append("now: ").AppendLine(narration.Now)
            .AppendLine("story:");

        foreach (var line in narration.Story)
        {
            text.Append("  ").AppendLine(line);
        }

        text.Append("since ").Append(one.Since.ToString("O", System.Globalization.CultureInfo.InvariantCulture)).AppendLine(":");

        foreach (var line in since)
        {
            text.Append("  ").AppendLine(line);
        }

        text.Append("totals: ").AppendLine(narration.Totals);

        var actual = text.ToString().ReplaceLineEndings("\n");
        var expected = Path.Combine(Here(), "Narrative", name + ".expected.txt");

        if (Environment.GetEnvironmentVariable("LOADOUT_ACCEPT_NARRATIVE") == "1")
        {
            File.WriteAllText(expected, actual);
        }

        File.Exists(expected).Should().BeTrue($"{expected} is the accepted text; run with LOADOUT_ACCEPT_NARRATIVE=1 to write it");
        actual.Should().Be(File.ReadAllText(expected).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void The_now_line_names_no_exchange_counts_and_no_paths()
    {
        foreach (var (name, one) in All)
        {
            var events = Events(Path.Combine(Here(), one.Folder, Source(one.Folder, name)));
            var run = RunJournal.Fold(RunId, Path.Combine(Path.GetTempPath(), "loadout-narrative-none"), events);
            var now = RunNarrative.Now(run, one.Now, one.Liveness, RunAttention.For(run, one.Now, one.Liveness));

            now.Should().NotContain("exchange", name).And.NotContain("journal", name).And.NotContain("\\", name);
        }
    }

    [Theory]
    [InlineData(45, "45s")]
    [InlineData(50 * 60, "50m")]
    [InlineData((2 * 60 + 5) * 60, "2h 05m")]
    [InlineData(((3 * 24) + 4) * 3600, "3d 04h")]
    public void Time_running_is_said_in_the_largest_unit_that_reads(int seconds, string said)
    {
        // A run left a few days read as "2191h 08m", which nobody can read at a glance.
        var events = Events(Path.Combine(Here(), "Narrative", "not-responding.jsonl"));
        var run = RunJournal.Fold(RunId, Path.Combine(Path.GetTempPath(), "loadout-narrative-none"), events);

        RunNarrative.Now(run, run.Started.AddSeconds(seconds), new Liveness.Live(), [])
            .Should().Contain($" · {said} · ");
    }

    private static Case Replay() =>
        new("Replay", Epoch.AddMinutes(1), Epoch.AddMilliseconds(5), new Liveness.Live());

    private static string Source(string folder, string name) =>
        folder == "Replay" ? name + ".expected.jsonl" : name + ".jsonl";

    private static IReadOnlyList<RunEvent> Events(string path)
    {
        var events = new List<RunEvent>();

        foreach (var raw in File.ReadAllLines(path))
        {
            var line = Times().Replace(raw, match => Epoch
                .AddMilliseconds(long.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
                .ToString("O", System.Globalization.CultureInfo.InvariantCulture))
                .Replace("<run>", RunId, StringComparison.Ordinal);

            if (RunJournal.Parse(line) is { } entry)
            {
                events.Add(entry);
            }
        }

        return events;
    }

    private static System.Text.RegularExpressions.Regex Times() => new("<t\\+(\\d+)>");

    private static string Here([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;

    private sealed record Case(
        string Folder,
        DateTimeOffset Now,
        DateTimeOffset Since,
        Liveness Liveness,
        IReadOnlyList<PendingAsk>? Gates = null);
}
