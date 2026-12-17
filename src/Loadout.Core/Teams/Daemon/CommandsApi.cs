using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Loadout.Core.Security;
using Loadout.Models;
using Loadout.Models.Results;
using Loadout.Platform.Abstractions;

namespace Loadout.Core.Teams.Daemon;

/// <summary>One positional argument of a command, as its settings declare it.</summary>
public sealed record StudioArgument(string Name, int Position, bool Required, bool Many, string Description);

/// <summary>One option of a command, as its settings declare it.</summary>
/// <param name="Name">The long name, with its dashes: <c>--project</c>.</param>
/// <param name="Short">The short name with its dash, if it has one.</param>
/// <param name="Kind"><c>flag</c> takes no value, <c>value</c> one, <c>values</c> one or more, <c>optional</c> may take one.</param>
/// <param name="ValueName">What the value is called in the help, for a placeholder.</param>
/// <param name="Description">The help line.</param>
/// <param name="Required">Whether the parser refuses the command without it.</param>
/// <param name="Global">Whether every command has it, so a form can tuck it away.</param>
/// <param name="Choices">The values it accepts, when they are a fixed set.</param>
public sealed record StudioOption(
    string Name,
    string? Short,
    string Kind,
    string? ValueName,
    string Description,
    bool Required,
    bool Global,
    IReadOnlyList<string> Choices);

/// <summary>A command as Studio's forms see it: what it is, what it takes, and what running it would do.</summary>
public sealed record StudioCommand(
    string Path,
    string Description,
    string Category,
    string Example,
    bool Runnable,
    StudioReach Reach,
    IReadOnlyList<StudioArgument> Arguments,
    IReadOnlyList<StudioOption> Options);

/// <summary>
/// The commands Studio may run and the way to run one, supplied by whoever
/// starts the server.
/// </summary>
/// <remarks>
/// An interface here and its implementation beside the commands, because the
/// catalogue is built where the parser is configured and Core does not reach
/// it. Running one hands the words to the same command tree inside the
/// daemon, seen here as the child it used to be, so a job is exactly what
/// typing the command would have done.
/// </remarks>
public interface IStudioCommands
{
    /// <summary>Every command, with its arguments and options.</summary>
    IReadOnlyList<StudioCommand> Catalogue { get; }

    /// <summary>Runs <c>loadout</c> with these words after it, its output piped back.</summary>
    Task<OperationResult<IPipedProcess>> StartAsync(IReadOnlyList<string> words, CancellationToken ct);

    /// <summary>
    /// How many times running a command has started this launcher as a child
    /// it waits on. Zero is what running them in the daemon is for.
    /// </summary>
    long LauncherChildren => 0;

    /// <summary>
    /// Runs a command typed in a terminal, drawn for that terminal, or null
    /// where commands are not run for the command line.
    /// </summary>
    IPipedProcess? Forward(IReadOnlyList<string> words, ForwardedTerminal terminal) => null;
}

/// <summary>One command run from Studio, while it runs and after.</summary>
public sealed class CommandJob
{
    /// <remarks>The words are already through the redactor: they are shown and written down, never run.</remarks>
    internal CommandJob(string id, string kind, string path, IReadOnlyList<string> words, string? origin, DateTimeOffset startedAt)
    {
        Id = id;
        Kind = kind;
        Path = path;
        Words = words;
        Origin = origin;
        StartedAt = startedAt;
        Line = CommandJobs.Checked("loadout " + string.Join(' ', words.Select(CommandsApi.Quoted)));
    }

    /// <summary>What the page names it by.</summary>
    public string Id { get; }

    /// <summary><c>command</c>, <c>team-start</c> or <c>team-pickup</c>.</summary>
    public string Kind { get; }

    /// <summary>The command it ran.</summary>
    public string Path { get; }

    /// <summary>Everything after <c>loadout</c>, with any secret in it taken out.</summary>
    /// <remarks>The words the command was run with are handed to it and kept nowhere.</remarks>
    public IReadOnlyList<string> Words { get; }

    /// <summary>The key the control that started it sent, stored and never interpreted.</summary>
    public string? Origin { get; }

    /// <summary>The team run it started or picked up, once it has ended.</summary>
    public string? RunId { get; internal set; }

