using System.ComponentModel;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Teams;
using Loadout.Models;
using Loadout.Tui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Loadout.Cli.Commands;

/// <summary>What the grant commands share: reading them and writing them out.</summary>
internal static class GrantReading
{
    internal static object Json(string run, IReadOnlyList<RunGrant> grants) => new
    {
        run,
        grants = grants.Select(one => new
        {
            role = one.Role,
            rule = one.Rule,
            said = one.Said,
            at = one.At,
        }),
    };

    internal static void Write(CommandOutput output, string run, IReadOnlyList<RunGrant> grants)
    {
        if (grants.Count == 0)
        {
            output.WriteLine(
                $"Nothing in run {Markup.Escape(run)} is allowed without asking: "
                + "nobody has answered \"yes, and don't ask again\" or allowed anything with 'team grants allow'.");

            return;
        }

        output.WriteLine($"What run {Markup.Escape(run)} may do without asking you again:");

        foreach (var role in grants.GroupBy(one => one.Role, StringComparer.Ordinal))
        {
            output.WriteLine(string.Empty);
            output.WriteLine($"  [bold]{Markup.Escape(RunGrants.Named(role.Key))}[/]");

            foreach (var grant in role)
            {
                var when = grant.At is { } at ? $" [dim]since {at.ToLocalTime():HH:mm}[/]" : string.Empty;
                // The rule beside its words only where they differ: "Edit" in
                // words is "Edit".
                var rule = string.Equals(grant.Said, grant.Rule, StringComparison.Ordinal)
                    ? string.Empty
                    : $"  [dim]{Markup.Escape(grant.Rule)}[/]";
                output.WriteLine($"    {Markup.Escape(grant.Said)}{rule}{when}");
            }
        }

        var first = grants[0];
        output.WriteLine(string.Empty);
        output.WriteLine(
            "[dim]To be asked again: loadout team grants revoke "
            + $"{Markup.Escape(run)} --role \"{Markup.Escape(first.Role)}\" --rule \"{Markup.Escape(first.Rule)}\"[/]");
    }
}

/// <summary>What a run's nodes may do because somebody said "don't ask again".</summary>
[Description("List what a team run may do without asking you again: each \"yes, and don't ask again\" answered during the run and each command allowed, by role.")]
[CommandMeta(CommandCategory.Start, Intent = "team grants permissions allowed don't ask again always allow run role rules")]
public sealed class TeamGrantsCommand : Command<RunSettings>
{
    private readonly IRunJournal _journal;
    private readonly IAnsiConsole _console;

    public TeamGrantsCommand(IRunJournal journal, IAnsiConsole console)
    {
        _journal = journal;
        _console = console;
    }

    /// <inheritdoc />
    public override int Execute(CommandContext context, RunSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);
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

        var grants = RunGrants.In(directory);

        if (output.IsJson)
        {
            output.WriteJson(GrantReading.Json(run, grants));

            return CommandOutput.Success();
        }

        GrantReading.Write(output, run, grants);

        return CommandOutput.Success();
    }
}

/// <summary>Takes back a "don't ask again", so the run asks about calls like it again.</summary>
/// <remarks>
/// It reaches nodes still running: the permission server reads a run's grants
/// on every question, so the next call the rule covered is put to a person
/// again. A call already allowed is not undone.
/// </remarks>
[Description("Take back a \"don't ask again\" given during a team run, so its nodes ask you about calls like it again. Reaches nodes still running at their next call.")]
[CommandMeta(CommandCategory.Start, Intent = "team grants revoke take back permission allowed don't ask again")]
public sealed class TeamGrantsRevokeCommand : Command<TeamGrantsRevokeCommand.Settings>
{
    private readonly IRunJournal _journal;
    private readonly IAnsiConsole _console;
    private readonly TimeProvider _time;

    public TeamGrantsRevokeCommand(IRunJournal journal, IAnsiConsole console, TimeProvider time)
    {
        _journal = journal;
        _console = console;
        _time = time;
    }

    public sealed class Settings : RunSettings
    {
        [CommandOption("--role <ROLE>")]
        [Description("The role it was given to, as 'team grants' lists it, or \"*\" for one given to every role.")]
        public string? Role { get; init; }

        [CommandOption("--rule <RULE>")]
        [Description("The rule to take back, as 'team grants' lists it, such as \"Bash(git status:*)\".")]
        public string? Rule { get; init; }

        [CommandOption("--all")]
        [Description("Take back every grant in the run, or every one for --role when it is given.")]
        public bool All { get; init; }
    }

    /// <inheritdoc />
    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);
        var role = settings.Role?.Trim() is { Length: > 0 } named ? named : null;
        var rule = settings.Rule?.Trim() is { Length: > 0 } given ? given : null;

        if (settings.All == (rule is not null))
        {
            return output.Fail(
                "Name one rule with --role and --rule, or take back several with --all.",
                ExitCode.InvalidArguments);
        }

        if (rule is not null && role is null)
        {
            return output.Fail("Say which role it was given to, with --role.", ExitCode.InvalidArguments);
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

        var standing = RunGrants.In(directory);
        var chosen = standing
            .Where(one => role is null || string.Equals(one.Role, role, StringComparison.Ordinal))
            .Where(one => rule is null || string.Equals(one.Rule, rule, StringComparison.Ordinal))
            .ToList();

        if (chosen.Count == 0)
        {
            var what = rule is not null
                ? $"'{rule}' is not allowed without asking for {role} in run {run}"
                : $"Nothing in run {run} is allowed without asking{(role is null ? string.Empty : $" for {role}")}";

            return output.Fail($"{what}, so there is nothing to take back. 'loadout team grants {run}' lists what is.", ExitCode.InvalidArguments);
        }

        if (settings.DryRun)
        {
            if (output.IsJson)
            {
                output.WriteJson(new { run, applied = false, revoked = chosen.Select(one => new { role = one.Role, rule = one.Rule }) });

                return CommandOutput.Success();
            }

            foreach (var one in chosen)
            {
                output.WriteLine($"Would take back {Markup.Escape(one.Said)} for {Markup.Escape(one.Role)}.");
            }

            output.WriteLine("Nothing was written.");

            return CommandOutput.Success();
        }

        var now = _time.GetUtcNow();

        try
        {
            foreach (var one in chosen)
            {
                RunGrants.Revoke(directory, one.Role, one.Rule, now);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return output.Fail($"The run's grants could not be written: {ex.Message}", ExitCode.GeneralFailure);
        }

        if (output.IsJson)
        {
            output.WriteJson(new { run, applied = true, revoked = chosen.Select(one => new { role = one.Role, rule = one.Rule }) });

            return CommandOutput.Success();
        }

        foreach (var one in chosen)
        {
            output.WriteLine($"[green]+[/] {Markup.Escape(one.Role)} will ask you again about {Markup.Escape(one.Said)}.");
        }

        return CommandOutput.Success();
    }
}

