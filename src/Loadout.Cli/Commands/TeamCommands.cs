using System.ComponentModel;
using System.Globalization;
using Loadout.Agents.Teams;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Git;
using Loadout.Core.Instructions;
using Loadout.Core.Projects;
using Loadout.Core.Teams;
using Loadout.Core.Workspace;
using Loadout.Models;
using Loadout.Models.Instructions;
using Loadout.Models.Teams;
using Loadout.Platform.Abstractions;
using Loadout.Platform.Common;
using Loadout.Tui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Loadout.Cli.Commands;

/// <summary>Shared settings for the team commands.</summary>
public class TeamSettings : GlobalSettings
{
    [CommandOption("--project <SLUG>")]
    [Description("Project the team works on. Defaults to the repository you are in.")]
    public string? Project { get; init; }
}

/// <summary>What the team commands share: loading the catalogue for a project, or for none.</summary>
internal static class TeamLoading
{
    /// <summary>
    /// Where a team came from, for the end of a line, and nothing at all for
    /// the ones that ship.
    /// </summary>
    /// <remarks>
    /// The one worth saying is the pack: it is somebody else's repository, read
    /// once and pinned at a commit, and a team file says which roles run with
    /// which permissions. The built-ins are the default, and a row that says so
    /// on every line teaches people to skim the lines that differ.
    /// </remarks>
    internal static string Whose(SpecialistOrigin origin) => origin switch
    {
        SpecialistOrigin.Pack => ", from a pack",
        SpecialistOrigin.Workspace => ", from your workspace",
        SpecialistOrigin.Project => ", from this project",
        _ => string.Empty,
    };

    /// <summary>
    /// The teams and the library they draw on, for the project named or the
    /// one this directory is in. When neither resolves, the built-ins and the
    /// workspace's own still load, so a listing works from anywhere; a run
    /// needs a project and says so itself.
    /// </summary>
    public static async Task<(TeamCatalogueResult Teams, SpecialistCatalogue Specialists, string? Slug)> LoadAsync(
        ITeamCatalogue teams,
        ISpecialistLibrary library,
        IWorkspaceManager workspace,
        IProjectService projects,
        TeamSettings settings,
        CancellationToken ct)
    {
        var root = workspace.IsAvailable() ? workspace.LocalPath : null;

        var resolution = await ProjectHandle.ResolveAsync(projects, settings.Project, settings.Repo, ct)
            .ConfigureAwait(false);

        var slug = resolution.Succeeded ? resolution.Value!.Entry.Slug : null;

        var specialists = await library.LoadAsync(root, slug, ct).ConfigureAwait(false);
        var catalogue = await teams.LoadAsync(root, slug, specialists, ct).ConfigureAwait(false);

        return (catalogue, specialists, slug);
    }
}

/// <summary>The teams that can be run, from the launcher, the workspace and the project.</summary>
[Description("List the teams that can be run here, and what is wrong with any of them.")]
[CommandMeta(CommandCategory.Start,
    Intent = "teams agents orchestration swarm crew multi-agent list catalogue")]
public sealed class TeamListCommand : AsyncCommand<TeamSettings>
{
    private readonly ITeamCatalogue _teams;
    private readonly ISpecialistLibrary _library;
    private readonly IWorkspaceManager _workspace;
    private readonly IProjectService _projects;
    private readonly IAnsiConsole _console;

    public TeamListCommand(
        ITeamCatalogue teams,
        ISpecialistLibrary library,
        IWorkspaceManager workspace,
        IProjectService projects,
        IAnsiConsole console)
    {
        _teams = teams;
        _library = library;
        _workspace = workspace;
        _projects = projects;
        _console = console;
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        TeamSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        var (catalogue, _, slug) = await TeamLoading
            .LoadAsync(_teams, _library, _workspace, _projects, settings, cancellationToken)
            .ConfigureAwait(false);

        var teams = catalogue.Teams.Values.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                project = slug,
                teams = teams.Select(t => new
                {
                    t.Name,
                    t.Description,
                    t.Template,
                    t.Lead,
                    nodes = t.Nodes.Count,
                    autonomy = t.Rules.Autonomy,
                    origin = catalogue.Origin(t.Name).ToString().ToLowerInvariant(),
                }),
                findings = catalogue.Findings.Select(f => new { team = f.Rule, f.Kind, f.Detail }),
            });

            return CommandOutput.Success();
        }

        foreach (var team in teams)
        {
            output.WriteLine(
                $"[bold]{Markup.Escape(team.Name)}[/]"
                + (team.Template ? "  [dim]template[/]" : string.Empty)
                + $"  [dim]{team.Nodes.Count} node(s), {Markup.Escape(team.Rules.Autonomy)}"
                + $"{TeamLoading.Whose(catalogue.Origin(team.Name))}[/]");
            output.WriteLine($"  {Markup.Escape(team.Description)}");
        }

        if (catalogue.Findings.Count > 0)
        {
            output.WriteBlankLine();
            output.WriteLine("[bold]What would stop a run[/]");

            foreach (var finding in catalogue.Findings)
            {
                output.WriteLine($"  [yellow]{Markup.Escape(finding.Rule ?? "?")}[/] {Markup.Escape(finding.Detail)}");
            }
        }

        output.WriteBlankLine();
        output.WriteLine("[dim]Run one with:[/] loadout team run <team> \"<goal>\"");

        return CommandOutput.Success();
    }
}

/// <summary>One team in full: its nodes, its rules, and whether it could run.</summary>
[Description("Show a team: its nodes, their roles, and the rules a run follows.")]
[CommandMeta(CommandCategory.Start, Intent = "team show nodes roles wiring rules budget")]
public sealed class TeamShowCommand : AsyncCommand<TeamShowCommand.Settings>
{
    private readonly ITeamCatalogue _teams;
    private readonly ISpecialistLibrary _library;
    private readonly IWorkspaceManager _workspace;
    private readonly IProjectService _projects;
    private readonly IAnsiConsole _console;

    private readonly Loadout.Core.Configuration.IConfigurationService _configuration;

    public TeamShowCommand(
        ITeamCatalogue teams,
        ISpecialistLibrary library,
        IWorkspaceManager workspace,
        IProjectService projects,
        Loadout.Core.Configuration.IConfigurationService configuration,
        IAnsiConsole console)
    {
        _configuration = configuration;
        _teams = teams;
        _library = library;
        _workspace = workspace;
        _projects = projects;
        _console = console;
    }

    public sealed class Settings : TeamSettings
    {
        [CommandArgument(0, "<TEAM>")]
        [Description("The team's name, as 'team list' shows it.")]
        public string Team { get; init; } = string.Empty;
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        var (catalogue, specialists, _) = await TeamLoading
            .LoadAsync(_teams, _library, _workspace, _projects, settings, cancellationToken)
            .ConfigureAwait(false);

        var team = catalogue.Find(settings.Team);

        if (team is null)
        {
            return output.Fail(
                $"No team named '{settings.Team}'. See what there is with: loadout team list",
                ExitCode.ProjectNotFound);
        }

        var problems = catalogue.Findings.Where(f => string.Equals(f.Rule, team.Name, StringComparison.OrdinalIgnoreCase)).ToList();

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                team.Name,
                team.Description,
                team.Goal,
                team.Declarations,
                team.Capabilities,
                team.Template,
                team.Lead,

                // Where it came from, and why it cannot be changed from here
                // where it cannot, so a page need not work either out.
                origin = catalogue.Origin(team.Name).ToString().ToLowerInvariant(),
                fixedBecause = TeamFiles.Whyever(team.Name, catalogue.Origin(team.Name), catalogue.Source(team.Name)),
                nodes = team.Nodes.Select(n => new
                {
                    name = n.Key,
                    n.Value.Role,
                    mode = specialists.Find(n.Value.Role)?.Role?.Mode,
                    deliverable = specialists.Find(n.Value.Role)?.Role?.Deliverable,
                    agent = n.Value.Agent.Length > 0 ? n.Value.Agent : null,
                    model = n.Value.Model.Length > 0 ? n.Value.Model : null,
                    n.Value.Delegates,
                    n.Value.Worktree,
                    n.Value.Parallel,
                    n.Value.Parameters,

                    // What a node in this role may do before anybody allows it
                    // more, which until now only the source said.
                    allowed = specialists.Find(n.Value.Role)?.Role is { } may
                        ? Loadout.Agents.Teams.TeamRunner.AllowedFor(n.Value.Role, may) : [],
                    denied = specialists.Find(n.Value.Role)?.Role?.DeniedTools ?? [],
                }),
                rules = new
                {
                    team.Rules.Autonomy,
                    budget = new { team.Rules.Budget.Usd, team.Rules.Budget.Uncapped, team.Rules.Budget.TurnsPerNode, team.Rules.Budget.WallClock },
                    gates = new { team.Rules.Gates.Outward, team.Rules.Gates.Merge, team.Rules.Gates.OutwardAllowedWhenAutonomous, team.Rules.Gates.Deliver },
                    team.Rules.Allow,
                    team.Rules.AllowOnRequest,
                    team.Rules.StopWhen,
                    team.Rules.TakeRecommendationAfter,
                    team.Rules.OnTimeout,
                    team.Rules.QuietLimit,
                },
                doneWhen = team.DoneWhen,
                findings = problems.Select(f => new { f.Kind, f.Detail }),
            });

            return CommandOutput.Success();
        }

        output.WriteLine($"[bold]{Markup.Escape(team.Name)}[/]" + (team.Template ? "  [dim]template: copy it, do not run it[/]" : string.Empty));
        output.WriteLine($"  {Markup.Escape(team.Description)}");

        // What it is for, then how it always works, before the nodes. A
        // standing goal frames every node under it, and reading the nodes
        // first is reading them without it.
        if (team.Goal is { Length: > 0 } purpose)
        {
            output.WriteBlankLine();
            output.WriteLine("  [bold]what it is for[/]");
            output.WriteLine($"  {Markup.Escape(purpose)}");
        }

        if (team.Declarations.Count > 0)
        {
            output.WriteBlankLine();
            output.WriteLine("  [bold]how it works, every run[/]");

            foreach (var rule in team.Declarations)
            {
                output.WriteLine($"  - {Markup.Escape(rule)}");
            }
        }

        // What a run is judged on when nobody says, before the nodes for the
        // same reason as the goal: it is what the nodes are working towards.
        if (team.DoneWhen.Count > 0)
        {
            output.WriteBlankLine();
            output.WriteLine("  [bold]done when, unless the run says otherwise[/]");

            foreach (var criterion in team.DoneWhen)
            {
                output.WriteLine($"  - {Markup.Escape(criterion)}");
            }
        }

        output.WriteBlankLine();

        foreach (var (name, node) in team.Nodes)
        {
            var role = specialists.Find(node.Role);
            var mark = name == team.Lead ? "lead" : string.Empty;

            output.WriteLine(
                $"  {Markup.Escape(name),-20} {Markup.Escape(node.Role),-24} "
                + $"[dim]{Markup.Escape(role?.Role?.Mode ?? "?"),-12} {Markup.Escape(role?.Role?.Deliverable ?? "?"),-9}[/]"
                + (node.Parallel > 1 ? $" x{node.Parallel}" : string.Empty)
                + (node.Worktree ? " worktree" : string.Empty)
                + (node.Model is { Length: > 0 } model ? $" [dim]{Markup.Escape(model)}[/]" : string.Empty)
                + (mark.Length > 0 ? $" [bold]{mark}[/]" : string.Empty));

            if (node.Delegates.Count > 0)
            {
                output.WriteLine($"  {string.Empty,-20} [dim]may request: {Markup.Escape(string.Join(", ", node.Delegates))}[/]");
            }
        }

        output.WriteBlankLine();
        output.WriteLine($"  autonomy   {Markup.Escape(team.Rules.Autonomy)}");
        output.WriteLine(
            // "No cap" only where the file says so. A team that says nothing
            // cannot run without a budget given or a round limit, and showing
            // it as uncapped told the opposite.
            $"  budget     {(team.Rules.Budget.Usd is { } usd ? $"${usd:0.##}" : team.Rules.Budget.Uncapped ? "no cap" : "none set (give --usd or --rounds)")}, "
            + $"{(team.Rules.Budget.TurnsPerNode is { } turns ? $"{turns} turns per node" : "the agent's default turns")}"
            + (team.Rules.Budget.WallClock is { Length: > 0 } clock ? $", {Markup.Escape(clock)}" : string.Empty));
        output.WriteLine($"  merge      {(team.Rules.Gates.Merge.Count > 0 ? Markup.Escape(string.Join(" and ", team.Rules.Gates.Merge)) : "no merge gate")}");
        output.WriteLine($"  stops when {Markup.Escape(string.Join(", ", team.Rules.StopWhen))}");

        if (team.Rules.Allow.Count > 0)
        {
            output.WriteLine($"  may run    {Markup.Escape(string.Join(", ", team.Rules.Allow))}, every node, from the start");
        }

        if (team.Rules.AllowOnRequest.Count > 0)
        {
            output.WriteLine($"  on request {Markup.Escape(string.Join(", ", team.Rules.AllowOnRequest))}, once the lead asks for it");
        }

        if (TeamDuration.Parse(team.Rules.TakeRecommendationAfter) is { } after)
        {
            output.WriteLine(
                (TeamTimeout.Parse(team.Rules.OnTimeout) ?? TeamTimeout.ThinkAgainOnce) switch
                {
                    TeamTimeout.Recommend =>
                        $"  questions  the lead's recommendation is taken after {TeamDuration.Spell(after)} with no answer",
                    TeamTimeout.ThinkAgain =>
                        $"  questions  sent back to the lead after {TeamDuration.Spell(after)} with no answer, every time",
                    _ =>
                        $"  questions  sent back to the lead once after {TeamDuration.Spell(after)} with no answer, "
                        + "then its recommendation is taken",
                }
                + ", on a run answered from the dashboard");
        }

        if (team.Rules.Gates.OutwardAllowedWhenAutonomous.Count > 0)
        {
            output.WriteLine($"  outward, autonomous only: {Markup.Escape(string.Join("; ", team.Rules.Gates.OutwardAllowedWhenAutonomous))}");

            // What the team asks for, then what this machine says to it. A list
            // shown without the answer reads as a grant, which is the one thing
            // a team file can never be.
            var machine = await _configuration.LoadMachineAsync(cancellationToken).ConfigureAwait(false);

            var ceiling = TeamCeiling.Decide(
                team.Rules.Gates.OutwardAllowedWhenAutonomous,
                machine.Value?.Teams.OutwardAllowed);

            output.WriteLine(ceiling.IsShort
                ? $"  [yellow]this machine allows none of that[/]: {Markup.Escape(string.Join("; ", ceiling.Refused))}. "
                    + "An autonomous run is refused until 'loadout config set team-outward-allowed' agrees to it."
                : "  this machine allows all of it in an autonomous run");
        }

        foreach (var finding in problems)
        {
            output.WriteLine($"  [yellow]{Markup.Escape(finding.Detail)}[/]");
        }

        return CommandOutput.Success();
    }
}