    /// <summary>When it started.</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>When it ended, while it has not.</summary>
    public DateTimeOffset? EndedAt { get; internal set; }

    /// <summary>
    /// <c>running</c>, <c>done</c>, <c>failed</c>, <c>cancelled</c>, or
    /// <c>interrupted</c> when the daemon stopped while it ran.
    /// </summary>
    public string State { get; internal set; } = "running";

    /// <summary>The exit code, once it has one.</summary>
    public int? ExitCode { get; internal set; }

    /// <summary>Whether its output was longer than is kept.</summary>
    public bool Truncated { get; internal set; }

    internal StringBuilder Output { get; } = new();

    internal StringBuilder Error { get; } = new();

    internal IPipedProcess? Process { get; set; }

    internal bool CancelAsked { get; set; }

    /// <summary>Cancels the work of a job with no process of its own.</summary>
    internal CancellationTokenSource? Stopping { get; init; }

    /// <summary>
    /// Asked when somebody cancels it: while this answers true, the job is not
    /// cancelled. A team start sets it once the run exists, because from then
    /// on the run is stopped from its own entry, not from the job that started it.
    /// </summary>
    public Func<bool>? Uncancellable { get; set; }

    private readonly TaskCompletionSource _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once it has ended.</summary>
    /// <remarks>
    /// Read after its state has changed from running, this is already
    /// complete, which can be a moment before how it ended is written down:
    /// the state is set first and the journal written after. Awaited while it
    /// is still running, it completes only once the ending is written.
    /// </remarks>
    public Task Settled => State == "running" ? _settled.Task : Task.CompletedTask;

    internal void Settle() => _settled.TrySetResult();

    /// <summary>Where it is written down, or null when it is kept in memory only.</summary>
    internal JobJournal? Journal { get; set; }

    /// <summary>Whether its output is read from its files rather than held here.</summary>
    internal bool OnDisk { get; set; }

    /// <summary>The line as somebody would type it, each word quoted where it has to be, with any secret taken out.</summary>
    public string Line { get; }
}

/// <summary>
/// The commands Studio has run, and the team starts and pick-ups it has
/// followed.
/// </summary>
/// <remarks>
/// <para>
/// Each command is handed to the launcher's own parser, so nothing here
/// implements what a command does: the parser is handed the words and
/// decides. Its output is kept for the page, capped, and passed through the
/// secret redactor line by line; its words are redacted when the job is made.
/// None of it goes to the daemon's log, which is told only which command ran.
/// </para>
/// <para>
/// Given a <see cref="JobJournal"/>, as the daemon gives it one under
/// <c>&lt;State&gt;/jobs</c>, every job and its output is written there and
/// read back when the daemon starts again: finished jobs with what they said,
/// and a job the daemon stopped under as interrupted. The newest hundred
/// finished are kept, and every running one. Without one, as tests build it,
/// jobs live in memory and are lost with the process.
/// </para>
/// </remarks>
public sealed class CommandJobs
{
    /// <summary>How much of a job's standard output is kept.</summary>
    internal const int OutputLimit = 2 * 1024 * 1024;

    /// <summary>How much of its standard error.</summary>
    internal const int ErrorLimit = 128 * 1024;

    /// <summary>How many finished jobs are remembered.</summary>
    internal const int Kept = 100;

    /// <summary>How many may run at once.</summary>
    /// <remarks>
    /// Eight is more than a person clicks through; a page stuck in a loop is
    /// held to it rather than filling the daemon with work.
    /// </remarks>
    internal const int Running = 8;

    private readonly IStudioCommands _commands;
    private readonly TimeProvider _time;
    private readonly Action<string>? _ran;
    private readonly ConcurrentDictionary<string, CommandJob> _jobs = new(StringComparer.Ordinal);
    private int _stamp;

    /// <summary>Creates the list.</summary>
    /// <param name="commands">The catalogue and the way to run a command.</param>
    /// <param name="time">The clock.</param>
    /// <param name="ran">
    /// Told the command each time one starts, for the terminal serving the
    /// page: a page that can change things should not do it unseen. Only the
    /// command's name, never the words after it.
    /// </param>
    /// <param name="journal">Where jobs are written down to outlive the daemon, or null to keep them in memory only.</param>
    public CommandJobs(IStudioCommands commands, TimeProvider time, Action<string>? ran = null, JobJournal? journal = null)
    {
        ArgumentNullException.ThrowIfNull(commands);
        ArgumentNullException.ThrowIfNull(time);

        _commands = commands;
        _time = time;
        _ran = ran;
        _journal = journal;

        foreach (var job in journal?.Replayed ?? [])
        {
            _jobs[job.Id] = job;
        }
    }

