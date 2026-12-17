using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Loadout.Core.Teams.Daemon;

/// <summary>
/// Where Studio's jobs are written down, so they outlive the daemon.
/// </summary>
/// <remarks>
/// <para>
/// One directory: <c>journal.jsonl</c>, appended a line when a job starts and
/// a line when it ends, and each job's output in <c>&lt;id&gt;.out</c> and
/// its error in <c>&lt;id&gt;.err</c>, appended as the lines arrive. Nothing
/// reaches it unchecked: the words are redacted when the job is made, and each
/// output line has been through <see cref="CommandJobs.Checked"/> before it is
/// handed here.
/// </para>
/// <para>
/// Read back when it is made. A job that started and never ended was cut off
/// by the daemon stopping, so it is written down as interrupted, and the next
/// reading agrees. A last line half written when the process died is skipped.
/// The journal is rewritten from what is kept once it grows long, and the
/// files of a job no longer kept are deleted with it.
/// </para>
/// <para>
/// Owned by the daemon, one per process, and never resolved per command:
/// a command inside the daemon gets services of its own.
/// </para>
/// </remarks>
public sealed class JobJournal : IDisposable
{
    /// <summary>How long the journal may grow before it is rewritten from what is kept.</summary>
    internal const int CompactAfter = 1000;

    private const string JournalName = "journal.jsonl";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly string _directory;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, CommandJob> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (StreamWriter Output, StreamWriter Error)> _open = new(StringComparer.Ordinal);
    private int _lines;

    /// <summary>Reads the journal in this directory, creating it if there is none.</summary>
    /// <param name="directory">Usually <c>&lt;State&gt;/jobs</c>.</param>
    /// <param name="time">The clock, for when an interrupted job is taken to have ended.</param>
    public JobJournal(string directory, TimeProvider time)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        ArgumentNullException.ThrowIfNull(time);

        _directory = directory;
        _time = time;

        Directory.CreateDirectory(directory);

