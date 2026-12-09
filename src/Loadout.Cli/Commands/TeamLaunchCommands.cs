using System.ComponentModel;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Configuration;
using Loadout.Core.Instructions;
using Loadout.Core.Projects;
using Loadout.Core.Tasks;
using Loadout.Core.Teams;
using Loadout.Core.Teams.Daemon;
using Loadout.Core.Workspace;
using Loadout.Models;
using Loadout.Models.Tasks;
using Loadout.Models.Teams;
using Loadout.Platform.Abstractions;
using Loadout.Tui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Loadout.Cli.Commands;

/// <summary>
/// Starts a team on tasks from wherever they are picked: one now, in the
/// background, or several queued in the order picked and started one after
/// another.
/// </summary>
/// <remarks>
/// <para>
/// What the terminal's Tasks screen and Studio's task views type, so a launch
/// from either is this command and nothing else. Each task is first put to
/// <see cref="TaskLaunches.Assess"/>, which every place a task is launched
/// from shares.
/// </para>
/// <para>
/// One task runs beside the queue, in a worktree and branch of its own, so
/// the project's checkout is never touched and a batch already going does not
/// hold it up. Several go to the front of the team's queue as a batch the
/// daemon starts now, one at a time, until it has started them all or
/// somebody stops it. Either way the daemon is started if it is not running,
/// because it is what looks after a run nobody is watching.
/// </para>
/// </remarks>
[Description("Start a team on a task now, in the background in a worktree and branch of its own; or on several, queued in the order given and started one after another. Starts the team daemon if it is not running.")]
[CommandMeta(CommandCategory.Start,
    Intent = "team launch run task tasks background worktree batch queue start now tasks screen",
    Mutates = true,
    Example = "loadout team launch --task website/fix-login")]
public sealed class TeamLaunchCommand : AsyncCommand<TeamLaunchCommand.Settings>
{
    private readonly IQueueService _queues;
    private readonly ITaskService _tasks;
    private readonly IProjectService _projects;
    private readonly ITeamCatalogue _teams;
    private readonly ISpecialistLibrary _library;
    private readonly IWorkspaceManager _workspace;
    private readonly IConfigurationService _configuration;
    private readonly IRunJournal _journal;
    private readonly IRunOwnership _ownership;
    private readonly IProcessInspector _processes;
    private readonly IProcessLauncher _launcher;
    private readonly IPlatformPaths _paths;
    private readonly TeamQueueDriver _driver;
    private readonly TimeProvider _time;
    private readonly IAnsiConsole _console;

    public TeamLaunchCommand(
        IQueueService queues,
        ITaskService tasks,
        IProjectService projects,
        ITeamCatalogue teams,
        ISpecialistLibrary library,
        IWorkspaceManager workspace,
        IConfigurationService configuration,
        IRunJournal journal,
        IRunOwnership ownership,
        IProcessInspector processes,
        IProcessLauncher launcher,
        IPlatformPaths paths,
        TeamQueueDriver driver,
        TimeProvider time,
        IAnsiConsole console)
    {
        _queues = queues;
        _tasks = tasks;
        _projects = projects;
        _teams = teams;
        _library = library;
        _workspace = workspace;
        _configuration = configuration;
        _journal = journal;
        _ownership = ownership;
        _processes = processes;
        _launcher = launcher;
        _paths = paths;
        _driver = driver;
        _time = time;
        _console = console;
    }

    public sealed class Settings : TeamSettings
    {
        [CommandArgument(0, "[TEAM]")]
        [Description("The team to start. Defaults to this machine's team-for-tasks setting, else iterating-project.")]
        public string? Team { get; init; }

        [CommandOption("--task <TASK>")]
        [Description("A task to start, as project/id, or its id alone with --project. Give it once for each; several are queued in the order given.")]
        public string[] Tasks { get; init; } = [];

        [CommandOption("--by <WHO>")]
        [Description("Who is starting it. Defaults to this machine's user.")]
        public string? By { get; init; }

        public override ValidationResult Validate()
        {
            if (Tasks.Length == 0)
            {
                return ValidationResult.Error("Give at least one --task, as project/id.");
            }

            if (Project is not { Length: > 0 } && Tasks.FirstOrDefault(one => TeamQueueRunNowCommand.Split(one) is null) is { } bare)
            {
                return ValidationResult.Error($"'{bare}' names no project: give it as project/id, or pass --project.");
            }

            return base.Validate();
        }
    }

    /// <summary>One task as given, and what launching it would do.</summary>
    private sealed record Judged(string Project, string Id, TaskLaunch Launch);

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        var name = settings.Team is { Length: > 0 } given
            ? given.Trim()
            : (await _configuration.LoadMachineAsync(cancellationToken).ConfigureAwait(false)).Value?.Teams.ForTasks is { Length: > 0 } named
                ? named.Trim()
                : DashboardTasks.DefaultTeam;