    private readonly JobJournal? _journal;

    /// <summary>How many jobs are running now.</summary>
    public int RunningCount => _jobs.Values.Count(job => job.State == "running");

    /// <summary>The catalogue the jobs are run from.</summary>
    public IStudioCommands Commands => _commands;

    /// <summary>
    /// Why a command may not start now, given its path, or null when it may:
    /// the daemon waiting to restart refuses new runs.
    /// </summary>
    public Func<string, string?>? Holding { get; init; }

    /// <summary>
    /// Told what went wrong keeping the jobs, such as a journal that could not
    /// be written, for the daemon's log. Never a job's words or output.
    /// </summary>
    public Action<string>? Warning { get; init; }

    /// <summary>Changes whenever a job starts or ends, for the event stream to notice.</summary>
    public int Stamp => Volatile.Read(ref _stamp);

    /// <summary>Every job remembered, newest first.</summary>
    public IReadOnlyList<CommandJob> All => [.. _jobs.Values.OrderByDescending(job => job.StartedAt).ThenByDescending(job => job.Id, StringComparer.Ordinal)];

    /// <summary>One job, if it is remembered.</summary>
    public CommandJob? Find(string id) => _jobs.TryGetValue(id, out var job) ? job : null;

    /// <summary>
    /// Checks what the page asked for and starts it.
    /// </summary>
    /// <param name="path">The command, as the catalogue names it.</param>
    /// <param name="words">Everything after the command's name, as the form built it.</param>
    /// <param name="watchOnly">Whether this server only watches, which allows only commands that read.</param>
    /// <param name="ct">Stops the start, not the job.</param>
    public Task<OperationResult<CommandJob>> StartAsync(
        string path, IReadOnlyList<string> words, bool watchOnly, CancellationToken ct) =>
        StartAsync(path, words, watchOnly, origin: null, ct);

    /// <summary>
    /// Checks what the page asked for and starts it, remembering which
    /// control asked.
    /// </summary>
    /// <param name="path">The command, as the catalogue names it.</param>
    /// <param name="words">Everything after the command's name, as the form built it.</param>
    /// <param name="watchOnly">Whether this server only watches, which allows only commands that read.</param>
    /// <param name="origin">The control's key, kept with the job so the control can find it again.</param>
    /// <param name="ct">Stops the start, not the job.</param>
    public async Task<OperationResult<CommandJob>> StartAsync(
        string path, IReadOnlyList<string> words, bool watchOnly, string? origin, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(words);

        var command = _commands.Catalogue.FirstOrDefault(one => string.Equals(one.Path, path, StringComparison.Ordinal));

        if (command is null)
        {
            return OperationResult<CommandJob>.Fail($"There is no command called 'loadout {path}'.", ExitCode.InvalidArguments);
        }

        if (Refusal(command, words, watchOnly) is { } refused)
        {
            return OperationResult<CommandJob>.Fail(refused, ExitCode.PolicyViolation);
        }

        if (Holding?.Invoke(path) is { } held)
        {
            return OperationResult<CommandJob>.Fail(held, ExitCode.PolicyViolation);
        }

        if (_jobs.Values.Count(job => job.State == "running") >= Running)
        {
            return OperationResult<CommandJob>.Fail(
                $"{Running} commands are already running from Studio. Wait for one to finish, or cancel one.",
                ExitCode.PolicyViolation);
        }

        var started = await LaunchAsync(path, words, origin, ct).ConfigureAwait(false);

        if (started.Failed)
        {
            return started;
        }

        var job = started.Value!;

        Add(job);
        _ran?.Invoke(path);

        _ = FollowAsync(job, announce: true);

        return OperationResult<CommandJob>.Ok(job);
    }