/// <summary>What the runs on this machine did.</summary>
[Description("List the team runs on this machine, newest first.")]
[CommandMeta(CommandCategory.Start, Intent = "team runs history what did the team do")]
public sealed class TeamRunsCommand : AsyncCommand<TeamRunsCommand.Settings>
{
    private readonly IRunJournal _journal;
    private readonly IAnsiConsole _console;
    private readonly TimeProvider _time;
    private readonly Core.Configuration.IConfigurationService _configuration;
    private readonly IRunOwnership _ownership;

    public TeamRunsCommand(
        IRunJournal journal,
        IAnsiConsole console,
        TimeProvider time,
        Core.Configuration.IConfigurationService configuration,
        IRunOwnership ownership)
    {
        _journal = journal;
        _console = console;
        _time = time;
        _configuration = configuration;
        _ownership = ownership;
    }

    public sealed class Settings : GlobalSettings
    {
        [CommandOption("--filter <QUERY>")]
        [Description("Keep only what the query says, the query every list takes, such as \"state:waiting,running team:release-crew\". One starting with a minus goes as --filter=-state:ended.")]
        public string? Filter { get; init; }

        [CommandOption("--sort <FIELDS>")]
        [Description("Sort by these fields, commas between: id, team, project, state, goal, ended, started, cost, rounds. Reversed with a minus: --sort=-cost.")]
        public string? Sort { get; init; }

        [CommandOption("--limit <COUNT>")]
        [Description("How many of the newest runs to read, before any filter. Defaults to 20.")]
        public int Limit { get; init; } = 20;

        [CommandOption("--saved")]
        [Description("Use the query saved for this list in Studio. Without --json it is used anyway; --filter sets it aside.")]
        public bool Saved { get; init; }
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        if (settings.Limit < 1)
        {
            return output.Fail("--limit takes a number of runs, 1 or more.", ExitCode.InvalidArguments);
        }

        var listed = _journal.List(settings.Limit)
            .Select(_journal.Summarise)
            .Where(result => result.Succeeded)
            .Select(result => result.Value!)
            .ToList();

        var config = await _configuration.LoadConfigAsync(cancellationToken).ConfigureAwait(false);
        var (filter, fromSaved) = ListOptions.Filter(
            settings.Filter, Core.Lists.ListViews.Saved(config.Value?.Studio, "runs"), settings.Saved, output.IsJson);
        var queried = ListOptions.Apply(Core.Lists.RunFields.All, filter, settings.Sort, listed, _time.GetUtcNow());

        if (queried.Failed)
        {
            return output.Fail(queried);
        }

        var runs = queried.Value!;
        var now = _time.GetUtcNow();
        var liveness = runs.ToDictionary(run => run.RunId, run => TeamStyle.LivenessOf(run, _ownership, now));

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                runs = runs.Select(run => new
                {
                    run = run.RunId,
                    run.Team,
                    run.Project,
                    run.Autonomy,
                    run.Goal,
                    ended = run.Ended,
                    running = run.Running,
                    liveness = TeamStyle.LivenessWord(liveness[run.RunId]),
                    owner = TeamStyle.OwnerJson(liveness[run.RunId]),
                    cost = run.CostUsd,
                    run.Rounds,
                    nodes = run.Nodes.Count,
                    run.Merged,
                }),
                recorded = listed.Count,
                query = ListOptions.Shape(Core.Lists.RunFields.All, filter, settings.Sort),
            });

            return CommandOutput.Success();
        }

        // A list someone else's filter has narrowed says so, so it never
        // looks short for no reason.
        if (fromSaved)
        {
            output.WriteLine($"[dim]Filtered by the saved query {Markup.Escape(filter!)}. --filter sets it aside.[/]");
        }

        if (runs.Count == 0 && listed.Count > 0)
        {
            output.WriteLine("[dim]Nothing matches the filter.[/]");

            return CommandOutput.Success();
        }

        if (runs.Count == 0)
        {
            output.WriteLine("[dim]No team has run on this machine yet.[/]");
            output.WriteLine("[dim]Start one with:[/] loadout team run <team> \"<goal>\"");

            return CommandOutput.Success();
        }

        foreach (var run in runs)
        {
            // Ahead of "waiting for you": a run nothing drives will not read
            // an answer either, and ending it is what it needs.
            var unresponsive = TeamStyle.Unresponsive(liveness[run.RunId], run, now);

            output.WriteLine(
                $"{Markup.Escape(run.RunId),-22} {Markup.Escape(run.Team),-20} "
                + $"[dim]{Markup.Escape(run.Project ?? string.Empty),-16}[/] "
                + (unresponsive
                    ?? (run.WaitingForYou
                        ? "[yellow]waiting for you[/]"
                        : run.Running ? "[yellow]running[/]" : $"[dim]{Markup.Escape(run.Ended ?? "ended")}[/]"))
                + $"  [dim]${run.CostUsd:0.00}[/]");

            if (unresponsive is not null)
            {
                output.WriteLine($"  {TeamStyle.CloseHint(run.RunId, liveness[run.RunId])}");
            }

            if (run.Goal is { Length: > 0 })
            {
                output.WriteLine($"  [dim]{Markup.Escape(Shorten(run.Goal))}[/]");
            }
        }

        output.WriteBlankLine();

        // The brackets are doubled because Spectre reads a single pair as a
        // style, and "[<run>]" is not one: every listing with a run in it ended
        // by printing "Could not find color or style '<run>'" instead of the
        // line telling you what to type next.
        output.WriteLine("[dim]One in full with:[/] loadout team status [[<run>]]");
        output.WriteLine("[dim]Clear out the old ones with:[/] loadout team runs prune --keep 20");

        return CommandOutput.Success();
    }

    private static string Shorten(string text) => text.Length > 90 ? text[..90] + "…" : text;
}

/// <summary>Where one run got to.</summary>
[Description("Show one team run: what each node is doing now, where it got to, what it cost, and what it left behind.")]
[CommandMeta(CommandCategory.Start, Intent = "team status run progress nodes cost what is happening")]
public sealed class TeamStatusCommand : AsyncCommand<TeamStatusCommand.Settings>
{
    private readonly IRunJournal _journal;
    private readonly IAnsiConsole _console;
    private readonly TimeProvider _time;
    private readonly IGitManager _git;
    private readonly IRunOwnership _ownership;

    public TeamStatusCommand(IRunJournal journal, IAnsiConsole console, TimeProvider time, IGitManager git, IRunOwnership ownership)
    {
        _journal = journal;
        _console = console;
        _time = time;
        _git = git;
        _ownership = ownership;
    }

    public sealed class Settings : GlobalSettings
    {
        [CommandArgument(0, "[RUN]")]
        [Description("The run, as 'team runs' shows it. Left out, one line for each live run; with --json, the most recent run.")]
        public string? Run { get; init; }

        [CommandOption("--since <TIME>")]
        [Description("Tell the run's story from this time on: ISO 8601, or a local time such as 14:30. Needs a run.")]
        public string? Since { get; init; }
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        DateTimeOffset? since = null;

