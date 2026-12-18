namespace Loadout.Core.Teams;

/// <summary>Whether anything is still driving a run.</summary>
public abstract record Liveness
{
    private Liveness()
    {
    }

    /// <summary>The run wrote its finish.</summary>
    public sealed record Finished : Liveness;

    /// <summary>Something is driving it, or it is too soon to say otherwise.</summary>
    public sealed record Live : Liveness;

    /// <summary>
    /// A process still holds the run, and the run has written nothing for a
    /// long while.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Driven, so never closable and never read as not responding: something
    /// still has it, and ending a run under a live process is the one mistake
    /// to avoid. But a working node writes to the journal every few seconds,
    /// so an hour of nothing usually means a node has hung - on a build with
    /// no quiet limit, or with the team's limit turned off - and nothing will
    /// ever end it. What this is for is naming the process to end.
    /// </para>
    /// <para>
    /// Everything that does not know this case reads it as live, which is the
    /// safe way to be wrong.
    /// </para>
    /// </remarks>
    /// <param name="Quiet">How long since it last wrote anything.</param>
    /// <param name="Owner">The process holding it, where that was written down.</param>
    public sealed record Silent(TimeSpan Quiet, RunOwner? Owner) : Liveness;

    /// <summary>The run had an owner and that owner has gone.</summary>
    /// <param name="LastOwner">Who last drove it, where the record could be read.</param>
    public sealed record NotResponding(RunOwner? LastOwner) : Liveness;

    /// <summary>
    /// The run never recorded an owner and has written nothing for a long
    /// while. It may be a run from an older build that is still going.
    /// </summary>
    /// <param name="Quiet">How long since it last wrote anything.</param>
    public sealed record PossiblyNotResponding(TimeSpan Quiet) : Liveness;

    /// <summary>
    /// The run's owner file could not be read, so whether anything drives it
    /// cannot be told until whatever stops it being read is put right.
    /// </summary>
    /// <param name="Why">What opening the owner file said.</param>
    public sealed record Unreadable(string Why) : Liveness;
}

/// <summary>
/// Reads whether a run is still driven, from its journal and its owner's lock.
/// </summary>
/// <remarks>
/// <para>
/// Pure, and beside the journal's fold rather than in it: the fold
/// reads only what the run wrote, and liveness needs the lock and the clock,
/// which the caller reads and passes in.
/// </para>
/// <para>
/// A run with no owner record can only be judged by how quiet it has been,
/// and that is a guess, so it is never more than "possibly" and only after
/// <see cref="OldRunQuiet"/>. A lock that was taken and is free is not a
/// guess: the process that held it has ended.
/// </para>
/// </remarks>
public static class RunLiveness
{
    /// <summary>
    /// How long a run with no owner record must have been quiet before it is
    /// said to be possibly not responding.
    /// </summary>
    /// <remarks>
    /// Applies only to runs with no record. A lead's turn can run for many
    /// minutes without a word in the journal, so anything much shorter would
    /// flag runs that are working.
    /// </remarks>
    public static readonly TimeSpan OldRunQuiet = TimeSpan.FromHours(1);

    /// <summary>Whether the run is still driven.</summary>
    /// <param name="run">The run as its journal reads.</param>
    /// <param name="owner">What asking about its owner found.</param>
    /// <param name="journalWritten">When its journal file was last written, since <see cref="RunSummary.LastSeen"/> counts node events only.</param>
    /// <param name="now">The time to judge quiet against.</param>
    public static Liveness Of(RunSummary run, OwnerReading owner, DateTimeOffset journalWritten, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(owner);

        if (!run.Running)
        {
            return new Liveness.Finished();
        }

        switch (owner)
        {
            case OwnerReading.Held held:
                return Quiet(run, journalWritten, now) is var silence && silence >= OldRunQuiet
                    ? new Liveness.Silent(silence, held.Owner)
                    : new Liveness.Live();

            case OwnerReading.Free free:
                return new Liveness.NotResponding(free.LastOwner);

            case OwnerReading.Unknown unknown:
                return new Liveness.Unreadable(unknown.Why);
        }

        var quiet = Quiet(run, journalWritten, now);

        return quiet >= OldRunQuiet
            ? new Liveness.PossiblyNotResponding(quiet)
            : new Liveness.Live();
    }

    /// <summary>
    /// Whether the run is still driven, asking its owner and reading its
    /// journal's write time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The one place every surface asks, so the command line, the terminal
    /// window, the daemon and the dashboard cannot come to different answers
    /// about the same run.
    /// </para>
    /// <para>
    /// A finished run is finished whatever its lock says, and is never asked
    /// about, so listing a hundred old runs takes no locks. Where asking throws
    /// an IO error the run reads as live: saying a run has stopped is the claim
    /// that needs evidence, and an error is none.
    /// </para>
    /// </remarks>
    public static Liveness Read(RunSummary run, IRunOwnership ownership, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(ownership);

        if (!run.Running)
        {
            return new Liveness.Finished();
        }

        try
        {
            return Of(run, ownership.Read(run.Directory), RunCloser.Written(run.Directory), now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Liveness.Live();
        }
    }

    private static TimeSpan Quiet(RunSummary run, DateTimeOffset journalWritten, DateTimeOffset now) =>
        now - (run.LastSeen > journalWritten ? run.LastSeen : journalWritten);
}