        Replay();
        Compact();
    }

    /// <summary>The directory it writes to.</summary>
    public string DirectoryPath => _directory;

    /// <summary>Every job read back, newest first, for the list to start from.</summary>
    public IReadOnlyList<CommandJob> Replayed { get; private set; } = [];

    /// <summary>Writes down that a job has started, and opens its output files.</summary>
    internal void Started(CommandJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        lock (_gate)
        {
            _known[job.Id] = job;
            _open[job.Id] = (Writer(job.Id, ".out"), Writer(job.Id, ".err"));
            Append(Start(job));
        }
    }

    /// <summary>Appends a line a job said, already checked for secrets.</summary>
    internal void Wrote(CommandJob job, string line, bool error)
    {
        lock (_gate)
        {
            if (_open.TryGetValue(job.Id, out var files))
            {
                (error ? files.Error : files.Output).Write(line + "\n");
            }
        }
    }

    /// <summary>Writes down how a job ended, and closes its output files.</summary>
    internal void Ended(CommandJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        lock (_gate)
        {
            Close(job.Id);
            Append(End(job));

            if (_lines > CompactAfter)
            {
                Compacting();
            }
        }
    }

    /// <summary>Forgets a job, deleting its output.</summary>
    internal void Forget(string id)
    {
        lock (_gate)
        {
            if (_known.TryGetValue(id, out var job) && job.State == "running")
            {
                return;
            }

            _known.Remove(id);
            Delete(id);
        }
    }

    /// <summary>What a job that has ended said, read from its files.</summary>
    internal (string Output, string Error) Read(string id)
    {
        lock (_gate)
        {
            return (ReadFile(id, ".out"), ReadFile(id, ".err"));
        }
    }

    /// <summary>Closes whatever output files are still open.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var id in _open.Keys.ToList())
            {
                Close(id);
            }
        }
    }

    private void Replay()
    {
        var path = System.IO.Path.Combine(_directory, JournalName);

        if (!File.Exists(path))
        {
            return;
        }

        var lines = File.ReadAllLines(path, Encoding.UTF8);

        foreach (var text in lines)
        {
            if (Parsed(text) is not { Id: { Length: > 0 } id } entry)
            {
                continue;
            }

            if (entry.Event == "start" && entry.StartedAt is { } startedAt)
            {
                _known[id] = new CommandJob(
                    id, entry.Kind ?? "command", entry.Path ?? string.Empty, entry.Words ?? [], entry.Origin, startedAt)
                {
                    Journal = this,
                    OnDisk = true,
                };
            }
            else if (entry.Event == "end" && _known.TryGetValue(id, out var job))
            {
                job.State = entry.State ?? "failed";
                job.ExitCode = entry.ExitCode;
                job.EndedAt = entry.EndedAt;
                job.Truncated = entry.Truncated ?? false;
                job.RunId = entry.RunId;
            }
        }

        _lines = lines.Length;

        // Started and never ended: the daemon stopped under it. Written down,
        // so the next reading says the same.
        foreach (var job in _known.Values.Where(job => job.State == "running"))
        {
            job.State = "interrupted";
            job.EndedAt = _time.GetUtcNow();
            Append(End(job));
        }
    }

    private static Entry? Parsed(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Entry>(text, Json);
        }
        catch (JsonException)
        {
            // A line half written when the process died.
            return null;
        }
    }

    /// <summary>Rewrites the journal from the newest finished jobs and every running one.</summary>
    internal void Compact()
    {
        lock (_gate)
        {
            Compacting();
        }
    }

    private void Compacting()
    {
        var finished = _known.Values
            .Where(job => job.State != "running")
            .OrderByDescending(job => job.StartedAt)
            .ThenByDescending(job => job.Id, StringComparer.Ordinal)
            .ToList();

        foreach (var dropped in finished.Skip(CommandJobs.Kept))
        {
            _known.Remove(dropped.Id);
            Delete(dropped.Id);
        }

        var kept = _known.Values.OrderBy(job => job.StartedAt).ThenBy(job => job.Id, StringComparer.Ordinal).ToList();
        var lines = new List<string>();

        foreach (var job in kept)
        {
            lines.Add(Start(job));

            if (job.State != "running")
            {
                lines.Add(End(job));
            }
        }

        var path = System.IO.Path.Combine(_directory, JournalName);
        var temporary = path + ".tmp";

        File.WriteAllText(temporary, lines.Count == 0 ? string.Empty : string.Join('\n', lines) + "\n", new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);

        _lines = lines.Count;
        Replayed = [.. _known.Values.OrderByDescending(job => job.StartedAt).ThenByDescending(job => job.Id, StringComparer.Ordinal)];
    }

    private void Append(string line)
    {
        File.AppendAllText(System.IO.Path.Combine(_directory, JournalName), line + "\n", new UTF8Encoding(false));
        _lines++;
    }

    private StreamWriter Writer(string id, string extension) =>
        new(new FileStream(System.IO.Path.Combine(_directory, id + extension), FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false))
        {
            AutoFlush = true,
        };

    private void Close(string id)
    {
        if (_open.Remove(id, out var files))
        {
            files.Output.Dispose();
            files.Error.Dispose();
        }
    }

    private void Delete(string id)
    {
        Close(id);

        foreach (var extension in new[] { ".out", ".err" })
        {
            var file = System.IO.Path.Combine(_directory, id + extension);

            try
            {
                File.Delete(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Tried again at the next compaction, which no longer knows it: a
                // stray file costs disk, never a wrong answer.
            }
        }
    }

    private string ReadFile(string id, string extension)
    {
        var file = System.IO.Path.Combine(_directory, id + extension);

        if (!File.Exists(file))
        {
            return string.Empty;
        }

        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        return reader.ReadToEnd();
    }

    private static string Start(CommandJob job) => JsonSerializer.Serialize(
        new Entry("start", job.Id, job.Kind, job.Path, [.. job.Words], job.Origin, job.StartedAt, null, null, null, null, null),
        Json);

    private static string End(CommandJob job) => JsonSerializer.Serialize(
        new Entry("end", job.Id, null, null, null, null, null, job.State, job.ExitCode, job.EndedAt, job.Truncated, job.RunId),
        Json);

    private sealed record Entry(
        string Event,
        string Id,
        string? Kind,
        string? Path,
        List<string>? Words,
        string? Origin,
        DateTimeOffset? StartedAt,
        string? State,
        int? ExitCode,
        DateTimeOffset? EndedAt,
        bool? Truncated,
        string? RunId);
}