        if (settings.Since is { } written)
        {
            if (settings.Run is null)
            {
                return output.Fail(
                    "--since tells one run's story, so it needs a run: loadout team status <run> --since <time>",
                    ExitCode.InvalidArguments);
            }

            // ISO 8601 keeps its own offset; a time without one, such as
            // 14:30 or 2026-12-18T14:30, is the reader's own clock.
            if (!DateTimeOffset.TryParse(written, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
            {
                return output.Fail(
                    $"'{written}' is not a time. Give --since as ISO 8601, such as 2026-12-18T14:30:00Z, or a local time, such as 14:30.",
                    ExitCode.InvalidArguments);
            }

            since = parsed;
        }

        // Left out, the plain text is one line for each live run, so a glance
        // answers whether any of them needs you. --json keeps the most recent
        // run's full record, which callers already read.
        if (settings.Run is null && !output.IsJson)
        {
            return Live(output);
        }

        var runId = settings.Run ?? _journal.List(1).FirstOrDefault();

        if (runId is null)
        {
            return output.Fail(
                "No team has run on this machine yet. Start one with: loadout team run <team> \"<goal>\"",
                ExitCode.ProjectNotFound);
        }

        var read = _journal.Summarise(runId);

        if (read.Failed)
        {
            return output.Fail(read);
        }

        var run = read.Value!;
        var now = _time.GetUtcNow();
        var quiet = now - run.LastSeen;
        var liveness = TeamStyle.LivenessOf(run, _ownership, now);

        // What the run produced, which this command has always said it shows.
        // It is read from the reports the nodes already wrote and the journal
        // already has; nothing new is recorded to make this work.
        var events = _journal.Read(run.RunId);
        var behind = RunLeftBehind.In(run.Directory, events.Failed ? [] : events.Value!);
        var landing = await RunLanding.OfAsync(run, events.Failed ? [] : events.Value!, _git, cancellationToken)
            .ConfigureAwait(false);

        // The same words the dashboard and the live list use, worked out once.
        var told = RunNarrative.For(
            run,
            events.Failed ? [] : events.Value!,
            now,
            liveness,
            RunAttention.For(run, now, liveness),
            since);

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                run = run.RunId,
                summary = told.Now,
                story = told.Story,
                run.Team,
                run.Goal,
                run.Project,
                run.Path,
                run.Autonomy,
                run.Directory,
                started = run.Started,
                finished = run.Finished,
                ended = run.Ended,
                running = run.Running,
                liveness = TeamStyle.LivenessWord(liveness),
                owner = TeamStyle.OwnerJson(liveness),
                quietSeconds = (int)quiet.TotalSeconds,
                cost = run.CostUsd,
                run.Rounds,
                roundLimit = run.RoundLimit,
                elapsedSeconds = (int)run.Elapsed.TotalSeconds,
                atMostRemainingSeconds = run.AtMostRemaining is { } remaining ? (int)remaining.TotalSeconds : (int?)null,
                nodes = run.Nodes.Select(node => new
                {
                    node.Node,
                    node.Role,
                    node.State,
                    activity = run.Activity(node),
                    node.Turns,
                    cost = node.CostUsd,
                    node.Branch,
                    node.Denials,
                    node.Doing,
                    node.Said,
                    node.Trouble,
                    startedAt = node.Started,
                    tookSeconds = node.Took is { } took ? (int)took.TotalSeconds : (int?)null,
                    lastSeen = node.LastSeen,
                    node.Session,
                    takeOver = TakeOver(run, node),
                }),
                run.Branches,
                run.Merged,
                landing = landing is null ? null : new
                {
                    landing.Target,
                    landing.Branches,
                    landing.Commit,
                    landing.Repository,
                    landing.Standing?.Upstream,
                    pushed = landing.Standing?.Pushed,
                },
                run.GoalUnderstood,
                coverage = run.Coverage.Select(one => new
                {
                    one.Criterion,
                    one.Understood,
                    one.Verdict,
                    verdictInWords = one.InWords,
                    one.Because,
                    one.Source,
                }),

                // Each criterion with its reading, verdict and what was
                // delivered behind it, checked against the workers' reports.
                outcomes = CriterionOutcomes.Of(run, behind).Select(one => new
                {
                    one.Criterion,
                    one.Reading,
                    one.Verdict,
                    one.Because,
                    one.Source,
                    delivered = one.Delivered.Select(d => new { d.Node, d.Kind, at = d.Ref }),
                    one.Unfound,
                }),
                delivered = behind.Delivered.Select(one => new
                {
                    one.Node,
                    one.Kind,
                    at = one.Ref,
                    one.Note,
                }),
                evidence = behind.Evidence.Select(one => new
                {
                    one.Node,
                    one.Kind,
                    at = one.Ref,
                    one.Result,
                    one.Note,
                }),
                decisions = behind.Decisions.Select(one => new
                {
                    one.At,
                    one.What,
                    one.Outcome,
                    one.Detail,
                }),
                unreadableReports = behind.Unreadable,
            });

            return CommandOutput.Success();
        }

        // The narrative is the default drill-down. Diagnostic details remain
        // available with --verbose and in the unchanged JSON fields.
        if (since is not null || !output.IsVerbose)
        {
            output.WriteLine($"[bold]{Markup.Escape(told.Headline)}[/]");
            output.WriteLine(Markup.Escape(told.Now));
            output.WriteBlankLine();

            if (told.Story.Count == 0 && since is not null)
            {
                output.WriteLine($"  [dim]Nothing has happened since {since.Value.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}.[/]");
            }

            foreach (var line in told.Story)
            {
                output.WriteLine($"  {Markup.Escape(line)}");
            }

            output.WriteBlankLine();
            output.WriteLine($"  [dim]{Markup.Escape(told.Totals)}[/]");

            if (TeamStyle.Unresponsive(liveness, run, now) is { } stopped)
            {
                output.WriteLine(stopped);
                output.WriteLine(TeamStyle.CloseHint(run.RunId, liveness));
            }

            foreach (var gate in run.Waiting)
            {
                output.WriteLine($"  {Markup.Escape(gate.Brief)}");
                output.WriteLine($"  loadout team gate {Markup.Escape(run.RunId)} --gate {Markup.Escape(gate.Id)} --answer {Markup.Escape(gate.Choices[0])}");
            }

            foreach (var node in run.Nodes)
            {
                if (TakeOver(run, node) is { } command)
                {
                    output.WriteLine($"  [dim]take over: {Markup.Escape(command)}[/]");
                }
            }

            return CommandOutput.Success();
        }

        var unresponsive = TeamStyle.Unresponsive(liveness, run, now);

        output.WriteLine(
            $"[bold]{Markup.Escape(run.RunId)}[/]  {Markup.Escape(run.Team)}  "
            + (run.Project is { Length: > 0 } on ? $"{Markup.Escape(on)}  " : string.Empty)
            + $"{Markup.Escape(run.Autonomy)}  "
            + (unresponsive
                ?? (run.WaitingForYou
                    ? "[yellow]waiting for you[/]"
                    : run.Running
                        ? $"[yellow]running[/]  [dim]{Elapsed(quiet)} since it last said anything[/]"
                        : $"[dim]{Markup.Escape(run.Ended ?? "ended")}[/]"))
            + $"  [dim]{Rounds(run)}, {Elapsed(run.Elapsed)} so far, ${run.CostUsd:0.00}[/]");

        if (unresponsive is not null)
        {
            output.WriteLine($"  {TeamStyle.CloseHint(run.RunId, liveness)}");
        }

        // Everything wanting attention that is not a question - the
        // questions get their own block below, with how to answer them.
        foreach (var reason in RunAttention.For(run, _time.GetUtcNow())
            .Where(reason => reason.Kind != AttentionKind.Asking))
        {
            output.WriteBlankLine();
            output.WriteLine($"  [yellow]needs you[/] {Markup.Escape(reason.Detail)}");
            output.WriteLine($"    [dim]clears when {Markup.Escape(reason.Clears)}[/]");
        }

        // What it has stopped to ask, and how to answer it. The same questions
        // the dashboard shows, because they are the same files.
        foreach (var gate in run.Waiting)
        {
            output.WriteBlankLine();
            output.WriteLine($"  [yellow]waiting[/] {Markup.Escape(gate.Brief)}");
            output.WriteLine(
                $"    [dim]loadout team gate {Markup.Escape(run.RunId)} --gate {Markup.Escape(gate.Id)} "
                + $"--answer {Markup.Escape(gate.Choices[0])}[/]");
        }

        if (run.Goal is { Length: > 0 })
        {
            output.WriteLine($"  {Markup.Escape(run.Goal)}");
        }

        // What the lead made of it, straight under the goal, so the two can be
        // read against each other. A run working hard on a nearby, easier goal
        // looks busy and on track until somebody puts the two side by side.
        if (run.GoalUnderstood is { Length: > 0 } reading)
        {
            output.WriteLine($"    [dim]taken to mean: {Markup.Escape(reading)}[/]");
        }

        // What the goal was broken into, and where each part got to. Above the
        // nodes rather than below, because "is this run done" is answered here
        // and "what is each node up to" is the question after it.
        var outcomes = CriterionOutcomes.Of(run, behind);

        if (outcomes.Count > 0)
        {
            output.WriteBlankLine();

            foreach (var line in TeamStyle.Outcomes(outcomes))
            {
                output.WriteLine(line);
            }
        }

        if (run.AtMostRemaining is { } left)
        {
            // A ceiling, said as one. At this rate and using every round it
            // has left is the only claim the journal supports, and a bare
            // "about 6m" would be read as a prediction.
            output.WriteLine(
                $"  [dim]at this rate, up to {Elapsed(left)} more if it uses all "
                + $"{run.RoundLimit} rounds[/]");
        }

        // Where the work went, under what it achieved and above who did it,
        // because once a run is done this is the next thing anybody asks.
        if (landing is not null)
        {
            output.WriteBlankLine();

            foreach (var line in Landed(landing))
            {
                output.WriteLine(line);
            }
        }

        output.WriteBlankLine();

        foreach (var node in run.Nodes)
        {
            output.WriteLine(
                $"  {Markup.Escape(node.Node),-16} {Markup.Escape(node.Role),-22} "
                + $"{State(run.Activity(node))} [dim]{node.Turns,3} exchange(s)  ${node.CostUsd,6:0.00}[/]"
                + (node.Took is { } took ? $"  [dim]{Elapsed(took)}[/]" : string.Empty)
                + (node.Denials > 0 ? $"  [yellow]{node.Denials} denial(s)[/]" : string.Empty));

            if (node.Doing is { Length: > 0 } doing)
            {
                output.WriteLine($"  {string.Empty,-16} [dim]{Markup.Escape(doing)}[/]");
            }

            // Under it, not instead of it, and marked as the node's own words.
            // The two disagree sometimes and that is the useful part: a node
            // saying it is writing tests while every call it makes is a read
            // is the shape of one that has lost the thread.
            if (node.Said is { Length: > 0 } said)
            {
                output.WriteLine($"  {string.Empty,-16} [dim]says: {Markup.Escape(said)}[/]");
            }

            // What its process said on the way out. Without this a run that
            // failed at launch showed a node, a state and nothing else, and
            // the one line explaining the whole run - a rejected schema, a
            // missing binary - sat in the journal for somebody to find.
            if (node.Trouble is { Length: > 0 } trouble)
            {
                output.WriteLine($"  {string.Empty,-16} [red]{Markup.Escape(Short(trouble))}[/]");
            }

            if (node.Branch is { Length: > 0 } branch)
            {
                var taken = run.Merged.Contains(branch, StringComparer.Ordinal);

                output.WriteLine(
                    $"  {string.Empty,-16} [dim]{Markup.Escape(branch)}[/]"
                    + (taken ? "  [green]merged[/]" : "  [dim]not merged[/]"));
            }

            // Its conversation is kept out of every resume list, so this is
            // where somebody finds the way back into it.
            if (TakeOver(run, node) is { } command)
            {
                output.WriteLine($"  {string.Empty,-16} [dim]take over: {Markup.Escape(command)}[/]");
            }
        }

