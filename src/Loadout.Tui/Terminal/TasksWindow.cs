using Loadout.Core.Tasks;
using Loadout.Models.Tasks;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Loadout.Tui.Terminal;

/// <summary>A task somebody chose to start, and whether they wanted the launch sheet first.</summary>
internal sealed record TaskStart(TaskItem Task, bool WithOptions);

/// <summary>Tasks somebody asked a team to run, in the order marked, and whether they wanted to pick the team.</summary>
internal sealed record TaskTeam(IReadOnlyList<TaskItem> Tasks, bool ChooseTeam);

/// <summary>
/// A project's tasks, filtered and sorted with the shared query, with a key to
/// start a session on one.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is started from here. Like the ideas screen, it closes with what
/// was asked for and the launcher runs it as the launch command, so a start
/// from this screen is the one a terminal types.
/// </para>
/// <para>
/// The keys are bound on the list, never on Activate or Accept, which a click
/// raises: clicking a row chooses it, and must not start a session.
/// </para>
/// <para>
/// 't' asks a team to run the task under the cursor, or every task marked
/// with 'm', in the order they were marked; 'T' does the same after asking
/// which team. Either closes with what was asked, and the launcher types
/// <c>team launch</c> for it, as Studio's Run a team does.
/// </para>
/// </remarks>
internal sealed class TasksWindow : Window
{
    /// <summary>The orders 's' moves through, the default first.</summary>
    internal static readonly string[] Sorts = ["", "-updated", "id", "title"];

    private readonly IApplication _application;

    /// <summary>The list, for the launcher to read the query back from and tests to drive.</summary>
    internal FilterableListView<TaskItem> Tasks { get; }

    /// <summary>What to start once the screen has closed, or null when nothing was asked for.</summary>
    internal TaskStart? Chosen { get; private set; }

    /// <summary>What a team was asked to run once the screen has closed, or null when nothing was.</summary>
    internal TaskTeam? Team { get; private set; }

    /// <summary>The tasks marked for a team, by id, in the order they were marked.</summary>
    internal IReadOnlyList<string> Marked => _marked;

    private readonly List<string> _marked = [];

    private readonly string? _project;
    private readonly IReadOnlyList<ExistingRun> _going;

    /// <summary>Every task the screen was given, so a marked one filtered out of sight is still run.</summary>
    private readonly IReadOnlyList<TaskItem> _all;

    /// <param name="where">Whose tasks these are, for the title.</param>
    /// <param name="tasks">Every task on the list, done and dropped included: the query decides.</param>
    /// <param name="query">The query it opens with: the saved one, or the default.</param>
    /// <param name="application">The running toolkit.</param>
    /// <param name="time">The clock ages are measured against.</param>
    /// <param name="activity">What was started on each task, for sorting and filtering on runs and launches.</param>
    /// <param name="project">The project's slug, for filtering on project.</param>
    /// <param name="going">Runs going, starting or waiting for you, for each row to say which is on its task.</param>
    internal TasksWindow(string where, IReadOnlyList<TaskItem> tasks, string query, IApplication application, TimeProvider? time = null, TaskActivity? activity = null, string? project = null, IReadOnlyList<ExistingRun>? going = null)
    {
        _project = project;
        _going = going ?? [];
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(application);

        _application = application;

        Title = $"Tasks - {where}";
        BorderStyle = LauncherTheme.Lines;

        var frame = new FrameView
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(1),
            Title = "Filter with / (state:open sort:-updated)",
            BorderStyle = LauncherTheme.Inner,
        };

        Tasks = new FilterableListView<TaskItem>(TaskFields.For(activity ?? TaskActivity.None, project), Row, query, time)
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
        };
        frame.Add(Tasks);

        var footer = new KeyLine(
        [
            ("Enter", "start"),
            ("o", "start with options"),
            ("m", "mark"),
            ("t", "run a team"),
            ("T", "choose the team"),
            ("/", "filter"),
            ("s", "sort"),
            ("a", "all"),
            ("r", "reset"),
            ("Esc", "close"),
        ])
        {
            X = 1,
            Y = Pos.AnchorEnd(1),
        };

        Add(frame, footer);

        this.Bind(Key.Esc, Command.Quit);
        AddCommand(Command.Quit, () => { _application.RequestStop(this); return true; });

        var list = Tasks.List;
        list.OnKey(Key.Enter, Command.Open, () => Start(withOptions: false));
        list.OnKey(Key.O, Command.Edit, () => Start(withOptions: true));
        list.OnKey(Key.S, Command.Save, () => { Tasks.SortBy(NextSort(Tasks.Sort)); return true; });
        list.OnKey(Key.A, Command.Copy, () => { Tasks.Apply(string.Empty); return true; });
        list.OnKey(Key.R, Command.Undo, () => { Tasks.Apply(TaskFields.DefaultQuery); return true; });
        list.OnKey(Key.M, Command.Redo, Mark);
        list.OnKey(Key.T, Command.Replace, () => Run(chooseTeam: false));
        list.OnKey(Key.T.WithShift, Command.SaveAs, () => Run(chooseTeam: true));

        _all = tasks;
        Tasks.SetItems(tasks);
        list.SetFocus();
    }

    /// <summary>The order after this one in <see cref="Sorts"/>, round to the default.</summary>
    internal static string NextSort(string sort)
    {
        var at = Array.IndexOf(Sorts, sort);

        return Sorts[(at + 1) % Sorts.Length];
    }

    /// <summary>Closes with the task to start. A dropped task, which the launch refuses, does nothing.</summary>
    private bool Start(bool withOptions)
    {
        if (Tasks.Selected is { State: not TaskState.Dropped } task)
        {
            Chosen = new TaskStart(task, withOptions);
            _application.RequestStop(this);
        }

        return true;
    }

    /// <summary>Marks the task under the cursor for a team, or takes the mark off.</summary>
    private bool Mark()
    {
        if (Tasks.Selected is { } task && _marked.RemoveAll(id => id == task.Id) == 0)
        {
            _marked.Add(task.Id);
        }

        Tasks.Apply(Tasks.Query);

        return true;
    }

    /// <summary>
    /// Closes with the tasks a team is to run: those marked, in order, or the
    /// one under the cursor. Which can start is the command's to say, so a
    /// finished task is passed on and refused there, in its words.
    /// </summary>
    private bool Run(bool chooseTeam)
    {
        IReadOnlyList<TaskItem> tasks = _marked.Count > 0
            ? [.. _marked.Select(id => _all.FirstOrDefault(task => task.Id == id)).OfType<TaskItem>()]
            : Tasks.Selected is { } selected ? [selected] : [];

        if (tasks.Count > 0)
        {
            Team = new TaskTeam(tasks, chooseTeam);
            _application.RequestStop(this);
        }

        return true;
    }

    private string Row(TaskItem task) =>
        $"{(_marked.IndexOf(task.Id) is >= 0 and var at ? $"[{at + 1}]" : string.Empty),-4} "
        + $"{Shorten(task.Id, 26),-26} {task.State.ToString().ToLowerInvariant(),-8} "
        + $"{task.DeclaredUtc:yyyy-MM-dd}  {task.Title}"
        + (_project is not null && TaskLaunches.On(_going, _project, task.Id) is { } run
            ? $"  ({TaskLaunches.Said(run)})"
            : string.Empty);

    /// <summary>Three dots rather than the one character, for profiles that ask for ASCII only.</summary>
    private static string Shorten(string text, int width) =>
        text.Length <= width ? text : text[..Math.Max(1, width - 3)] + "...";
}