        var (team, refused) = await TeamQueueing
            .TeamAsync(_teams, _library, _workspace, _projects, settings, name, cancellationToken)
            .ConfigureAwait(false);

        if (team is null)
        {
            return output.Fail(refused!, ExitCode.ProjectNotFound);
        }

        var lists = new Dictionary<string, IReadOnlyList<TaskItem>?>(StringComparer.OrdinalIgnoreCase);
        var runs = await TaskLaunching.RunsAsync(_journal, _queues, _processes, _ownership, _time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        var judged = new List<Judged>();

        foreach (var one in settings.Tasks)
        {
            var (project, id) = TeamQueueRunNowCommand.Split(one) ?? (settings.Project!.Trim(), one.Trim());
            var resolved = await _projects.ResolveAsync(project, cancellationToken).ConfigureAwait(false);

            if (resolved.Failed)
            {
                return output.Fail(resolved);
            }

            var slug = resolved.Value!.Entry.Slug;

            if (!lists.ContainsKey(slug))
            {
                var listed = await _tasks.ListAsync(slug, cancellationToken).ConfigureAwait(false);

                if (listed.Failed)
                {
                    return output.Fail(listed);
                }

                lists[slug] = listed.Value;
            }

            judged.Add(new Judged(slug, id, TaskLaunches.Assess(id, slug, lists[slug]!, runs)));
        }

        var by = settings.By is { Length: > 0 } who ? who : Environment.UserName;

        return judged.Count == 1
            ? await OneAsync(output, settings, team, judged[0], by, cancellationToken).ConfigureAwait(false)
            : await BatchAsync(output, settings, team, judged, lists, by, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One task: started beside the queue, or pointed at the run already on it.</summary>
    private async Task<int> OneAsync(CommandOutput output, Settings settings, string team, Judged one, string by, CancellationToken ct)
    {
        switch (one.Launch)
        {
            case TaskLaunch.Refused refused:
                return output.Fail(refused.Reason, ExitCode.InvalidArguments);

            case TaskLaunch.Existing existing:
                if (output.IsJson)
                {
                    output.WriteJson(new { team, launched = false, existing = Json(existing) });
                }
                else
                {
                    output.WriteLine(Markup.Escape(existing.Offer));
                }

                return (int)ExitCode.AlreadyDone;
        }

        var allowed = (TaskLaunch.Allowed)one.Launch;

        foreach (var warning in allowed.Warnings.Where(_ => !output.IsJson))
        {
            output.WriteLine($"[yellow]![/] {Markup.Escape(warning)}");
        }

        if (settings.DryRun)
        {
            return Said(output, new { team, launched = false, dryRun = true, task = allowed.Task.Id, project = one.Project, warnings = allowed.Warnings },
                $"[dim]Dry run: nothing was started.[/] '{Markup.Escape(allowed.Task.Id)}' on {Markup.Escape(one.Project)} would start on "
                + $"{Markup.Escape(team)} in the background, in a worktree and branch of its own.");
        }

        var daemon = await new DaemonStarter(_paths, _processes, _launcher, _time).EnsureAsync(ct).ConfigureAwait(false);

        if (daemon is { Started: false, Error: { } cannot })
        {
            return output.Fail($"Nothing was started: {cannot}", ExitCode.GeneralFailure);
        }

        var started = await _driver.StartAlongsideAsync(
            team,
            new QueueItem { Task = allowed.Task.Id, Project = one.Project, AddedBy = by, AddedUtc = _time.GetUtcNow() },
            by,
            ct).ConfigureAwait(false);

        if (started.Failed)
        {
            return output.Fail(started);
        }

        var run = started.Value!;

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                team,
                launched = true,
                task = run.Task,
                project = run.Project,
                branch = run.Branch,
                worktree = run.Worktree,
                warnings = allowed.Warnings,
                daemonStarted = daemon.Started,
                daemonProblem = daemon.Error,
                follow = Follow(team),
            });

            return CommandOutput.Success();
        }

        Daemon(output, daemon);
        output.WriteLine(
            $"Started '{Markup.Escape(run.Task)}' on {Markup.Escape(team)} in the background, on branch "
            + $"[bold]{Markup.Escape(run.Branch)}[/] in a worktree of its own. Your checkout is untouched. "
            + "When it ends, its worktree is put away and the branch is kept.");

        // On a line of its own, so the command can be copied whole.
        output.WriteLine($"[dim]Follow it with:[/] {Markup.Escape(Follow(team))}");