        /*
            What it left behind.

            The reports have carried this from the first run - what each node
            produced and what it showed for it - and nothing read any of it
            back. A run was a list of nodes, a state each and a cost, and
            answering "what did it actually do" meant opening the journal by
            hand.
        */
        if (behind.Delivered.Count > 0)
        {
            output.WriteBlankLine();
            output.WriteLine("[bold]delivered[/]");

            foreach (var one in behind.Delivered)
            {
                output.WriteLine(
                    $"  {Markup.Escape(one.Kind),-9} {Markup.Escape(one.Ref)}"
                    + $"  [dim]{Markup.Escape(one.Node)}[/]");

                if (one.Note is { Length: > 0 } note)
                {
                    output.WriteLine($"  {string.Empty,-9} [dim]{Markup.Escape(note)}[/]");
                }
            }
        }

        /*
            Counted per node, and only the failures written out.

            A run of any size has dozens of these - one had fifty-nine - and
            printing them all buries the single one that did not pass under
            thirty that did. The count says the work was checked; the failure
            is the part somebody has to read. Every one of them is still in
            --json, whole and untruncated.
        */
        if (behind.Evidence.Count > 0)
        {
            output.WriteBlankLine();
            output.WriteLine("[bold]shown for it[/]");

            foreach (var node in behind.Evidence.GroupBy(one => one.Node, StringComparer.Ordinal))
            {
                var passed = node.Count(one => string.Equals(one.Result, "pass", StringComparison.Ordinal));
                var failed = node.Where(one => string.Equals(one.Result, "fail", StringComparison.Ordinal)).ToList();
                var neither = node.Count() - passed - failed.Count;

                var counted = new List<string>();

                if (passed > 0) { counted.Add($"{passed} passed"); }
                if (failed.Count > 0) { counted.Add($"[red]{failed.Count} failed[/]"); }
                if (neither > 0) { counted.Add($"{neither} not run"); }

                output.WriteLine(
                    $"  {Markup.Escape(node.Key),-16} [dim]{string.Join(", ", counted)}[/]");

                foreach (var one in failed)
                {
                    output.WriteLine(
                        $"  {string.Empty,-16} [red]failed[/] {Markup.Escape(one.Kind)}: "
                        + Markup.Escape(Short(one.Ref)));
                }
            }
        }

        if (behind.Decisions.Count > 0)
        {
            output.WriteBlankLine();
            output.WriteLine("[bold]decided[/]");

            foreach (var one in behind.Decisions)
            {
                output.WriteLine(
                    $"  [dim]{one.At.ToLocalTime():HH:mm:ss}[/]  {Markup.Escape(one.Outcome),-11} "
                    + Markup.Escape(Short(one.What))
                    + (one.Detail is { Length: > 0 } why ? $"  [dim]{Markup.Escape(Short(why))}[/]" : string.Empty));
            }
        }

        // Named rather than skipped: a node whose report will not parse is a
        // node whose work nobody can see, and a shorter list looks the same as
        // a quieter run.
        foreach (var one in behind.Unreadable)
        {
            output.WriteBlankLine();
            output.WriteLine($"  [yellow]unreadable[/] {Markup.Escape(one)} [dim]could not be read back[/]");
        }

        output.WriteBlankLine();
        output.WriteLine($"[dim]journal: {Markup.Escape(Path.Combine(run.Directory, "journal.jsonl"))}[/]");
        output.WriteLine($"[dim]Read it with:[/] loadout team log {Markup.Escape(run.RunId)}");

        return CommandOutput.Success();
    }

    /// <summary>
    /// Where a run's work went, whether it has left this machine, and what to
    /// do about it when it has not.
    /// </summary>
    /// <remarks>
    /// A run never pushes, so "merged" on its own reads as finished when the
    /// work is still somewhere only this machine can see.
    /// </remarks>
    internal static IReadOnlyList<string> Landed(Landing landing)
    {
        var count = landing.Branches.Count == 1 ? "1 branch" : $"{landing.Branches.Count} branches";
        var target = Markup.Escape(landing.Target);
        var lines = new List<string>
        {
            $"  [bold]landed[/]  merged {count} into {target}"
                + (landing.Repository is { Length: > 0 } at ? $" [dim]in {Markup.Escape(at)}[/]" : string.Empty),
        };

        var commit = landing.Commit is { Length: > 7 } full ? full[..7] : landing.Commit;
        var next = $"    [dim]next: push {target}, or put it on a branch of its own and open a pull request[/]";

        switch (landing.Standing)
        {
            case { Pushed: true, Upstream: { } upstream }:
                lines.Add($"    [green]pushed[/]  {Markup.Escape(commit!)} is on {Markup.Escape(upstream)}");
                break;

            case { Upstream: { } upstream }:
                lines.Add(
                    $"    [yellow]not pushed[/]  {Markup.Escape(commit!)} is not on {Markup.Escape(upstream)} "
                    + "yet, so only this machine has it");
                lines.Add(next);
                break;

            case { Upstream: null }:
                lines.Add($"    [yellow]not pushed[/]  {target} has no upstream, so only this machine has it");
                lines.Add(next);
                break;

            default:
                // An older journal, or a repository that has moved: what is
                // still true is that a run does not push.
                lines.Add($"    [dim]a run never pushes, so this is only on this machine until {target} is pushed[/]");
                break;
        }

        return lines;
    }

    /// <summary>
    /// Enough of a reference to recognise it.
    /// </summary>
    /// <remarks>
    /// A node will happily put a whole command line or a forty-character hash
    /// in here, and a run with fifty pieces of evidence then scrolls off the
    /// top. The full text is in the report, and --json gives it back whole.
    /// </remarks>
    private static string Short(string text) =>
        text.Length <= 72 ? text : text[..69] + "...";

    /// <summary>
    /// One line for each live run, in the dashboard's words: who, doing what,
    /// round, time, cost and when it was last heard from.
    /// </summary>
    /// <remarks>
    /// Live means the journal says it is still going, which includes a run
    /// whose process has gone: its line says it is not responding, and that is
    /// exactly what somebody glancing at the list needs to see.
    /// </remarks>
    private int Live(CommandOutput output)
    {
        var now = _time.GetUtcNow();
        var shown = 0;

        foreach (var id in _journal.List(int.MaxValue))
        {
            if (_journal.Summarise(id) is not { Succeeded: true, Value: { Running: true } run })
            {
                continue;
            }

            var liveness = TeamStyle.LivenessOf(run, _ownership, now);
            var line = RunNarrative.Now(run, now, liveness, RunAttention.For(run, now, liveness));

            output.WriteLine($"[bold]{Markup.Escape(run.RunId)}[/]  {Markup.Escape(line)}");
            shown++;
        }

        if (shown == 0)
        {
            output.WriteLine("No team run is live.");
            output.WriteLine("[dim]Runs that have ended:[/] loadout team runs");
        }

        return CommandOutput.Success();
    }

    /// <summary>
    /// A node's state, coloured, and padded to a column.
    /// </summary>
    /// <remarks>
    /// The padding is applied to the word and the colour wrapped round it
    /// afterwards, rather than the other way about. Padding the marked-up
    /// string counts the tags: "[red]failed[/]" is eighteen characters of
    /// which six are the word, so a column of states lined up only for
    /// whichever ones happened to carry the same length of markup.
    /// </remarks>
    /// <summary>
    /// One criterion's verdict, as a word and a mark.
    /// </summary>
    /// <remarks>
    /// The word as well as the colour, because a run somebody reads down a
    /// pipe, in a screen reader, or on a terminal with no colour has to be able
    /// to tell a met criterion from one nobody touched - which is the same rule
    /// the whole of this output follows.
    /// </remarks>
    private static string State(string state)
    {
        var word = state switch
        {
            "needs-decision" => "needs a decision",
            _ => state,
        };

        var padded = Markup.Escape(word).PadRight(17);

        return state switch
        {
            "working" => $"[blue]{padded}[/]",
            "done" or "ended" => $"[green]{padded}[/]",
            "failed" => $"[red]{padded}[/]",
            "waiting for you" => $"[bold yellow]{padded}[/]",
            "blocked" or "needs-decision" => $"[yellow]{padded}[/]",
            _ when state.StartsWith("waiting on ", StringComparison.Ordinal) || state == "between turns"
                => $"[grey]{padded}[/]",
            _ => padded,
        };
    }

    private static string Rounds(RunSummary run) => run.RoundLimit > 0
        ? $"round {run.Rounds} of {run.RoundLimit}"
        : $"{run.Rounds} round(s)";

    /// <summary>
    /// The command that carries a node's conversation on by hand, or null.
    /// </summary>
    /// <remarks>
    /// Only once the run has ended, the same as the dashboard: a run still
    /// going resumes its own nodes, and two hands on one conversation fork it.
    /// </remarks>
    internal static string? TakeOver(RunSummary run, RunNode node)
    {
        if (run.Running || node.Session is not { Length: > 0 } session)
        {
            return null;
        }

        return $"loadout resume {session}"
            + (run.Project is { Length: > 0 } project
                ? " --project " + (project.Any(char.IsWhiteSpace) ? $"\"{project}\"" : project)
                : string.Empty);
    }

    internal static string Elapsed(TimeSpan span) => span.TotalMinutes < 1
        ? $"{(int)span.TotalSeconds}s"
        : span.TotalHours < 1 ? $"{(int)span.TotalMinutes}m" : $"{(int)span.TotalHours}h {span.Minutes}m";
}

/// <summary>The files a run delivered, rather than the commits it named.</summary>
/// <remarks>
/// A node reports what it produced by reference, because a commit hash is what
/// it can say truthfully about work it has committed. "What did this run
/// deliver" is a question about files, and answering it meant knowing which
/// repository the run used and typing git at it.
/// </remarks>
[Description("List the files a team run delivered, resolved from the commits its nodes reported.")]
[CommandMeta(CommandCategory.Start, Intent = "team outbox delivered files artefacts output run produced")]
public sealed class TeamOutboxCommand : AsyncCommand<TeamOutboxCommand.Settings>
{
    private readonly IRunJournal _journal;
    private readonly IRunOutbox _outbox;
    private readonly IAnsiConsole _console;

    public TeamOutboxCommand(IRunJournal journal, IRunOutbox outbox, IAnsiConsole console)
    {
        _journal = journal;
        _outbox = outbox;
        _console = console;
    }

    public sealed class Settings : GlobalSettings
    {
        [CommandArgument(0, "[RUN]")]
        [Description("The run, as 'team runs' shows it. The most recent one when omitted.")]
        public string? Run { get; init; }
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);
        var runId = settings.Run ?? _journal.List(1).FirstOrDefault();

        if (runId is null)
        {
            return output.Fail(
                "No team has run on this machine yet. Start one with: loadout team run <team> \"<goal>\"",
                ExitCode.ProjectNotFound);
        }

        var read = await _outbox.ForAsync(runId, cancellationToken).ConfigureAwait(false);

        if (read.Failed)
        {
            return output.Fail(read);
        }