    /// <summary>
    /// Keeps a job for work with no process of its own to follow, such as a
    /// team start, which ends when the work says how it went.
    /// </summary>
    /// <param name="kind"><c>team-start</c> or <c>team-pickup</c>.</param>
    /// <param name="path">The command it stands for.</param>
    /// <param name="words">Everything after <c>loadout</c>; redacted before it is kept.</param>
    /// <param name="origin">The control's key.</param>
    /// <param name="work">
    /// The work, handed the job (to say things into it with <see cref="Say"/>)
    /// and a token that cancelling the job cancels; it answers how it ended.
    /// </param>
    public CommandJob Track(
        string kind,
        string path,
        IReadOnlyList<string> words,
        string? origin,
        Func<CommandJob, CancellationToken, Task<(string State, int? Exit, string? RunId)>> work)
    {
        ArgumentException.ThrowIfNullOrEmpty(kind);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(work);

        var job = new CommandJob(NewId(), kind, path, CheckedWords(words), origin, _time.GetUtcNow())
        {
            Stopping = new CancellationTokenSource(),
        };

        Add(job);
        _ = TrackAsync(job, work);

        return job;
    }

    /// <summary>Says a line into a job's output, or its error, checked for secrets first.</summary>
    public void Say(CommandJob job, string line, bool error = false)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(line);

        var into = error ? job.Error : job.Output;

