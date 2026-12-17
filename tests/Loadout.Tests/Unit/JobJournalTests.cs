using System.Text.Json;
using FluentAssertions;
using Loadout.Core.Teams.Daemon;
using Loadout.Models.Results;
using Loadout.Platform.Abstractions;
using Loadout.Tests.Fakes;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// Studio's jobs written down under the state directory, so a restart of the
/// daemon keeps them.
/// </summary>
public sealed class JobJournalTests : IDisposable
{
    private const string GitHubTokenShape = "ghp_abcdefghijklmnopqrstuvwxyz0123";

    private static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "loadout-jobs-" + Guid.NewGuid().ToString("N"));
    private readonly Stub _commands = new();

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task A_journal_replays_finished_jobs_with_their_output()
    {
        string id;

        using (var journal = new JobJournal(_directory, TimeProvider.System))
        {
            var jobs = new CommandJobs(_commands, TimeProvider.System, journal: journal);
            _commands.Next = new StubProcessLauncher.StubPipedProcess("first line\nsecond line\n", exitCode: 0, error: "a warning");

            var started = await jobs.StartAsync("memory find", ["build"], watchOnly: false, origin: "memory/find", CancellationToken.None);
            id = started.Value!.Id;

            await EndedAsync(started.Value!);
        }

        using var again = new JobJournal(_directory, TimeProvider.System);
        var replayed = new CommandJobs(_commands, TimeProvider.System, journal: again).Find(id);

        replayed.Should().NotBeNull("a finished job outlives the daemon");
        replayed!.State.Should().Be("done");
        replayed.Origin.Should().Be("memory/find");

        var shown = Shown(replayed);

        shown.GetProperty("output").GetString().Should().Be("first line\nsecond line\n");
        shown.GetProperty("error").GetString().Should().Be("a warning\n");
    }

    [Fact]
    public async Task A_job_started_and_never_ended_is_interrupted_after_replay()
    {
        var journal = new JobJournal(_directory, TimeProvider.System);
        var jobs = new CommandJobs(_commands, TimeProvider.System, journal: journal);
        _commands.Next = StubProcessLauncher.StubPipedProcess.Hanging("working\n");

        var id = (await jobs.StartAsync("memory find", ["build"], watchOnly: false, CancellationToken.None)).Value!.Id;

        // The daemon stops here, and never writes the ending.
        journal.Dispose();

        using (var restarted = new JobJournal(_directory, TimeProvider.System))
        {
            var job = new CommandJobs(_commands, TimeProvider.System, journal: restarted).Find(id);

            job!.State.Should().Be("interrupted");
            job.EndedAt.Should().NotBeNull();
        }

        using var third = new JobJournal(_directory, TimeProvider.System);

        third.Replayed.Single(job => job.Id == id).State.Should().Be("interrupted", "the next reading agrees");
    }

    [Fact]
    public void A_torn_last_line_is_skipped_and_the_rest_replays()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, "journal.jsonl"),
            Start("aaaaaaaaaaaa", DateTimeOffset.UtcNow.AddMinutes(-2)) + "\n"
            + End("aaaaaaaaaaaa", "done") + "\n"
            + "{\"event\":\"start\",\"id\":\"bbbb");

        using var journal = new JobJournal(_directory, TimeProvider.System);

        journal.Replayed.Should().ContainSingle().Which.State.Should().Be("done");
    }

    [Fact]
    public async Task Compaction_keeps_the_newest_hundred_finished_and_every_running_job_and_deletes_the_rest_s_files()
    {
        Directory.CreateDirectory(_directory);

        var lines = new List<string>();
        var then = DateTimeOffset.UtcNow.AddDays(-1);

        for (var i = 0; i < 105; i++)
        {
            var id = $"done{i:D8}";

            lines.Add(Start(id, then.AddMinutes(i)));
            lines.Add(End(id, "done"));
            File.WriteAllText(Path.Combine(_directory, id + ".out"), "said\n");
        }

        File.WriteAllText(Path.Combine(_directory, "journal.jsonl"), string.Join('\n', lines) + "\n");

        using var journal = new JobJournal(_directory, TimeProvider.System);

        journal.Replayed.Count(job => job.State is "done").Should().Be(100);
        journal.Replayed.Should().NotContain(job => job.Id == "done00000004", "it is among the five oldest finished");

        for (var i = 0; i < 5; i++)
        {
            File.Exists(Path.Combine(_directory, $"done{i:D8}.out")).Should().BeFalse($"done{i:D8} is no longer kept");
        }

        File.Exists(Path.Combine(_directory, "done00000005.out")).Should().BeTrue();

        // A job running when the journal is rewritten is kept with it.
        var jobs = new CommandJobs(_commands, TimeProvider.System, journal: journal);
        _commands.Next = StubProcessLauncher.StubPipedProcess.Hanging("working\n");
        var running = (await jobs.StartAsync("memory find", ["build"], watchOnly: false, CancellationToken.None)).Value!.Id;

        journal.Compact();

        journal.Replayed.Should().Contain(job => job.Id == running && job.State == "running");
        journal.Replayed.Count(job => job.State is "done").Should().Be(100);
        File.ReadAllLines(Path.Combine(_directory, "journal.jsonl")).Should().HaveCount(201, "a start and an end for each finished, and a start for the running one");
    }

    [Fact]
    public async Task A_secret_in_the_words_or_output_never_reaches_any_file_under_the_directory()
    {
        using (var journal = new JobJournal(_directory, TimeProvider.System))
        {
            var jobs = new CommandJobs(_commands, TimeProvider.System, journal: journal);
            _commands.Next = new StubProcessLauncher.StubPipedProcess($"token {GitHubTokenShape}\n", exitCode: 0, error: $"also {GitHubTokenShape}");

            var started = await jobs.StartAsync("memory find", [GitHubTokenShape], watchOnly: false, CancellationToken.None);

            _commands.Started.Single().Should().Contain(GitHubTokenShape, "the command itself is handed the words as they were");

            await EndedAsync(started.Value!);
        }

        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
        {
            File.ReadAllText(file).Should().NotContain(GitHubTokenShape, $"{Path.GetFileName(file)} is on disk");
        }
    }

    [Fact]
    public async Task A_secret_flag_s_value_given_as_the_next_word_never_reaches_any_file_or_the_shown_words()
    {
        const string Value = "s3cr3t-value-123";
        CommandJob job;

        using (var journal = new JobJournal(_directory, TimeProvider.System))
        {
            var jobs = new CommandJobs(_commands, TimeProvider.System, journal: journal);
            _commands.Next = new StubProcessLauncher.StubPipedProcess("found\n", exitCode: 0);

            var started = await jobs.StartAsync("memory find", ["--api-token", Value], watchOnly: false, CancellationToken.None);

            started.Failed.Should().BeFalse(started.Error);
            job = started.Value!;
            _commands.Started.Single().Should().Contain(Value, "the command itself is handed the words as they were");

            await EndedAsync(job);
        }

        job.Words.Should().NotContain(word => word.Contains(Value, StringComparison.Ordinal), "the words are served to the page");
        job.Line.Should().NotContain(Value);

        foreach (var file in Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories))
        {
            File.ReadAllText(file).Should().NotContain(Value, $"{Path.GetFileName(file)} is on disk");
        }
    }

    [Fact]
    public async Task A_journal_that_cannot_be_written_when_a_job_ends_still_disposes_the_process_and_says_why()
    {
        var warnings = new List<string>();
        using var journal = new JobJournal(_directory, TimeProvider.System);
        var jobs = new CommandJobs(_commands, TimeProvider.System, journal: journal) { Warning = warnings.Add };
        var process = new Disposable(StubProcessLauncher.StubPipedProcess.Hanging("working\n"));
        _commands.Next = process;

        var job = (await jobs.StartAsync("memory find", ["build"], watchOnly: false, CancellationToken.None)).Value!;

        // Held open with no sharing, so appending the job's ending fails as a full or locked disk would.
        using (new FileStream(Path.Combine(_directory, "journal.jsonl"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            jobs.Cancel(job.Id).Should().BeTrue();

            var until = DateTime.UtcNow.AddSeconds(10);

            while (!process.Disposed)
            {
                DateTime.UtcNow.Should().BeBefore(until, "the process is disposed however the journal fares");
                await Task.Delay(20);
            }
        }

        job.State.Should().Be("cancelled");
        warnings.Should().ContainSingle().Which.Should().Contain(job.Id);
    }

    private static JsonElement Shown(CommandJob job) =>
        JsonSerializer.SerializeToElement(CommandsApi.Shown(job, withOutput: true));

    private static async Task EndedAsync(CommandJob job)
    {
        var until = DateTime.UtcNow.AddSeconds(10);

        while (job.EndedAt is null || job.State == "running")
        {
            DateTime.UtcNow.Should().BeBefore(until, "the job should have ended");
            await Task.Delay(20);
        }

        // Ended writes the journal after the state; give it the moment it takes.
        await Task.Delay(100);
    }

    private static string Start(string id, DateTimeOffset at) =>
        JsonSerializer.Serialize(new { @event = "start", id, kind = "command", path = "memory find", words = new[] { "memory", "find" }, startedAt = at }, Camel);

    private static string End(string id, string state) =>
        JsonSerializer.Serialize(new { @event = "end", id, state, exitCode = 0, endedAt = DateTimeOffset.UtcNow, truncated = false }, Camel);

    private sealed class Stub : IStudioCommands
    {
        public IReadOnlyList<StudioCommand> Catalogue { get; } =
        [
            new("memory find", "Find", "Memory", "", true, new StudioReach("commands", StudioEffect.Reads),
                [new StudioArgument("QUERY", 0, true, false, "")],
                [new StudioOption("--api-token", null, "value", "TOKEN", "", false, false, [])]),
        ];

        public IPipedProcess Next { get; set; } = new StubProcessLauncher.StubPipedProcess(string.Empty, exitCode: 0);

        public List<IReadOnlyList<string>> Started { get; } = [];

        public Task<OperationResult<IPipedProcess>> StartAsync(IReadOnlyList<string> words, CancellationToken ct)
        {
            Started.Add(words);

            return Task.FromResult(OperationResult<IPipedProcess>.Ok(Next));
        }
    }

    /// <summary>A child that remembers whether it was disposed.</summary>
    private sealed class Disposable(IPipedProcess inner) : IPipedProcess
    {
        public bool Disposed { get; private set; }

        public int ProcessId => inner.ProcessId;

        public DateTimeOffset StartedAt => inner.StartedAt;

        public TextWriter Input => inner.Input;

        public TextReader Output => inner.Output;

        public TextReader Error => inner.Error;

        public Task<int> Exited => inner.Exited;

        public Task CloseInputAsync() => inner.CloseInputAsync();

        public void Kill() => inner.Kill();

        public async ValueTask DisposeAsync()
        {
            await inner.DisposeAsync();
            Disposed = true;
        }
    }
}