        var outbox = read.Value!;

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                run = runId,
                outbox.Repository,
                files = outbox.Files.Select(one => new
                {
                    one.Path,
                    one.Change,
                    one.Commit,
                    one.Node,
                }),
                loose = outbox.Loose.Select(one => new
                {
                    one.Path,
                    one.Kind,
                    one.Bytes,
                    one.Node,
                    one.Note,
                }),
                outbox.Missing,
            });

            return CommandOutput.Success();
        }

        if (outbox.Repository is null)
        {
            // Every node had a worktree of its own, or none was launched at
            // all. Without a repository there is nothing to resolve a commit
            // against, and saying so beats an empty list that reads as "this
            // run produced nothing".
            output.WriteLine(
                "[yellow]This run does not say which repository it worked in,[/] so its commits "
                + "cannot be resolved to files.");

            foreach (var one in outbox.Missing)
            {
                output.WriteLine($"  [dim]{Markup.Escape(one)}[/]");
            }

            // A file reported by its full path needs no repository to be found.
            Loose(output, outbox);

            return CommandOutput.Success();
        }

        output.WriteLine($"[bold]{Markup.Escape(runId)}[/]  [dim]{Markup.Escape(outbox.Repository)}[/]");

        if (outbox.Files.Count == 0 && outbox.Missing.Count == 0 && outbox.Loose.Count == 0)
        {
            output.WriteBlankLine();
            output.WriteLine("  [dim]No node reported a commit.[/]");

            return CommandOutput.Success();
        }

        output.WriteBlankLine();

        foreach (var commit in outbox.Files.GroupBy(one => one.Commit, StringComparer.Ordinal))
        {
            var node = commit.First().Node;

            output.WriteLine(
                $"  [dim]{Markup.Escape(Short(commit.Key))}  {Markup.Escape(node)}[/]");

            foreach (var file in commit)
            {
                output.WriteLine(
                    $"    {Change(file.Change)} {Markup.Escape(file.Path)}");
            }
        }

        Loose(output, outbox);

        // Named, because a commit the repository cannot find is the difference
        // between a run that produced nothing and one whose work nobody can
        // reach - and those look identical in a list that simply omits it.
        foreach (var one in outbox.Missing)
        {
            output.WriteBlankLine();
            output.WriteLine(
                $"  [yellow]not found[/] {Markup.Escape(Short(one))} "
                + "[dim]reported by a node, and not in this repository[/]");
        }

        return CommandOutput.Success();
    }

    /// <summary>
    /// The files a node reported that no commit of its carries.
    /// </summary>
    /// <remarks>
    /// Not every useful thing a run makes gets committed. A planner on one real
    /// run wrote PLAN.md and reported it, and an outbox built only out of
    /// commits said that run had changed one README and nothing else.
    /// </remarks>
    private static void Loose(CommandOutput output, Outbox outbox)
    {
        if (outbox.Loose.Count == 0)
        {
            return;
        }

        output.WriteBlankLine();
        output.WriteLine("  [dim]not committed[/]");

        foreach (var one in outbox.Loose)
        {
            var size = one.Bytes is { } bytes
                ? $"[dim]{Size(bytes)}[/]"
                : "[yellow]gone[/]";

            output.WriteLine(
                $"    [dim]{Markup.Escape(one.Kind).PadRight(8)}[/] {Markup.Escape(one.Path)}"
                + $"  {size}  [dim]{Markup.Escape(one.Node)}[/]");
        }
    }

    /// <summary>How big, in whatever unit does not need a calculator.</summary>
    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB",
    };

    /// <summary>The word, padded, then coloured - never the other way about.</summary>
    private static string Change(string change)
    {
        var padded = Markup.Escape(change).PadRight(8);

        return change switch
        {
            "added" => $"[green]{padded}[/]",
            "removed" => $"[red]{padded}[/]",
            _ => $"[dim]{padded}[/]",
        };
    }

    /// <summary>A commit is recognisable long before it is complete.</summary>
    private static string Short(string commit) =>
        commit.Length > 12 ? commit[..12] : commit;
}

/// <summary>Everything a run wrote down, as it wrote it.</summary>
[Description("Read a team run's journal, one line per thing that happened. --follow watches a run that is still going.")]
[CommandMeta(CommandCategory.Start, Intent = "team log journal follow tail watch run")]
public sealed class TeamLogCommand : AsyncCommand<TeamLogCommand.Settings>
{
    /// <summary>How long to wait before looking at the journal again while following.</summary>
    /// <remarks>
    /// A node's turn takes tens of seconds, so nothing is missed by waiting
    /// half of one, and a tighter loop would spend a core on an idle file.
    /// </remarks>
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly IRunJournal _journal;
    private readonly IAnsiConsole _console;

    public TeamLogCommand(IRunJournal journal, IAnsiConsole console)
    {
        _journal = journal;
        _console = console;
    }

    public sealed class Settings : GlobalSettings
    {
        [CommandArgument(0, "[RUN]")]
        [Description("The run, as 'team runs' shows it. The most recent one when omitted.")]
        public string? Run { get; init; }

        [CommandOption("--follow")]
        [Description("Keep reading as the run writes, until it finishes.")]
        public bool Follow { get; init; }

        [CommandOption("--events")]
        [Description("Only what happened: drop the running commentary and the tool calls.")]
        public bool Events { get; init; }
    }
    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        var runId = settings.Run ?? _journal.List(1).FirstOrDefault();

        if (runId is null)
        {
            return output.Fail(
                "No team has run on this machine yet. Start one with: loadout team run <team> \"<goal>\"",
                ExitCode.ProjectNotFound);
        }

        var read = _journal.Read(runId);

        if (read.Failed)
        {
            return output.Fail(read);
        }

        // In the order they happened rather than the order they were written
        // down, which differ for anything folded in out of a side file. The
        // tail below keeps arrival order instead: a live watch shows things as
        // they land, and cannot reorder what it has already printed.
        var events = RunJournal.InOrder(read.Value!);

        if (output.IsJson)
        {
            // Read once, whatever --follow says: a document that never ends
            // is not one anything can parse.
            output.WriteJson(new
            {
                run = runId,
                events = events.Select(entry => new
                {
                    at = entry.At,
                    node = entry.Node,
                    kind = entry.Kind,
                    line = RunJournal.Describe(entry),
                }),
            });

            return CommandOutput.Success();
        }

        var seen = 0;

        foreach (var entry in events)
        {
            seen++;

            if (settings.Events && !RunJournal.Happened(entry))
            {
                continue;
            }

            output.WriteLine(TeamStyle.Line(entry));
        }

        if (!settings.Follow || read.Value!.Any(entry => entry.Kind == "run.finished"))
        {
            return CommandOutput.Success();
        }

        if (!settings.AllowsPrompting)
        {
            // Following is watching, and nobody is. The lines above are the
            // whole answer rather than a wait nothing would end.
            output.WriteLine("[dim]Not following: there is nobody here to watch it.[/]");

            return CommandOutput.Success();
        }

        output.WriteLine("[dim]Following. Ctrl+C to stop.[/]");

        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(Interval, cancellationToken).ConfigureAwait(false);

            var again = _journal.Read(runId);

            if (again.Failed)
            {
                continue;
            }

            foreach (var entry in again.Value!.Skip(seen))
            {
                seen++;

                if (!settings.Events || RunJournal.Happened(entry))
                {
                    output.WriteLine(TeamStyle.Line(entry));
                }

                if (entry.Kind == "run.finished")
                {
                    return CommandOutput.Success();
                }
            }
        }

        return CommandOutput.Success();
    }
}

/// <summary>Runs a team against a project.</summary>
/// <remarks>
/// The only place a run starts. The launcher's screen and the dashboard,
/// when they exist, run this command through the same parser rather than
/// starting nodes themselves.
/// </remarks>
[Description("Run a team against a project, with a goal. --dry-run shows the lead's launch and starts nothing.")]
[CommandMeta(CommandCategory.Start,
    Intent = "team run orchestrate agents swarm autonomous goal", Mutates = true, Example = "loadout team run iterating-project \"Add --since to loadout usage\"")]
public sealed partial class TeamRunCommand : AsyncCommand<TeamRunCommand.Settings>
{
    private readonly ITeamRunner _runner;
    private readonly IPlatformPaths _paths;
    private readonly IProcessInspector _processes;
    private readonly Loadout.Core.Git.IGitManager _git;
    private readonly Loadout.Core.Configuration.IConfigurationService _configuration;
    private readonly ITeamCatalogue _teams;
    private readonly ISpecialistLibrary _library;
    private readonly IWorkspaceManager _workspace;
    private readonly IProjectService _projects;
    private readonly IAnsiConsole _console;
    private readonly Loadout.Core.Capabilities.ICapabilityOffers? _offers;
    private readonly Loadout.Core.Tasks.ITaskService _tasks;

    private readonly ReadingProfile _reading;

    private readonly IProjectCheckouts? _checkouts;

    private readonly IRunJournal? _journal;
    private readonly IQueueService? _queues;
    private readonly IRunOwnership? _ownership;

    public TeamRunCommand(
        ITeamRunner runner,
        IPlatformPaths paths,
        IProcessInspector processes,
        Loadout.Core.Git.IGitManager git,
        Loadout.Core.Configuration.IConfigurationService configuration,
        ITeamCatalogue teams,
        ISpecialistLibrary library,
        IWorkspaceManager workspace,
        IProjectService projects,
        IAnsiConsole console,
        ReadingProfile reading,
        Loadout.Core.Tasks.ITaskService tasks,
        IProjectCheckouts? checkouts = null,
        Loadout.Core.Capabilities.ICapabilityOffers? offers = null,
        IRunJournal? journal = null,
        IQueueService? queues = null,
        IRunOwnership? ownership = null)
    {
        _checkouts = checkouts;
        _journal = journal;
        _queues = queues;
        _ownership = ownership;
        _runner = runner;
        _paths = paths;
        _processes = processes;
        _git = git;
        _configuration = configuration;
        _teams = teams;
        _library = library;
        _workspace = workspace;
        _projects = projects;
        _console = console;
        _reading = reading;
        _tasks = tasks;
        _offers = offers;
    }

    public sealed class Settings : TeamSettings
    {
        [CommandArgument(0, "<TEAM>")]
        [Description("The team to run, as 'team list' shows it.")]
        public string Team { get; init; } = string.Empty;

        [CommandArgument(1, "<GOAL>")]
        [Description("What the run is for, in your words. The lead's whole task.")]
        public string Goal { get; init; } = string.Empty;

        [CommandOption("--autonomy <MODE>")]
        [Description("manual, supervised or autonomous. Defaults to the team's own setting.")]
        public string? Autonomy { get; init; }

        /// <summary>A ceiling on lead turns, or none.</summary>
        /// <remarks>
        /// Defaulted to no cap. A round is a crude ceiling on something
        /// measured in money, and the team's budget is the one that does the
        /// work: the run that prompted this took four of its five rounds while
        /// spending 20.84 of a 25 budget, so the limit in the way was never the
        /// limit that mattered. A run still cannot be uncapped in both - the
        /// runner refuses one with no budget and no rounds.
        /// </remarks>
        [CommandOption("--rounds <N>")]
        [Description(
            "A ceiling on how many times the lead may come back with more requests. "
            + "None by default: the team's budget and two rounds without progress stop it.")]
        public int Rounds { get; init; }

        [CommandOption("--usd <AMOUNT>")]
        [Description(
            "What this run may spend in all, in US dollars, overriding the team's budget; or none for no cap. "
            + "Change it while it runs with 'team budget'.")]
        public string? Usd { get; init; }

        [CommandOption("--model <MODEL>")]
        [Description("A model for every node, overriding the team's and the project's. Written as the agent spells it.")]
        public string? Model { get; init; }