        foreach (var one in line.Split('\n'))
        {
            Keep(job, into, one, error, error ? ErrorLimit : OutputLimit);
        }
    }

    private void Add(CommandJob job)
    {
        if (_journal is not null)
        {
            job.Journal = _journal;
            _journal.Started(job);
        }

        _jobs[job.Id] = job;
        Forget();
        Interlocked.Increment(ref _stamp);
    }

    private async Task TrackAsync(CommandJob job, Func<CommandJob, CancellationToken, Task<(string State, int? Exit, string? RunId)>> work)
    {
        try
        {
            var (state, exit, runId) = await work(job, job.Stopping!.Token).ConfigureAwait(false);

            job.ExitCode = exit;
            job.RunId = runId;
            job.State = job.CancelAsked && state != "done" ? "cancelled" : state;
        }
        catch (OperationCanceledException) when (job.CancelAsked)
        {
            job.State = "cancelled";
        }
#pragma warning disable CA1031 // The work is somebody else's; whatever it throws ends the job rather than leaving it running for good.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Say(job, ex.Message, error: true);
            job.State = "failed";
        }
        finally
        {
            Ended(job);
            job.Stopping!.Dispose();
        }
    }

    /// <summary>Writes down how a job ended, and from then on reads its output from its files.</summary>
    /// <remarks>
    /// A journal that cannot be written is said to the daemon's log and the
    /// job keeps its output in memory: this runs in the finally of the work
    /// that followed the job, and throwing there would skip what comes after.
    /// </remarks>
    private void Ended(CommandJob job)
    {
        job.EndedAt = _time.GetUtcNow();

        if (job.Journal is { } journal && WroteEnding(journal, job))
        {
            lock (job.Output)
            {
                lock (job.Error)
                {
                    job.OnDisk = true;
                    job.Output.Clear();
                    job.Error.Clear();
                }
            }
        }

        Interlocked.Increment(ref _stamp);
        job.Settle();
    }

    private bool WroteEnding(JobJournal journal, CommandJob job)
    {
        try
        {
            journal.Ended(job);

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warning?.Invoke(Checked($"Could not write down how job {job.Id} ended: {ex.Message}"));

            return false;
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];

    /// <summary>
    /// Runs a command that only reads and waits for what it says, for a page
    /// to show, without keeping it as a job.
    /// </summary>
    /// <remarks>
    /// The pages read through the same commands somebody would type, so what
    /// they show is what the terminal shows. These are not jobs: a page reading
    /// its projects every time it opens would bury what somebody ran by hand,
    /// and the daemon's terminal is not told about them either. Anything that
    /// would change something is refused here whether or not the server only
    /// watches; that goes through <see cref="StartAsync(string, IReadOnlyList{string}, bool, string?, CancellationToken)"/>, where it is seen.
    /// </remarks>
    public async Task<OperationResult<CommandJob>> ReadAsync(
        string path, IReadOnlyList<string> words, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(words);

        var command = _commands.Catalogue.FirstOrDefault(one => string.Equals(one.Path, path, StringComparison.Ordinal));

        if (command is null)
        {
            return OperationResult<CommandJob>.Fail($"There is no command called 'loadout {path}'.", ExitCode.InvalidArguments);
        }

        if (Refusal(command, words, watchOnly: true) is { } refused)
        {
            return OperationResult<CommandJob>.Fail(
                command.Reach.Effect is StudioEffect.Changes && !command.Reach.Reads(words)
                    ? $"'loadout {path}' changes something, so a page cannot read with it. Run it as a job."
                    : refused,
                ExitCode.PolicyViolation);
        }

        if (!await _reading.WaitAsync(ReadFor, ct).ConfigureAwait(false))
        {
            return OperationResult<CommandJob>.Fail("Too many pages are reading at once. Try again in a moment.", ExitCode.PolicyViolation);
        }

        try
        {
            var started = await LaunchAsync(path, words, origin: null, ct).ConfigureAwait(false);

            if (started.Failed)
            {
                return started;
            }

            var job = started.Value!;
            var following = FollowAsync(job, announce: false);

            // A read that has not finished in time is stopped rather than left
            // holding a slot: the page waiting on it has long since given up.
            if (await Task.WhenAny(following, Task.Delay(ReadFor, ct)).ConfigureAwait(false) != following)
            {
                job.CancelAsked = true;
                job.Process?.Kill();
                await following.ConfigureAwait(false);
            }

            return OperationResult<CommandJob>.Ok(job);
        }
        finally
        {
            _reading.Release();
        }
    }

    /// <summary>How long a page's read may take.</summary>
    /// <remarks>
    /// Two minutes because 'usage' reads every transcript in the period, which
    /// took twenty seconds for thirty days on a machine with months of them.
    /// </remarks>
    internal static readonly TimeSpan ReadFor = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _reading = new(Running, Running);

    /// <summary>Starts the command with --non-interactive and its input closed.</summary>
    private async Task<OperationResult<CommandJob>> LaunchAsync(string path, IReadOnlyList<string> words, string? origin, CancellationToken ct)
    {
        // Never asked anything: a job has nobody at a prompt, and a question
        // it waits on would hold it open for good. Every command takes this.
        List<string> line = [.. path.Split(' '), .. words];

        if (!line.Contains("--non-interactive", StringComparer.Ordinal))
        {
            line.Add("--non-interactive");
        }

        // The job keeps the words with any secret taken out, since they are
        // shown and written down; the command is handed them as they were.
        var job = new CommandJob(NewId(), "command", path, CheckedWords(line), origin, _time.GetUtcNow());
        var started = await _commands.StartAsync(line, ct).ConfigureAwait(false);

        if (started.Failed)
        {
            return OperationResult<CommandJob>.Fail(started.Error!, started.ExitCode);
        }

        job.Process = started.Value!;

        // The child is never asked anything, so its input closes at once and a
        // prompt that slipped past --non-interactive reads the end of it.
        await job.Process.CloseInputAsync().ConfigureAwait(false);

        return OperationResult<CommandJob>.Ok(job);
    }

    /// <summary>Stops a running job and what it started.</summary>
    /// <returns>False when there is nothing running by that id, or the job refuses: see <see cref="CommandJob.Uncancellable"/>.</returns>
    public bool Cancel(string id)
    {
        if (Find(id) is not { State: "running" } job)
        {
            return false;
        }

        if (job.Uncancellable?.Invoke() == true)
        {
            return false;
        }

        if (job.Process is { } process)
        {
            job.CancelAsked = true;
            process.Kill();

            return true;
        }

        if (job.Stopping is { } stopping)
        {
            job.CancelAsked = true;

            try
            {
                stopping.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It ended as it was cancelled.
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Why this cannot be run from the page, or null when it can.
    /// </summary>
    /// <remarks>
    /// The parser checks the words properly when the child starts. This only
    /// holds the line to what the form could have built: positional words
    /// that are not options, and options this command declares. Anything
    /// else is a page doing something its form does not offer.
    /// </remarks>
    internal static string? Refusal(StudioCommand command, IReadOnlyList<string> words, bool watchOnly)
    {
        switch (command.Reach.Effect)
        {
            case StudioEffect.TerminalOnly:
                return $"'loadout {command.Path}' {command.Reach.Reason}. Run it in a terminal.";

            case StudioEffect.Session:
                return $"'loadout {command.Path}' asks as it goes, so Studio opens it in a terminal of its own rather than running it as a job.";
        }

        if (!command.Runnable)
        {
            return $"'loadout {command.Path}' is a group of commands. Choose one of them.";
        }

        if (watchOnly && !command.Reach.Reads(words))
        {
            return $"This dashboard is only watching, so it cannot run 'loadout {command.Path}'. Run it in a terminal.";
        }

        var options = command.Options.ToDictionary(option => option.Name, StringComparer.Ordinal);

        foreach (var option in command.Options.Where(option => option.Short is not null))
        {
            options.TryAdd(option.Short!, option);
        }

        StudioCoverage.Refused.TryGetValue(command.Path, out var refused);

        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];

            // An empty word is how a setting is cleared, as config set <key> "" does,
            // so it is passed on; a NUL is never meant and cannot be.
            if (word.Contains('\0', StringComparison.Ordinal))
            {
                return "One of the words has a NUL in it.";
            }

            if (word.Length == 0 || word[0] != '-')
            {
                continue;
            }

            var name = word.Split('=', 2)[0];

            if (!options.TryGetValue(name, out var option))
            {
                return $"'loadout {command.Path}' has no option '{name}'.";
            }

            if (refused is not null && refused.TryGetValue(option.Name, out var why))
            {
                return $"Studio does not pass {option.Name}: {why}. Run it in a terminal.";
            }

            // A value given as the next word is skipped, so a value is never
            // mistaken for a positional argument. The parser refuses a value
            // that starts with a dash anyway, so the form joins those with '='.
            if (option.Kind is "value" or "values" && !word.Contains('=', StringComparison.Ordinal))
            {
                i++;
            }
        }

        return null;
    }

    private async Task FollowAsync(CommandJob job, bool announce)
    {
        var process = job.Process!;

        try
        {
            await Task.WhenAll(
                ReadAsync(process.Output, job, error: false),
                ReadAsync(process.Error, job, error: true)).ConfigureAwait(false);

            var code = await process.Exited.ConfigureAwait(false);

            job.ExitCode = code;
            job.State = job.CancelAsked ? "cancelled" : code == 0 ? "done" : "failed";
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            job.State = job.CancelAsked ? "cancelled" : "failed";
        }
        finally
        {
            try
            {
                if (announce)
                {
                    Ended(job);
                }
                else
                {
                    job.EndedAt = _time.GetUtcNow();
                }
            }
            finally
            {
                await process.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task ReadAsync(TextReader reader, CommandJob job, bool error)
    {
        var into = error ? job.Error : job.Output;
        var limit = error ? ErrorLimit : OutputLimit;

        // Read to the end regardless of the cap, or the child blocks on a full
        // pipe and never exits.
        while (await reader.ReadLineAsync(CancellationToken.None).ConfigureAwait(false) is { } line)
        {
            Keep(job, into, line, error, limit);
        }
    }

    /// <summary>Keeps one line, checked, in memory and in the job's file, unless it is past the cap.</summary>
    private static void Keep(CommandJob job, StringBuilder into, string line, bool error, int limit)
    {
        lock (into)
        {
            if (into.Length + line.Length + 1 > limit)
            {
                job.Truncated = true;

                return;
            }

            var checkedLine = Checked(line);

            into.Append(checkedLine).Append('\n');
            job.Journal?.Wrote(job, checkedLine, error);
        }
    }

    /// <summary>
    /// The words as they are shown and written down: each one checked, and a
    /// word the redactor would take as the value of the words before it
    /// replaced whole.
    /// </summary>
    /// <remarks>
    /// The redactor reads a flag and its value across a space
    /// (<c>--api-token value</c>), and a header across two
    /// (<c>Authorization: Bearer value</c>), so a word checked on its own can
    /// pass when the line it belongs to would not. Each word is read again
    /// after the two before it, quoted as the line quotes them, and wherever
    /// that reading differs from the words read apart, the word goes.
    /// </remarks>
    internal static IReadOnlyList<string> CheckedWords(IReadOnlyList<string> words)
    {
        var shown = new string[words.Count];

        for (var i = 0; i < words.Count; i++)
        {
            shown[i] = Checked(words[i]);

            if (i == 0)
            {
                continue;
            }

            var from = Math.Max(0, i - 2);
            var before = string.Join(' ', words.Skip(from).Take(i - from).Select(CommandsApi.Quoted));
            var word = CommandsApi.Quoted(words[i]);

            if (!string.Equals(Checked(before + " " + word), Checked(before) + " " + Checked(word), StringComparison.Ordinal))
            {
                shown[i] = SecretRedactor.Placeholder;
            }
        }

        return shown;
    }

    /// <summary>
    /// A line with any secret in it replaced, or withheld when it cannot be checked.
    /// </summary>
    /// <remarks>
    /// The redactor gives up on a long run of characters with no separators,
    /// and text it could not check is not served.
    /// </remarks>
    internal static string Checked(string line)
    {
        try
        {
            return SecretRedactor.Redact(line);
        }
        catch (RegexMatchTimeoutException)
        {
            return "[a line too long to check for secrets was left out]";
        }
    }

    private void Forget()
    {
        foreach (var old in _jobs.Values
            .Where(job => job.State != "running")
            .OrderByDescending(job => job.StartedAt)
            .Skip(Kept))
        {
            _jobs.TryRemove(old.Id, out _);
            _journal?.Forget(old.Id);
        }
    }
}

/// <summary>Studio's commands and jobs under <c>/api/v1/commands</c> and <c>/api/v1/jobs</c>.</summary>
/// <remarks>
/// <list type="table">
/// <item><term>GET /api/v1/commands</term><description>Every command, its arguments, options and reach.</description></item>
/// <item><term>GET /api/v1/jobs</term><description>The jobs remembered, newest first, without their output; <c>?origin=</c> only those a control started.</description></item>
/// <item><term>POST /api/v1/jobs</term><description><c>{"path", "words", "origin"}</c>: 202 with the job, or 400 or 403 with why not.</description></item>
/// <item><term>GET /api/v1/jobs/{id}</term><description>One job with its output.</description></item>
/// <item><term>DELETE /api/v1/jobs/{id}</term><description>Cancels it.</description></item>
/// <item><term>POST /api/v1/read</term><description><c>{"path", "words"}</c> for a command that only reads: 200 with what it said, kept nowhere.</description></item>
/// </list>
/// </remarks>
internal static class CommandsApi
{
    public const string CommandsRoot = "/api/v1/commands";

    public const string JobsRoot = "/api/v1/jobs";

    public const string ReadRoot = "/api/v1/read";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed record Asked(string? Path, List<string>? Words, string? Origin = null);

    /// <summary>How long a control's key may be.</summary>
    internal const int OriginLimit = 200;

    /// <summary>A word quoted as a shell would need it, for showing the line.</summary>
    internal static string Quoted(string word) =>
        word.Length > 0 && word.All(c => char.IsLetterOrDigit(c) || "-_./:=@,+%".Contains(c, StringComparison.Ordinal))
            ? word
            : "'" + word.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    public static async Task HandleAsync(HttpListenerContext context, CommandJobs jobs, string path, bool watchOnly, CancellationToken ct)
    {
        var method = context.Request.HttpMethod;

        if (path == CommandsRoot && method == "GET")
        {
            await JsonAsync(context, 200, jobs.Commands.Catalogue).ConfigureAwait(false);

            return;
        }

        if (path == ReadRoot && method == "POST")
        {
            if (await AskedAsync(context, ct).ConfigureAwait(false) is not { Path: { Length: > 0 } reading } asked)
            {
                await DashboardServer.WriteAsync(context, 400, "text/plain; charset=utf-8",
                    "The body should be JSON naming a 'path', with its 'words' after it.").ConfigureAwait(false);

                return;
            }

            var read = await jobs.ReadAsync(reading, asked.Words ?? [], ct).ConfigureAwait(false);

            if (read.Failed)
            {
                await DashboardServer.WriteAsync(context, read.ExitCode == ExitCode.PolicyViolation ? 403 : 400,
                    "text/plain; charset=utf-8", read.Error!).ConfigureAwait(false);

                return;
            }

            await JsonAsync(context, 200, Shown(read.Value!, withOutput: true)).ConfigureAwait(false);

            return;
        }

        if (path == JobsRoot && method == "GET")
        {
            // The path arrives without its query, so the key is read from the request.
            var origin = context.Request.QueryString["origin"];

            await JsonAsync(context, 200, jobs.All
                .Where(job => origin is null || string.Equals(job.Origin, origin, StringComparison.Ordinal))
                .Select(job => Shown(job, withOutput: false))).ConfigureAwait(false);

            return;
        }

        if (path == JobsRoot && method == "POST")
        {
            var asked = await AskedAsync(context, ct).ConfigureAwait(false);

            if (asked?.Path is not { Length: > 0 } command)
            {
                await DashboardServer.WriteAsync(context, 400, "text/plain; charset=utf-8",
                    "The body should be JSON naming a 'path', with its 'words' after it.").ConfigureAwait(false);

                return;
            }

            if (asked.Origin is { } key && (key.Length > OriginLimit || key.Any(char.IsControl)))
            {
                await DashboardServer.WriteAsync(context, 400, "text/plain; charset=utf-8",
                    $"The 'origin' should be at most {OriginLimit} printable characters.").ConfigureAwait(false);

                return;
            }

            var started = await jobs.StartAsync(command, asked.Words ?? [], watchOnly, asked.Origin, ct).ConfigureAwait(false);

            if (started.Failed)
            {
                await DashboardServer.WriteAsync(context, started.ExitCode == ExitCode.PolicyViolation ? 403 : 400,
                    "text/plain; charset=utf-8", started.Error!).ConfigureAwait(false);

                return;
            }

            await JsonAsync(context, 202, Shown(started.Value!, withOutput: false)).ConfigureAwait(false);

            return;
        }

        if (path.StartsWith(JobsRoot + "/", StringComparison.Ordinal))
        {
            var id = path[(JobsRoot.Length + 1)..];

            if (jobs.Find(id) is not { } job)
            {
                await DashboardServer.WriteAsync(context, 404, "text/plain; charset=utf-8",
                    "There is no such job. Finished jobs are kept until a hundred newer ones have finished.").ConfigureAwait(false);

                return;
            }

            if (method == "GET")
            {
                await JsonAsync(context, 200, Shown(job, withOutput: true)).ConfigureAwait(false);

                return;
            }

            if (method == "DELETE")
            {
                if (watchOnly)
                {
                    await DashboardServer.WriteAsync(context, 403, "text/plain; charset=utf-8",
                        "This dashboard is only watching, so it cannot cancel anything.").ConfigureAwait(false);

                    return;
                }

                if (!jobs.Cancel(id) && job is { State: "running", Uncancellable: { } refuses } && refuses())
                {
                    await DashboardServer.WriteAsync(context, 409, "text/plain; charset=utf-8",
                        "That run has started, so this job cannot be cancelled. Stop the run from its own entry.").ConfigureAwait(false);

                    return;
                }

                context.Response.StatusCode = 204;
                context.Response.Close();

                return;
            }
        }

        await DashboardServer.WriteAsync(context, 405, "text/plain; charset=utf-8",
            "Commands are read with GET; jobs are started with POST, read with GET and cancelled with DELETE.").ConfigureAwait(false);
    }

    private static async Task<Asked?> AskedAsync(HttpListenerContext context, CancellationToken ct)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<Asked>(context.Request.InputStream, Json, ct).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static object Shown(CommandJob job, bool withOutput)
    {
        string? output = null, error = null;

        if (withOutput)
        {
            var onDisk = false;

            lock (job.Output)
            {
                lock (job.Error)
                {
                    // Held here while it runs; read from its files once it has ended.
                    onDisk = job.OnDisk;

                    if (!onDisk)
                    {
                        output = job.Output.ToString();
                        error = job.Error.ToString();
                    }
                }
            }

            if (onDisk && job.Journal is { } journal)
            {
                (output, error) = journal.Read(job.Id);
            }
        }

        return new
        {
            id = job.Id,
            kind = job.Kind,
            origin = job.Origin,
            runId = job.RunId,
            path = job.Path,
            line = job.Line,
            state = job.State,
            exitCode = job.ExitCode,
            startedAt = job.StartedAt,
            endedAt = job.EndedAt,
            truncated = job.Truncated,
            output,
            error,
        };
    }

    private static Task JsonAsync(HttpListenerContext context, int status, object body) =>
        DashboardServer.WriteAsync(context, status, "application/json; charset=utf-8", JsonSerializer.Serialize(body, Json));
}
