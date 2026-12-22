using System.ComponentModel;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Teams;
using Loadout.Models;
using Loadout.Tui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Loadout.Cli.Commands;

/// <summary>Changes how a running team behaves: manual, supervised or autonomous.</summary>
/// <remarks>
/// <para>
/// Written to the run's directory, as a budget change is, because a run is a
/// process nothing can reach into. It lands in two places at two speeds. Its
/// nodes' permission questions follow at once, because whatever answers them
/// reads the file on every question: made supervised, a node's next call no
/// rule covers is put to you; made autonomous, it is refused rather than
/// asked. The run's own checkpoints - briefing, merging, pushing - follow from
/// its next round.
/// </para>
/// <para>
/// What a node may run without asking does not move. That is its role's and
/// its grants', and <c>team grants allow</c> is how to widen it.
/// </para>
/// </remarks>
[Description("Change how a running team behaves - manual, supervised or autonomous. Its nodes' questions follow at once, its own checkpoints from its next round.")]
[CommandMeta(CommandCategory.Start, Intent = "team autonomy posture supervised autonomous manual change running run mode", Mutates = true)]
public sealed class TeamAutonomyCommand : AsyncCommand<TeamAutonomyCommand.Settings>
{
    private readonly IRunJournal _journal;
    private readonly IAnsiConsole _console;

    public TeamAutonomyCommand(IRunJournal journal, IAnsiConsole console)
    {
        _journal = journal;
        _console = console;
    }

    public sealed class Settings : RunSettings
    {
        [CommandOption("--to <AUTONOMY>")]
        [Description("manual, supervised or autonomous.")]
        public string? To { get; init; }
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        if (RunControl.AutonomyOf(settings.To) is not { } autonomy)
        {
            return output.Fail(
                $"Say how it should behave with --to: {string.Join(", ", RunControl.Autonomies)}.",
                ExitCode.InvalidArguments);
        }

        var (run, error) = RunControlling.Resolve(_journal, settings.Run?.Trim());

        if (run is null)
        {
            return output.Fail(error!, ExitCode.ProjectNotFound);
        }

        var directory = _journal.DirectoryOf(run);

        if (!Directory.Exists(directory))
        {
            return output.Fail($"There is no run {run} on this machine.", ExitCode.ProjectNotFound);
        }

        var summary = _journal.Summarise(run).Value;

        if (summary is { Finished: { } finished })
        {
            return output.Fail(
                $"Run {run} finished at {finished.ToLocalTime():HH:mm}"
                + (summary.Ended is { Length: > 0 } how ? $" - {how}" : string.Empty)
                + ". To carry it on as another, pick it up with 'loadout team resume "
                + $"{run} --autonomy {autonomy}'.",
                ExitCode.InvalidArguments);
        }

        // What it is now: the last one somebody set, or what it was started as.
        var was = RunControl.Autonomy(directory) ?? summary?.Autonomy;

        if (string.Equals(was, autonomy, StringComparison.Ordinal))
        {
            if (output.IsJson)
            {
                output.WriteJson(new { run, autonomy, was, applied = false });

                return CommandOutput.Success();
            }

            output.WriteLine($"Run {Markup.Escape(run)} is already {autonomy}. Nothing was changed.");

            return CommandOutput.Success();
        }

        if (settings.DryRun)
        {
            if (output.IsJson)
            {
                output.WriteJson(new { run, autonomy, was, applied = false });

                return CommandOutput.Success();
            }

            output.WriteLine(
                $"Would make run {Markup.Escape(run)} {autonomy}"
                + (was is { Length: > 0 } now ? $" (it is {now})" : string.Empty)
                + ". Nothing was written.");

            return CommandOutput.Success();
        }

        try
        {
            await RunControl.SetAutonomyAsync(directory, autonomy, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return output.Fail($"The run's directory could not be written: {ex.Message}", ExitCode.GeneralFailure);
        }

        if (output.IsJson)
        {
            output.WriteJson(new { run, autonomy, was, applied = true });

            return CommandOutput.Success();
        }

        output.WriteLine(
            $"[green]+[/] {Markup.Escape(run)} is now {autonomy}"
            + (was is { Length: > 0 } before ? $" (was {before})" : string.Empty)
            + ". " + Effect(autonomy));

        return CommandOutput.Success();
    }

    /// <summary>What the change does, in the order it lands.</summary>
    internal static string Effect(string autonomy) => autonomy switch
    {
        "autonomous" =>
            "Its nodes stop asking you at their next call: what no rule covers is refused. "
            + "From its next round it briefs, merges and pushes as its rules allow without asking. "
            + "A question already waiting is still yours to answer.",
        "supervised" =>
            "Its nodes put to you what no rule covers, from their next call, where somebody can be asked. "
            + "From its next round it asks before merging or pushing. "
            + "A node already working keeps what its brief allowed it.",
        _ =>
            "Its nodes put to you what no rule covers, from their next call. "
            + "From its next round it asks you before every step, where somebody can be asked; "
            + "a run nobody can answer stays as it was and says so.",
    };
}