/// <summary>Allows a command or tool for a run that is going, without waiting to be asked.</summary>
/// <remarks>
/// <para>
/// The same grant "yes, and don't ask again" makes, given before a node asks
/// rather than after. It reaches nodes still running at their next call,
/// because whatever answers their questions reads a run's grants on every
/// one. It is also the only way to widen an autonomous run while it goes,
/// since an autonomous run asks nobody.
/// </para>
/// <para>
/// Held to the same limits as <c>team run --allow</c>: nothing that chains
/// commands, allows every command, pushes or starts agents, and no MCP tool.
/// A grant is still held to the role's deny list and to where its nodes may
/// write.
/// </para>
/// </remarks>
[Description("Allow a command or tool for a team run that is going, so its nodes stop being refused or asking about it. Reaches nodes still running at their next call.")]
[CommandMeta(CommandCategory.Start, Intent = "team grants allow permission command tool always running run every role widen", Mutates = true)]
public sealed class TeamGrantsAllowCommand : Command<TeamGrantsAllowCommand.Settings>
{
    private readonly IRunJournal _journal;
    private readonly IAnsiConsole _console;
    private readonly TimeProvider _time;

    public TeamGrantsAllowCommand(IRunJournal journal, IAnsiConsole console, TimeProvider time)
    {
        _journal = journal;
        _console = console;
        _time = time;
    }

    public sealed class Settings : RunSettings
    {
        [CommandOption("--allow <COMMAND>")]
        [Description("A command, such as \"git apply\", or a tool, such as WebFetch. Give it more than once for several.")]
        public string[] Allow { get; init; } = [];

        [CommandOption("--role <ROLE>")]
        [Description("Only this role, as 'team grants' lists roles. Every role in the run when omitted.")]
        public string? Role { get; init; }
    }

    /// <inheritdoc />
    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);
        var (rules, refused) = RunAllowances.Parse(settings.Allow);

        if (refused.Count > 0)
        {
            return output.Fail(RunAllowances.Explain(refused), ExitCode.InvalidArguments);
        }

        if (rules.Count == 0)
        {
            return output.Fail(
                "Say what to allow with --allow, such as --allow \"git apply\" or --allow WebFetch.",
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

        if (_journal.Summarise(run).Value is { Finished: { } finished })
        {
            return output.Fail(
                $"Run {run} finished at {finished.ToLocalTime():HH:mm}, so there is nothing to allow it. "
                + $"To carry it on with more allowed, pick it up with 'loadout team resume {run}' "
                + "and allow it then, or give the team 'allow:' in its rules.",
                ExitCode.InvalidArguments);
        }

        var role = settings.Role?.Trim() is { Length: > 0 } named ? named : RunGrants.EveryRole;
        var standing = RunGrants.For(directory, role);
        var adding = rules.Where(rule => !standing.Contains(rule, StringComparer.Ordinal)).ToList();
        var who = RunGrants.Named(role);

        if (output.IsJson && (settings.DryRun || adding.Count == 0))
        {
            output.WriteJson(new { run, role, applied = false, allowed = adding, already = rules.Except(adding) });

            return CommandOutput.Success();
        }

        if (adding.Count == 0)
        {
            output.WriteLine($"{Markup.Escape(who)} may already do all of that in run {Markup.Escape(run)}. Nothing was changed.");

            return CommandOutput.Success();
        }

        if (settings.DryRun)
        {
            foreach (var rule in adding)
            {
                output.WriteLine($"Would let {Markup.Escape(who)} use {Markup.Escape(AskWording.Rule(rule))} without asking.");
            }

            output.WriteLine("Nothing was written.");

            return CommandOutput.Success();
        }

        var now = _time.GetUtcNow();

        try
        {
            foreach (var rule in adding)
            {
                RunGrants.Agree(directory, role, rule, now);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return output.Fail($"The run's grants could not be written: {ex.Message}", ExitCode.GeneralFailure);
        }

        if (output.IsJson)
        {
            output.WriteJson(new { run, role, applied = true, allowed = adding, already = rules.Except(adding) });

            return CommandOutput.Success();
        }

        foreach (var rule in adding)
        {
            output.WriteLine($"[green]+[/] {Markup.Escape(who)} may use {Markup.Escape(AskWording.Rule(rule))} without asking, from its next call.");
        }

        output.WriteLine(
            $"[dim]To take one back: loadout team grants revoke {Markup.Escape(run)} --role \"{Markup.Escape(role)}\" "
            + $"--rule \"{Markup.Escape(adding[0])}\"[/]");

        return CommandOutput.Success();
    }
}