        /// <summary>
        /// What the run is judged on, one per use of the option.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Without these a run ends when the lead says done and nothing argues.
        /// That is fine while somebody is watching, and it is the whole of the
        /// check on an autonomous run, which is the case where nobody is.
        /// </para>
        /// <para>
        /// Repeated rather than one comma-separated string, because a
        /// criterion is a sentence and sentences contain commas.
        /// </para>
        /// </remarks>
        [CommandOption("--done-when <CRITERION>")]
        [Description(
            "Something that must be true for the run to be done. Repeat it for each. "
            + "The lead must report a verdict and evidence for every one.")]
        public string[] DoneWhen { get; init; } = [];

        /// <summary>Commands every node may run without asking, for this run.</summary>
        /// <remarks>
        /// An autonomous run asks nobody, so before this it could not be
        /// widened at all: the node was refused and the run stopped.
        /// </remarks>
        [CommandOption("--allow <COMMAND>")]
        [Description(
            "A shell command or tool every node may use without asking, such as \"git apply\" or WebFetch. Repeat it for each. "
            + "Given as if you had said don't ask again, and still held to where each node may write.")]
        public string[] Allow { get; init; } = [];

        /// <summary>
        /// Leave every one of the project's standing criteria out of this run.
        /// </summary>
        /// <remarks>
        /// All or nothing on purpose. A single one is dropped by naming it with
        /// <see cref="DropProjectDoneWhen"/>, which is what the dashboard sends
        /// for a box somebody unticked.
        /// </remarks>
        [CommandOption("--no-project-done-when")]
        [Description(
            "Hold this run to none of the project's standing done-when criteria (teams: done_when: in its "
            + "project.yaml). The run's journal records that they were left out.")]
        public bool NoProjectDoneWhen { get; init; }

        [CommandOption("--drop-project-done-when <CRITERION>")]
        [Description(
            "Leave one of the project's standing done-when criteria out of this run, named as the project "
            + "writes it. Repeat it for each.")]
        public string[] DropProjectDoneWhen { get; init; } = [];

        /// <summary>
        /// How long the lead's questions wait for an answer before its
        /// recommendation is taken, overriding the team's own rule.
        /// </summary>
        /// <remarks>
        /// For a run nobody is going to sit and watch. Only the lead's own
        /// questions - never a gate on an outward action or a merge - and only
        /// where the answer arrives as a file, which is a run started from the
        /// dashboard or the daemon. A terminal prompt waits for you.
        /// </remarks>
        [CommandOption("--take-recommendation-after <DURATION>")]
        [Description(
            "Take the lead's recommendation when one of its questions has had no answer for this long: "
            + "30m, 2h, or never. Only on a run answered from the dashboard; never for an outward action or a merge.")]
        public string? TakeRecommendationAfter { get; init; }

        /// <summary>What a timed question does when nobody answers, overriding the team's rule.</summary>
        [CommandOption("--on-timeout <WHAT>")]
        [Description(
            "What a timed question does when nobody answers: think-again-once (the default) sends it back "
            + "to the lead once and then takes its recommendation, recommend takes it at once, think-again "
            + "always sends it back. Each send-back is a round.")]
        public string? OnTimeout { get; init; }

        /// <summary>
        /// A task on the project's list that this run is for.
        /// </summary>
        /// <remarks>
        /// The run then moves that task, to doing and on to where it lands,
        /// rather than adding a <c>team-</c> task of its own beside it - two
        /// rows for one piece of work, one of which nobody would ever close.
        /// </remarks>
        [CommandOption("--task <ID>")]
        [Description(
            "A task on the project's list that this run is for. The run moves it to doing, then done or blocked, "
            + "instead of adding a task of its own.")]
        public string? Task { get; init; }

        [CommandOption("--despite-requires")]
        [Description(
            "Start the run even though its --task requires a task not yet done. Asked for instead when somebody is "
            + "there to answer; needed when nobody is.")]
        public bool DespiteRequires { get; init; }

        /// <summary>
        /// A worktree of the project's repository to work in instead of its checkout.
        /// </summary>
        /// <remarks>
        /// What a team's queue gives each run, so an unattended run never
        /// works in, merges into, or switches the branch of the tree the
        /// person is using.
        /// </remarks>
        [CommandOption("--work-in <PATH>")]
        [Description(
            "A worktree of the project's repository for the run to work in, instead of the project's own checkout. "
            + "Its nodes branch from it and its merges land in it.")]
        public string? WorkIn { get; init; }

        /// <summary>What started the run, where something other than a person did.</summary>
        /// <remarks>
        /// Hidden because nobody types it: a trigger passes it so it can find
        /// the run again by the money it set aside, rather than guessing that
        /// the newest run on the machine is its own.
        /// </remarks>
        [CommandOption("--origin <TEXT>", IsHidden = true)]
        public string? Origin { get; init; }

        /// <summary>The run this one carries on from, after it ended short of its done-when.</summary>
        [CommandOption("--follows <RUN>")]
        [Description(
            "Carry on from a run that ended short of its done-when. The lead is told how it ended, what stopped it "
            + "and what was decided about it, and the two runs are linked. 'team blocked resolve' passes this for you.")]
        public string? Follows { get; init; }

        /// <summary>The id the run is to have, chosen by whatever started it.</summary>
        /// <remarks>
        /// Hidden because nobody types it: the daemon chooses one before it
        /// starts the run, so the page that asked can link to the run before
        /// the run has written anything.
        /// </remarks>
        [CommandOption("--run-id <ID>", IsHidden = true)]
        [Description("The id the run is to have, as yyyyMMdd-HHmm-xxxx. The daemon chooses it; a run that names an existing one is refused.")]
        public string? RunId { get; init; }
    }

