using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Loadout.Core.Teams;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// Every kind a run's journal is written with is known, and every known kind
/// can be told in a sentence.
/// </summary>
/// <remarks>
/// Two facts because either alone passes with a gap. Templates checked only
/// against <see cref="JournalKinds.All"/> say nothing of a kind a new writer
/// adds and nobody lists; a list checked only against the writers says
/// nothing of a kind the story cannot tell.
/// </remarks>
public sealed partial class JournalKindsCoverageTests
{
    private static readonly DateTimeOffset At = new(2026, 10, 7, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Every_kind_has_a_template()
    {
        var empty = JsonDocument.Parse("{}").RootElement;

        var undescribed = JournalKinds.All
            .Where(kind => RunNarrative.Undescribed(RunNarrative.Template(new RunEvent(At, "lead", kind, empty))))
            .ToList();

        undescribed.Should().BeEmpty("every kind a run writes needs a sentence in its story");
    }

    [Fact]
    public void Every_declared_kind_is_listed_and_has_a_template()
    {
        // All is written by hand, so a test that loops over it never meets a
        // constant somebody declared and forgot to list. Reading the constants
        // themselves closes that gap.
        var declared = DeclaredKinds(typeof(JournalKinds), typeof(RunFollowUps));

        // A reflection that finds nothing passes everything.
        declared.Should().HaveCountGreaterThan(50);

        var empty = JsonDocument.Parse("{}").RootElement;

        var unlisted = declared
            .Where(kind => !JournalKinds.All.Contains(kind.Kind, StringComparer.Ordinal))
            .Select(kind => $"{kind.Field} = {kind.Kind}")
            .ToList();

        var undescribed = declared
            .Where(kind => RunNarrative.Undescribed(RunNarrative.Template(new RunEvent(At, "lead", kind.Kind, empty))))
            .Select(kind => $"{kind.Field} = {kind.Kind}")
            .ToList();

        unlisted.Should().BeEmpty("a kind declared and left out of JournalKinds.All is unknown to the build");
        undescribed.Should().BeEmpty("every declared kind needs a sentence in a run's story");
    }

    private static IReadOnlyList<(string Field, string Kind)> DeclaredKinds(params Type[] types) =>
        [.. types.SelectMany(type => type
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(field => field is { IsLiteral: true, IsInitOnly: false } && field.FieldType == typeof(string))
            .Select(field => ($"{type.Name}.{field.Name}", (string)field.GetRawConstantValue()!)))];

    [Fact]
    public void A_kind_this_build_does_not_know_is_said_to_be_undescribed()
    {
        var empty = JsonDocument.Parse("{}").RootElement;

        RunNarrative.Template(new RunEvent(At, null, "run.bogus", empty))
            .Should().Be("the run did something this build cannot describe (run.bogus)");
    }

    [Fact]
    public void A_run_s_delivery_and_its_allowed_commands_are_told_in_words()
    {
        RunNarrative.Template(new RunEvent(At, null, JournalKinds.RunAllowed, JsonDocument.Parse("""{"rules":["Bash(git apply:*)","Bash(mkdir:*)"]}""").RootElement))
            .Should().Be("May run without asking: Bash(git apply:*), Bash(mkdir:*)");
        RunNarrative.Template(new RunEvent(At, null, JournalKinds.DeliveryOpened, JsonDocument.Parse("""{"pullRequest":"https://github.com/example/repo/pull/7"}""").RootElement))
            .Should().Be("Opened a draft pull request: https://github.com/example/repo/pull/7");
    }

    [Fact]
    public void The_delivery_gate_is_told_as_a_push_not_a_merge()
    {
        static string Told(string kind, string data) =>
            RunNarrative.Template(new RunEvent(At, null, kind, JsonDocument.Parse(data).RootElement)) ?? string.Empty;

        Told(JournalKinds.GateOpened, """{"gate":"deliver","branch":"teams-1"}""")
            .Should().Be("Asked to push teams-1 and open a draft pull request");
        Told(JournalKinds.GateDecided, """{"gate":"deliver","branch":"teams-1","allowed":true}""")
            .Should().Be("Push allowed");
        Told(JournalKinds.GateDecided, """{"gate":"deliver","branch":"teams-1","allowed":false}""")
            .Should().Be("Push refused");

        // The merge gate keeps its own words.
        Told(JournalKinds.GateOpened, """{"gate":"merge","branch":"teams-1"}""")
            .Should().Be("Merge gate open for teams-1");
        Told(JournalKinds.GateDecided, """{"gate":"merge","allowed":true}""")
            .Should().Be("Merge allowed");
    }

    [Fact]
    public void Every_written_kind_is_listed()
    {
        var written = WrittenKinds(SourceRoot());

        // A scan that finds nothing passes everything, so it must find the writers.
        written.Should().HaveCountGreaterThan(40);

        var unlisted = written
            .Where(kind => !JournalKinds.IsKnown(kind.Kind))
            .Select(kind => $"{kind.Kind} ({kind.File})")
            .ToList();

        unlisted.Should().BeEmpty("a kind a writer uses and JournalKinds.All never hears of has no template");
    }

    [Fact]
    public void A_comment_quoting_a_write_is_not_a_kind()
    {
        var root = Directory.CreateTempSubdirectory("journal-kinds-").FullName;

        try
        {
            File.WriteAllText(Path.Combine(root, "Writer.cs"), """
                // Each step calls WriteAsync("node.example") when it ends.
                /// <summary>Not <c>WriteAsync("doc.example")</c> either.</summary>
                await journal.WriteAsync("run.example", payload);
                """);

            WrittenKinds(root).Select(kind => kind.Kind).Should().Equal("run.example");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Every string literal passed first to a WriteAsync anywhere under src.</summary>
    /// <remarks>
    /// A UTF-8 literal (<c>"…"u8</c>) is a stream write, not a kind, and is
    /// left out by the pattern rather than by naming the file it is in. So is a
    /// call after <c>//</c> on its line: a comment explaining a write is not
    /// one, and counting it made a comment fail the suite.
    /// </remarks>
    internal static IReadOnlyList<(string Kind, string File)> WrittenKinds(string root) =>
        [.. Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .SelectMany(file => Written().Matches(File.ReadAllText(file))
                .Select(match => (match.Groups["kind"].Value, Path.GetFileName(file))))];

    [GeneratedRegex("""(?<!//[^\r\n]*)WriteAsync\(\s*"(?<kind>[^"\\]*)"(?!u8)""")]
    private static partial Regex Written();

    private static string SourceRoot([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "..", "src"));
}