        return CommandOutput.Success();
    }

    /// <summary>
    /// Several tasks: the ones that can start cleanly queued in the order
    /// given, and a batch the daemon starts now; the rest left out with why.
    /// </summary>
    private async Task<int> BatchAsync(
        CommandOutput output,
        Settings settings,
        string team,
        IReadOnlyList<Judged> judged,
        Dictionary<string, IReadOnlyList<TaskItem>?> lists,
        string by,
        CancellationToken ct)
    {
        var left = judged
            .Where(one => one.Launch.LeftOut is not null)
            .Select(one => new
            {
                task = one.Id,
                project = one.Project,
                reason = one.Launch.LeftOut!,
                run = one.Launch is TaskLaunch.Existing existing && existing.Run.RunId.Length > 0 ? existing.Run.RunId : null,
            })
            .ToList();

        var going = judged
            .Where(one => one.Launch is TaskLaunch.Allowed { Warnings.Count: 0 })
            .Select(one => new QueueItem
            {
                Task = ((TaskLaunch.Allowed)one.Launch).Task.Id,
                Project = one.Project,
                AddedBy = by,
                AddedUtc = _time.GetUtcNow(),
            })
            .ToList();

        if (!output.IsJson)
        {
            foreach (var one in left)
            {
                output.WriteLine($"[yellow]Left out[/] '{Markup.Escape(one.task)}' on {Markup.Escape(one.project)}: {Markup.Escape(one.reason)}");
            }
        }

        if (going.Count == 0)
        {
            if (output.IsJson)
            {
                output.WriteJson(new { team, queued = Array.Empty<object>(), leftOut = left, started = (object?)null });
            }

            return output.Fail("None of those tasks can start, so nothing was queued.", ExitCode.InvalidArguments);
        }

        var keys = going.Select(TeamQueueDriver.Key).ToList();

        if (settings.DryRun)
        {
            return Said(output, new { team, dryRun = true, queued = keys, leftOut = left },
                $"[dim]Dry run: nothing was queued or started.[/] {going.Count} task(s) would go to the front of "
                + $"{Markup.Escape(QueueSettling.Whose(team))} queue and start one after another: {Markup.Escape(string.Join(", ", keys))}");
        }

        var daemon = await new DaemonStarter(_paths, _processes, _launcher, _time).EnsureAsync(ct).ConfigureAwait(false);

        if (daemon is { Started: false, Error: { } cannot })
        {
            return output.Fail($"Nothing was queued: {cannot}", ExitCode.GeneralFailure);
        }

        IReadOnlyList<TaskItem>? TasksOf(string project) => lists.TryGetValue(project, out var list) ? list : null;

        var opened = _time.GetUtcNow();

        var queued = await _queues.UpdateAsync(
            team,
            queue =>
            {
                // A batch already going is added to, after what it still has
                // to start, rather than jumped: it was asked for first.
                var earlier = queue.Drain is { } drain
                    ? queue.Items.Where(item => drain.Tasks.Contains(TeamQueueDriver.Key(item), StringComparer.OrdinalIgnoreCase)).ToList()
                    : [];

                if (QueueBatch.ToFront(queue, [.. earlier, .. going], TasksOf) is { } no)
                {
                    return no;
                }

                queue.Drain ??= new QueueDrain { By = by, StartedUtc = opened };
                queue.Drain.Tasks.AddRange(keys.Where(key => !queue.Drain.Tasks.Contains(key, StringComparer.OrdinalIgnoreCase)));

                return null;
            },
            ct).ConfigureAwait(false);

        if (queued.Failed)
        {
            return output.Fail(queued);
        }

        var held = DaemonControl.Paused(_paths);

        await _driver.DrainAsync(team, firing: !held, ct).ConfigureAwait(false);

        var now = await _queues.LoadAsync(team, ct).ConfigureAwait(false);
        var first = now.Value?.Runs.LastOrDefault(run => !run.Alongside && run.StartedUtc >= opened
            && keys.Contains(TeamQueueDriver.Key(run.Project, run.Task), StringComparer.OrdinalIgnoreCase));
        var waiting = now.Value?.Drain?.Waiting is { Length: > 0 } why ? why : null;

        if (output.IsJson)
        {
            output.WriteJson(new
            {
                team,
                queued = keys,
                leftOut = left,
                started = first is null ? null : new { task = first.Task, project = first.Project, branch = first.Branch },
                waiting,
                held,
                daemonStarted = daemon.Started,
                daemonProblem = daemon.Error,
                stop = TeamQueueListCommand.StopCommand(team),
                follow = Follow(team),
            });

            return CommandOutput.Success();
        }

        Daemon(output, daemon);
        output.WriteLine(
            $"Queued {going.Count} task(s) at the front of {Markup.Escape(QueueSettling.Whose(team))} queue, in the order given. "
            + "They start one after another, each in a worktree and branch of its own.");

        if (first is not null)
        {
            output.WriteLine($"Started '{Markup.Escape(first.Task)}' first, on branch [bold]{Markup.Escape(first.Branch)}[/].");
        }
        else if (held)
        {
            output.WriteLine("[yellow]The daemon's schedules are held, so nothing starts until they are resumed:[/] loadout daemon resume");
        }
        else if (waiting is not null)
        {
            output.WriteLine($"[yellow]Waiting:[/] {Markup.Escape(waiting)}");
        }
        else
        {
            output.WriteLine("The first starts once the run the queue has going ends.");
        }

        // Each command on a line of its own, so it can be copied whole.
        output.WriteLine($"[dim]Follow them with:[/] {Markup.Escape(Follow(team))}");
        output.WriteLine($"[dim]Stop after the run going with:[/] {Markup.Escape(TeamQueueListCommand.StopCommand(team))}");

        return CommandOutput.Success();
    }

    /// <summary>Where a run launched from here is followed.</summary>
    internal static string Follow(string team) => $"loadout team queue list {team}";

    private static object Json(TaskLaunch.Existing existing) => new
    {
        run = existing.Run.RunId.Length > 0 ? existing.Run.RunId : null,
        project = existing.Run.Project,
        task = existing.Run.Task,
        blocked = existing.Run.Blocked,
        branch = existing.Run.Branch,
        offer = existing.Offer,
    };

    private static void Daemon(CommandOutput output, DaemonStarter.Outcome daemon)
    {
        if (daemon.Started)
        {
            output.WriteLine("[dim]Started the team daemon in the background to look after it. 'loadout daemon stop' stops it.[/]");
        }

        if (daemon.Error is { } problem)
        {
            output.WriteLine($"[yellow]![/] {Markup.Escape(problem)}");
        }
    }

    private static int Said(CommandOutput output, object json, string line)
    {
        if (output.IsJson)
        {
            output.WriteJson(json);
        }
        else
        {
            output.WriteLine(line);
        }

        return CommandOutput.Success();
    }
}