    /// <summary>
    /// Why an id given with <c>--run-id</c> cannot be used, or null when it can.
    /// </summary>
    /// <remarks>
    /// The form is the one a run makes for itself, so the id is a directory
    /// name and sorts with the rest. An id that names a run already there is
    /// refused rather than reused: a second run writing into the first's
    /// journal would leave neither readable.
    /// </remarks>
    internal static string? RunIdRejection(IPlatformPaths paths, string? runId)
    {
        ArgumentNullException.ThrowIfNull(paths);

        if (runId is null)
        {
            return null;
        }

        if (!RunIdForm().IsMatch(runId))
        {
            return $"'{runId}' is not a run id. One reads yyyyMMdd-HHmm-xxxx, such as 20261210-2200-f54e.";
        }

        return Directory.Exists(Path.Combine(paths.Paths.State, "teams", "runs", runId))
            ? $"There is already a run called {runId}. Choose another id, or leave --run-id out and one is made."
            : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{8}-\d{4}-[0-9a-f]{4}$")]
    private static partial System.Text.RegularExpressions.Regex RunIdForm();

    /// <summary>
    /// Everything the run is given, with what this machine decided in it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Its own method because three of these are decided here and nowhere
    /// else - what a team may do outwardly, what a remediator may do with each
    /// kind of task, and which remedies have been agreed to - and two of them
    /// were computed and then dropped on the floor. The ceiling was worked out
    /// and checked and never passed, so an autonomous team got no outward
    /// action however this machine was configured; and `team remedy trust`
    /// wrote to a file no run ever read, so a trusted remedy was held for a
    /// person anyway.
    /// </para>
    /// <para>
    /// Neither showed. A missing optional argument is not a compile error, and
    /// the safe direction the runner takes when it is told nothing - grant
    /// nothing - is indistinguishable from a machine that allows nothing.
    /// </para>
    /// </remarks>
    internal static TeamRunRequest Requesting(
        string projectHandle,
        TeamDefinition team,
        SpecialistCatalogue specialists,
        Settings settings,
        string autonomy,
        TeamCeiling.Decision ceiling,
        Loadout.Models.Configuration.MachineConfig? machine,
        Loadout.Models.Projects.ProjectTeams? projectTeams,
        IReadOnlyList<string>? taskDoneWhen = null,
        string? goal = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(ceiling);
        ArgumentNullException.ThrowIfNull(team);

        return new TeamRunRequest(
            projectHandle,
            team,
            specialists,
            goal ?? settings.Goal,
            autonomy,
            settings.DryRun,
            settings.Agent,
            settings.Rounds,
            settings.Offline,
            settings.NoSync,
            settings.Model,

            // What this machine let the team keep of what it asked for. A run
            // does not work this out for itself.
            OutwardAllowed: ceiling.Allowed,

            Allow: [.. settings.Allow.Where(one => !string.IsNullOrWhiteSpace(one))],

            Remediation: machine?.Teams.Remediation,

            // Never read from the team's directory, which its own nodes write
            // in. Trust lives on this machine or it is not trust.
            TrustedRemedies: machine?.Teams.TrustedRemedies,
            TrustedTools: machine?.Teams.TrustedTools,

            // Blank ones dropped rather than passed through: an empty criterion
            // is one the lead can never report a verdict on, so it would refuse
            // every done for ever.
            //
            // The task's own come after the run's, so a run for a task is held
            // to the finish line somebody wrote on it without having to type
            // it again; one given both ways is held to once.
            Criteria: [.. settings.DoneWhen
                .Concat(taskDoneWhen ?? [])
                .Select(one => one.Trim())
                .Where(one => one.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)],

            // The run's own, then the team's. Neither means a person answers,
            // and so does "never" given for the run, whatever the team says.
            TakeRecommendationAfter: TeamDuration.IsNever(settings.TakeRecommendationAfter)
                ? null
                : TeamDuration.Parse(settings.TakeRecommendationAfter)
                    ?? TeamDuration.Parse(team.Rules.TakeRecommendationAfter),

            // Checked before this is reached, so a figure that does not read
            // has already been refused rather than quietly becoming not set.
            Budget: UsdCap.TryParse(settings.Usd, out var budget) ? budget : UsdCap.Unset,
            MachineBudget: MachineBudget(machine),
            Task: settings.Task is { Length: > 0 } task ? task.Trim() : null,
            Origin: settings.Origin is { Length: > 0 } origin ? origin.Trim() : null,
            Follows: settings.Follows is { Length: > 0 } follows ? follows.Trim() : null,

            // Here and not in the runner, for the reason the rest of this is:
            // every way a run starts - this command, the dashboard, a schedule,
            // a webhook - comes through here, so none of them can forget it.
            Standing: StandingCriteria.Resolve(
                projectTeams?.For(team.Name) ?? [],
                settings.NoProjectDoneWhen,
                settings.DropProjectDoneWhen),

            // The run's own, then the team's; the runner's default where neither says.
            OnTimeout: TeamTimeout.Parse(settings.OnTimeout) ?? TeamTimeout.Parse(team.Rules.OnTimeout),

            // Checked before this is reached, so it is the form a run makes
            // and names no run already there.
            RunId: settings.RunId);
    }

    /// <summary>Why a path is not in a worktree of the project's repository, or null when it is.</summary>
    /// <remarks>
    /// Checked against the repository's own list of worktrees rather than by
    /// asking the directory, so a different repository - or a copy of this
    /// one - can never stand in for the project.
    /// </remarks>
    internal static async Task<string?> WorktreeRejectionAsync(
        Loadout.Core.Git.IGitManager git,
        Loadout.Models.Projects.ProjectResolution project,
        string path,
        CancellationToken ct)
    {
        if (project.LocalPath is not { Length: > 0 } repository)
        {
            return $"{project.Entry.Slug} has no checkout on this machine, so it has no worktrees either.";
        }

        if (!Directory.Exists(path))
        {
            return $"There is no directory at {path}.";
        }

        var listed = await git.ListWorktreesAsync(repository, ct).ConfigureAwait(false);

        if (listed.Failed)
        {
            return $"The worktrees of {repository} could not be listed: {listed.Error}";
        }

        // The top of the tree the path is in, as git names it. git lists
        // worktrees with symbolic links resolved - on macOS /var is
        // /private/var - so the path as given is compared in git's spelling,
        // or a real worktree reached through a link is refused.
        var root = await git.FindRepositoryRootAsync(path, ct).ConfigureAwait(false);

        if (root.Failed)
        {
            return $"{path} is not a worktree of {project.Entry.Slug}'s repository.";
        }

        var wanted = Path.GetFullPath(root.Value!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return listed.Value!.Any(one => string.Equals(
                Path.GetFullPath(one.Path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                wanted,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            ? null
            : $"{path} is not a worktree of {project.Entry.Slug}'s repository.";
    }

    /// <summary>
    /// This machine's default team budget, or not set. Read leniently: it was
    /// checked when it was set, and a file edited by hand into nonsense means
    /// no default rather than no cap.
    /// </summary>
    internal static UsdCap MachineBudget(Loadout.Models.Configuration.MachineConfig? machine) =>
        UsdCap.TryParse(machine?.Teams.Budget, out var cap) ? cap : UsdCap.Unset;

    /// <summary>The project's criteria as a run is about to be held to them, in a line.</summary>
    internal static string StandingLine(StandingCriteria standing)
    {
        ArgumentNullException.ThrowIfNull(standing);

        var held = standing.Applied.Count > 0
            ? $"Also held to the project's done-when: {string.Join("; ", standing.Applied)}."
            : "Held to none of the project's done-when.";

        return standing.Dropped.Count > 0
            ? $"{held} Left out for this run: {string.Join("; ", standing.Dropped)}."
            : held;
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        // Before anything is looked up: a figure that does not read must not
        // become "not set", and never "no cap".
        if (!UsdCap.TryParse(settings.Usd, out _))
        {
            return output.Fail(UsdCap.Refusal(settings.Usd!), ExitCode.InvalidArguments);
        }

        if (RunIdRejection(_paths, settings.RunId) is { } badId)
        {
            return output.Fail(badId, ExitCode.InvalidArguments);
        }

        var resolution = await ProjectHandle
            .ResolveAsync(_projects, settings.Project, settings.Repo, cancellationToken)
            .ConfigureAwait(false);

        if (resolution.Failed)
        {
            return output.Fail(resolution);
        }

        var project = resolution.Value!;

        var (catalogue, specialists, _) = await TeamLoading
            .LoadAsync(_teams, _library, _workspace, _projects, settings, cancellationToken)
            .ConfigureAwait(false);

        var team = catalogue.Find(settings.Team);

        if (team is null)
        {
            return output.Fail(
                $"No team named '{settings.Team}'. See what there is with: loadout team list",
                ExitCode.ProjectNotFound);
        }

        if (string.IsNullOrWhiteSpace(settings.Goal))
        {
            return output.Fail("A run needs a goal: what the lead is for, in your words.", ExitCode.InvalidArguments);
        }

        // Refused rather than ignored: a duration nobody could read would
        // otherwise mean "wait for a person" without saying so, and somebody
        // who asked for their run to keep moving overnight would find it had
        // not.
        if (settings.TakeRecommendationAfter is { Length: > 0 } after
            && !TeamDuration.IsNever(after)
            && TeamDuration.Parse(after) is null)
        {
            return output.Fail(TeamDuration.Refusal(after), ExitCode.InvalidArguments);
        }

        if (settings.OnTimeout is { Length: > 0 } onTimeout && TeamTimeout.Parse(onTimeout) is null)
        {
            return output.Fail(TeamTimeout.Refusal(onTimeout), ExitCode.InvalidArguments);
        }

        var autonomy = (settings.Autonomy ?? team.Rules.Autonomy).Trim().ToLowerInvariant();

        if (RunAllowances.Parse(settings.Allow).Refused is { Count: > 0 } notAllowed)
        {
            return output.Fail(RunAllowances.Explain(notAllowed), ExitCode.InvalidArguments);
        }

        if (autonomy == "manual" && !settings.AllowsPrompting && !settings.DryRun && !Serving(_paths, _processes))
        {
            // Manual mode is a person at every gate. Without one there is
            // nobody to hold them, and a run that answered its own gates
            // would be autonomous wearing manual's name. A daemon serving the
            // dashboard is somewhere to hold them: with nobody at a terminal,
            // DriveAsync sends every question there, and a person answers it
            // on the page, as a manual run started from the page expects.
            return output.Fail(
                "Manual mode asks a person at every step, and nobody can answer here. "
                + "Run it from a terminal, or choose --autonomy supervised.",
                ExitCode.TerminalRequired);
        }

        // What this machine lets a team allow, decided against what the team
        // asked for. Refused up front rather than narrowed quietly: a narrowed
        // run spends money for minutes and then fails at the one step it was
        // started for, reporting that a node could not push rather than that
        // this machine never let it.
        var machine = await _configuration.LoadMachineAsync(cancellationToken).ConfigureAwait(false);

        var ceiling = autonomy == "autonomous"
            ? TeamCeiling.Decide(
                team.Rules.Gates.OutwardAllowedWhenAutonomous,
                machine.Value?.Teams.OutwardAllowed)
            : TeamCeiling.Nothing;

        if (ceiling.IsShort)
        {
            return output.Fail(TeamCeiling.Explain(team.Name, ceiling), ExitCode.PolicyViolation);
        }

        if (settings.WorkIn is { Length: > 0 } workIn)
        {
            if (await WorktreeRejectionAsync(_git, project, workIn, cancellationToken).ConfigureAwait(false) is { } wrong)
            {
                return output.Fail(wrong, ExitCode.RepositoryUnavailable);
            }

            // From here on everything this process resolves the project to -
            // the run's own record, the merge gate, each node it launches - is
            // the worktree, at its top, however the path was spelled.
            var top = await _git.FindRepositoryRootAsync(workIn, cancellationToken).ConfigureAwait(false);
            _checkouts?.Use(project.Entry.Slug, top.Value ?? workIn);
            output.WriteLine(TeamStyle.Note($"Working in {workIn}, not the project's own checkout."));
        }

        IReadOnlyList<string>? taskDoneWhen = null;
        string? taskGoal = null;

        if (settings.Task is { Length: > 0 } forTask)
        {
            // A run starting is a moment that decides something, so a
            // prerequisite whose capability is now there closes first.
            if (_offers is not null && !settings.DryRun)
            {
                await _offers.SettleAsync(project, Environment.UserName, cancellationToken).ConfigureAwait(false);
            }

            var listed = await _tasks.ListAsync(project.Entry.Slug, cancellationToken).ConfigureAwait(false);

            if (listed.Failed)
            {
                return output.Fail(listed);
            }

            if (Loadout.Core.Tasks.TaskRuns.Rejection(forTask, project.Entry.Slug, listed.Value!) is { } rejected)
            {
                return output.Fail(rejected, ExitCode.InvalidArguments);
            }

            // The check every launch makes, so this command cannot start a
            // second run on a task the Tasks screen and Studio would point at
            // the first. Read only where the services are there to read it.
            if (_journal is not null && _queues is not null && _ownership is not null)
            {
                var runs = await TaskLaunching.RunsAsync(
                    _journal, _queues, _processes, _ownership, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);

                if (Loadout.Core.Tasks.TaskLaunches.Assess(
                        forTask, project.Entry.Slug, listed.Value!,
                        Loadout.Core.Tasks.TaskLaunches.Besides(TaskLaunching.Following(runs, settings.Follows), settings.WorkIn))
                    is Loadout.Core.Tasks.TaskLaunch.Existing existing)
                {
                    return output.Fail(existing.Offer, ExitCode.AlreadyDone);
                }
            }

            // The task's open follow-ups come with it, in the goal and in what
            // the run is held to, so one run can finish what an idea left.
            if (Loadout.Core.Tasks.TaskRuns.Find(forTask, listed.Value!) is { } found)
            {
                taskDoneWhen = Loadout.Core.Tasks.TaskRuns.DoneWhen(found, listed.Value!);
                taskGoal = Loadout.Core.Tasks.TaskRuns.WithFollowUps(settings.Goal, found, listed.Value!);
            }

            // The same guard a team queue keeps, asked rather than enforced
            // when a person is starting it: they may have decided.
            if (Loadout.Core.Tasks.TaskRuns.Find(forTask, listed.Value!) is { Requires.Count: > 0 } waiting
                && await TeamQueueing.RequiresAsync(_tasks, _configuration, cancellationToken).ConfigureAwait(false) is { } lists
                && Loadout.Core.Tasks.TaskRequires.Said(Loadout.Core.Tasks.TaskRequires.Unmet(waiting, lists), project.Entry.Slug) is { } held
                && !settings.DespiteRequires)
            {
                if (settings.DryRun)
                {
                    output.WriteLine(TeamStyle.Note($"'{waiting.Id}' {held}, so a real run would ask before starting."));
                }
                else if (!settings.AllowsPrompting)
                {
                    return output.Fail(
                        $"'{waiting.Id}' {held}. Nobody is here to agree to starting it anyway, so nothing started. "
                        + "Pass --despite-requires to start it regardless.",
                        ExitCode.InvalidArguments);
                }
                else if (!_console.Confirm($"'{Markup.Escape(waiting.Id)}' {Markup.Escape(held)}. Start it anyway?", defaultValue: false))
                {
                    output.WriteLine("Nothing started.");

                    return CommandOutput.Success();
                }
            }
        }

        // The project's standing criteria. A manifest that cannot be read
        // holds the run to none of them, said rather than silent, because a
        // run that should have been held to "the suite passes" and was not is
        // exactly the thing nobody finds out about.
        var manifest = await _workspace.ReadProjectAsync(project.Entry.Slug, cancellationToken).ConfigureAwait(false);

        if (manifest.Failed)
        {
            output.WriteLine(TeamStyle.Note(
                $"The project's settings could not be read, so this run is held to none of its standing "
                + $"done-when: {manifest.Error}"));
        }

        var request = Requesting(
            project.Entry.Slug, team, specialists, settings, autonomy, ceiling, machine.Value, manifest.Value?.Teams,
            taskDoneWhen, taskGoal);

        if (request.Standing is { } standing && (standing.Applied.Count > 0 || standing.Dropped.Count > 0))
        {
            output.WriteLine(TeamStyle.Note(StandingLine(standing)));
        }

        return await DriveAsync(
            _runner, _console, _reading, _git, _paths, _processes,
            output, settings, request, project, _configuration, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a request that has been worked out, from choosing where its
    /// questions go to saying how it ended.
    /// </summary>
    /// <remarks>
    /// Shared by starting a run and picking one up, which differ only in how
    /// the request is made. Two copies of this would be two places deciding
    /// where a question goes, and the rule here is that there is one.
    /// </remarks>
    internal static async Task<int> DriveAsync(
        ITeamRunner runner,
        IAnsiConsole terminal,
        ReadingProfile reading,
        Loadout.Core.Git.IGitManager git,
        IPlatformPaths paths,
        IProcessInspector processes,
        CommandOutput output,
        GlobalSettings settings,
        TeamRunRequest request,
        Loadout.Models.Projects.ProjectResolution project,
        Loadout.Core.Configuration.IConfigurationService configuration,
        CancellationToken ct)
    {
        // How long a question to the dashboard waits, as this machine has it.
        var wait = TeamWaits.Question((await configuration.LoadMachineAsync(ct).ConfigureAwait(false)).Value?.Teams);

        // Where the run's questions go. A terminal answers its own; a run with
        // nobody at one sends them to the dashboard, if a daemon is serving it.
        // Decided once rather than per question, because two places able to
        // answer one question is a race whose loser leaves a dead prompt.
        ITeamConsole console = settings.AllowsPrompting
            ? new TerminalTeamConsole(terminal, settings, reading)
            : Serving(paths, processes)
                ? new DashboardTeamConsole(TimeProvider.System, line => output.WriteLine(TeamStyle.Note(line)), wait)
                : new TerminalTeamConsole(terminal, settings, reading);

        await SayWhereAsync(git, output, project, ct).ConfigureAwait(false);

        var result = await runner.RunAsync(request, console, ct).ConfigureAwait(false);

        if (result.Failed)
        {
            return output.Fail(result);
        }

        var outcome = result.Value!;

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                run = outcome.RunId,
                outcome.Directory,
                outcome.Ended,
                outcome.Rounds,
                cost = outcome.CostUsd,
                branches = outcome.Branches,
                merged = outcome.Merged,
                final = outcome.FinalReport,
                outcomes = outcome.Directory is null
                    ? null
                    : Outcomes(paths, outcome.RunId).Select(one => new
                    {
                        one.Criterion,
                        one.Reading,
                        one.Verdict,
                        one.Because,
                        one.Source,
                        delivered = one.Delivered.Select(d => new { d.Node, d.Kind, at = d.Ref }),
                        one.Unfound,
                    }),
                plan = outcome.LeadPlan is { } plan ? new { plan.Executable, plan.Arguments, plan.WorkingDirectory } : null,
                outcome.Warnings,
            });

            return CommandOutput.Success();
        }

        if (outcome.LeadPlan is { } lead)
        {
            output.WriteLine($"[bold]Dry run:[/] the lead would be started as");
            output.WriteLine($"  {Markup.Escape(lead.Executable)} {Markup.Escape(string.Join(' ', lead.Arguments))}");
            output.WriteLine($"  in {Markup.Escape(lead.WorkingDirectory)}");
        }
        else
        {
            output.WriteBlankLine();
            output.WriteLine($"[bold]Run {Markup.Escape(outcome.RunId)}[/] ended: {Markup.Escape(outcome.Ended)}");
            output.WriteLine($"  {outcome.Rounds} round(s), ${outcome.CostUsd:0.00}");

            if (outcome.FinalReport is { } final)
            {
                output.WriteBlankLine();
                output.WriteLine($"[bold]The lead's report[/]  [dim]{Markup.Escape(final.Status.ToString().ToLowerInvariant())}[/]");

                // Trimmed here rather than refused when it was written. The
                // schema used to hold a summary to this length and refuse the
                // whole report over it, which cost the run a rewrite for
                // something that only ever mattered to a screen. Every word is
                // still in the report file, and this says so.
                output.WriteLine(final.Summary.Length > ReportSchema.SummaryShown
                    ? $"  {Markup.Escape(final.Summary[..ReportSchema.SummaryShown])}[dim]... "
                        + "(the rest is in final-report.json)[/]"
                    : $"  {Markup.Escape(final.Summary)}");

                foreach (var deliverable in final.Deliverables)
                {
                    output.WriteLine($"  {Markup.Escape(deliverable.Kind.ToString().ToLowerInvariant())}: {Markup.Escape(deliverable.Ref)}");
                }

                if (final.Questions is { Count: > 0 } questions)
                {
                    foreach (var question in questions)
                    {
                        output.WriteLine($"  [yellow]?[/] {Markup.Escape(question.Question)} [dim](recommended: {Markup.Escape(question.Recommendation)})[/]");
                    }
                }
            }

            // What became of each criterion, the same lines 'team status'
            // shows, read back from what the run wrote down.
            if (Outcomes(paths, outcome.RunId) is { Count: > 0 } outcomes)
            {
                output.WriteBlankLine();

                foreach (var line in TeamStyle.Outcomes(outcomes))
                {
                    output.WriteLine(line);
                }
            }

            if (outcome.Branches is { Count: > 0 } branches)
            {
                output.WriteBlankLine();
                output.WriteLine("[bold]Branches[/]");

                foreach (var (node, branch) in branches)
                {
                    var taken = outcome.Merged?.Contains(branch) == true;

                    output.WriteLine(
                        $"  {Markup.Escape(branch)}  [dim]{Markup.Escape(node)}[/]"
                        + (taken ? "  [green]merged[/]" : "  [dim]not merged[/]"));
                }
            }

            if (outcome.Directory is { } directory)
            {
                output.WriteLine($"  [dim]journal: {Markup.Escape(Path.Combine(directory, "journal.jsonl"))}[/]");
            }
        }

        foreach (var warning in outcome.Warnings)
        {
            output.WriteLine($"[yellow]{Markup.Escape(warning)}[/]");
        }

        return CommandOutput.Success();
    }

    /// <summary>
    /// What became of each of a finished run's criteria, or none where its
    /// record cannot be read. A summary is worth having and never worth
    /// failing a run over that has already ended.
    /// </summary>
    internal static IReadOnlyList<CriterionOutcome> Outcomes(IPlatformPaths paths, string runId)
    {
        var journal = new RunJournal(paths);
        var events = journal.Read(runId);

        if (events.Failed)
        {
            return [];
        }

        var directory = journal.DirectoryOf(runId);

        return CriterionOutcomes.Of(
            RunJournal.Fold(runId, directory, events.Value!), RunLeftBehind.In(directory, events.Value!));
    }

    /// <summary>
    /// Whether a daemon is actually serving a dashboard right now.
    /// </summary>
    /// <remarks>
    /// The note alone is not enough: identifiers are reused, and a machine that
    /// restarted leaves one behind that looks exactly like a daemon. Asking
    /// whether that process is still the one that wrote it is the difference
    /// between sending a question somewhere and sending it nowhere.
    /// </remarks>
    internal static bool Serving(IPlatformPaths paths, IProcessInspector processes) =>
        Loadout.Core.Teams.Daemon.DaemonNote.Live(paths, processes) is not null;

    /// <summary>
    /// Says which tree the run will work on, before it spends anything.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A run works on the project's registered path, which is not necessarily
    /// where somebody typed the command. The first real run of this feature was
    /// started from one worktree and worked on another, on a different branch,
    /// and neither the person nor the run said so - it cost a lead, a planner,
    /// an implementer, a reviewer and a verifier before anybody noticed the
    /// work had landed somewhere else.
    /// </para>
    /// <para>
    /// The branch is the part that matters. A path somebody half-recognises
    /// reads as right; a branch name they are not on reads as wrong at a
    /// glance, which is the whole point of saying it before rather than after.
    /// </para>
    /// <para>
    /// Best-effort: a repository that cannot be read still runs. This is a
    /// courtesy before an expensive thing, not a gate.
    /// </para>
    /// </remarks>
    private static async Task SayWhereAsync(
        Loadout.Core.Git.IGitManager git,
        CommandOutput output,
        Loadout.Models.Projects.ProjectResolution project,
        CancellationToken ct)
    {
        if (output.IsJson || project.LocalPath is not { Length: > 0 } path)
        {
            return;
        }

        var state = await git.GetStateAsync(path, ct).ConfigureAwait(false);

        var branch = state.Succeeded && state.Value?.Branch is { Length: > 0 } named
            ? $" on [bold]{Markup.Escape(named)}[/]"
            : string.Empty;

        output.WriteLine(
            $"[dim]Working on[/] {Markup.Escape(project.Entry.Slug)} "
            + $"[dim]at[/] {Markup.Escape(path)}{branch}");

        // Only when it is not where they are. Said every time it would be
        // noise, and noise is what somebody skims past on the run that
        // mattered.
        var here = Invocation.CurrentDirectory;

        if (Elsewhere(here, path))
        {
            output.WriteLine($"[dim]You are in[/] {Markup.Escape(here)}[dim], which is not where this will run.[/]");
        }
    }

    /// <summary>
    /// Whether the run will happen somewhere other than where the person is.
    /// </summary>
    /// <remarks>
    /// Compared as full paths with any trailing separator removed, because
    /// <c>D:\git\x</c> and <c>D:\git\x\</c> are the same place and saying they
    /// are not would put this warning on every run, which is how a warning
    /// stops being read. Case-insensitively on Windows only, where the file
    /// system is: two paths differing in case are one directory there and two
    /// directories elsewhere.
    /// </remarks>
    internal static bool Elsewhere(string here, string there) =>
        !string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(here)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(there)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>The person at the terminal, as the run sees them.</summary>
    private sealed class TerminalTeamConsole : ITeamConsole
    {
        private const string Stop = "Stop the run";

        private readonly IAnsiConsole _console;
        private readonly GlobalSettings _settings;

        private readonly ReadingProfile _reading;

        public TerminalTeamConsole(IAnsiConsole console, GlobalSettings settings, ReadingProfile reading)
        {
            _console = console;
            _settings = settings;
            _reading = reading;
        }

        /// <summary>
        /// Whether anybody is there. The same answer every other prompt in the
        /// launcher uses, so a run asks exactly where a command would.
        /// </summary>
        public bool CanAsk => _settings.AllowsPrompting;

        public Task<bool> ConfirmAsync(string what, CancellationToken ct = default)
        {
            if (!_settings.AllowsPrompting)
            {
                return Task.FromResult(false);
            }

            return Task.FromResult(_console.Confirm($"[yellow]{Markup.Escape(what)}?[/]", defaultValue: true));
        }

        /// <summary>
        /// The agent's own three answers to a permission: yes, yes and don't
        /// ask again, and no with room to say what to do instead.
        /// </summary>
        public Task<AskAnswer> PermitAsync(PendingAsk ask, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(ask);

            if (!_settings.AllowsPrompting)
            {
                return Task.FromResult(new AskAnswer(false, NodePermissions.Told(false, null), Chosen: "no"));
            }

            // The title is markup on an arrow-key menu and plain text on a
            // numbered one, so it is the one thing here left unescaped and
            // uncoloured: a command with a bracket in it would otherwise be
            // read as a style on one path and printed doubled on the other.
            var asking = AskWording.View(ask)?.Text ?? ask.Asking;
            var chosen = _reading.Ask(_console, asking.Replace("[", "(").Replace("]", ")"), ask.Choices, option => option);

            var allowed = !string.Equals(chosen, "no", StringComparison.OrdinalIgnoreCase);

            // "No, and tell it what to do differently." Optional: an empty
            // line is a plain no.
            var words = allowed
                ? null
                : _console.Prompt(
                    new TextPrompt<string>("[yellow]What should it do instead?[/] [grey](Enter for nothing)[/]")
                        .AllowEmpty());

            return Task.FromResult(new AskAnswer(allowed, NodePermissions.Told(allowed, words), Chosen: chosen));
        }

        public Task<string?> DecideAsync(ReportQuestion question, CancellationToken ct = default)
        {
            if (!_settings.AllowsPrompting)
            {
                _console.MarkupLine(
                    $"[yellow]The lead asked: {Markup.Escape(question.Question)} Nobody can answer here, so the run stops.[/]");

                return Task.FromResult<string?>(null);
            }

            var chosen = _reading.Ask(
                _console,
                $"{question.Question} (the lead recommends: {question.Recommendation})",
                [.. question.Options, TeamRunner.ThinkAgain, Stop],
                option => option);

            return Task.FromResult(chosen == Stop ? null : chosen);
        }

        public void Note(string line) => _console.MarkupLine(TeamStyle.Note(line));
    }
}