/// <summary>Stops a batch started by hand, after the run it has going.</summary>
[Description("Stop a batch of tasks started by hand on a team's queue. The run going finishes; the tasks not yet started stay queued for the queue's window.")]
[CommandMeta(CommandCategory.Start, Intent = "team queue stop batch drain halt after current", Mutates = true)]
public sealed class TeamQueueStopCommand : AsyncCommand<TeamQueueSettings>
{
    private readonly IQueueService _queues;
    private readonly IProjectService _projects;
    private readonly ITeamCatalogue _teams;
    private readonly ISpecialistLibrary _library;
    private readonly IWorkspaceManager _workspace;
    private readonly IAnsiConsole _console;

    public TeamQueueStopCommand(
        IQueueService queues,
        IProjectService projects,
        ITeamCatalogue teams,
        ISpecialistLibrary library,
        IWorkspaceManager workspace,
        IAnsiConsole console)
    {
        _queues = queues;
        _projects = projects;
        _teams = teams;
        _library = library;
        _workspace = workspace;
        _console = console;
    }

    /// <inheritdoc />
    public override async Task<int> ExecuteAsync(CommandContext context, TeamQueueSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        var (team, refused) = await TeamQueueing
            .TeamAsync(_teams, _library, _workspace, _projects, settings, cancellationToken)
            .ConfigureAwait(false);

        if (team is null)
        {
            return output.Fail(refused!, ExitCode.ProjectNotFound);
        }

        var loaded = await _queues.LoadAsync(team, cancellationToken).ConfigureAwait(false);

        if (loaded.Failed)
        {
            return output.Fail(loaded);
        }

        if (loaded.Value!.Drain is not { } drain)
        {
            if (output.IsJson)
            {
                output.WriteJson(new { team, stopped = false, left = 0 });
            }
            else
            {
                output.WriteLine($"{Markup.Escape(QueueSettling.Whose(team))} queue has no batch going, so there is nothing to stop.");
            }

            return CommandOutput.Success();
        }

        var left = TeamQueueListCommand.Left(loaded.Value, drain);

        if (settings.DryRun)
        {
            output.WriteLine($"[dim]Dry run: nothing was stopped.[/] The batch would stop after the run going, leaving {left} task(s) queued.");

            return CommandOutput.Success();
        }

        var saved = await _queues.UpdateAsync(team, queue =>
        {
            queue.Drain = null;

            return null;
        }, cancellationToken).ConfigureAwait(false);

        if (saved.Failed)
        {
            return output.Fail(saved);
        }

        if (output.IsJson)
        {
            output.WriteJson(new { team, stopped = true, left });

            return CommandOutput.Success();
        }

        output.WriteLine(
            $"Stopped the batch on {Markup.Escape(QueueSettling.Whose(team))} queue. The run going finishes; "
            + $"the {left} task(s) not yet started stay queued for the queue's window.");

        return CommandOutput.Success();
    }
}
