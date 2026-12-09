using System.Drawing;
using FluentAssertions;
using Loadout.Core.Tasks;
using Loadout.Models.Tasks;
using Loadout.Tui.Terminal;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;

namespace Loadout.Tests.Integration;

/// <summary>
/// The tasks screen: the shared query over the list, and the keys that start
/// a session on a task, at once or through the launch sheet.
/// </summary>
public sealed class TasksWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 19, 12, 0, 0, TimeSpan.Zero);

    private static readonly TaskItem[] Recorded =
    [
        Task("b-login", TaskState.Open, "Fix the login page", 1),
        Task("a-release", TaskState.Doing, "Ship the release", 3),
        Task("c-done", TaskState.Done, "Login copy", 20),
        Task("d-dropped", TaskState.Dropped, "Old idea", 40),
    ];

    [Fact]
    public void It_opens_with_the_query_it_was_given_and_says_how_much_that_hides()
    {
        var (window, app) = Open(TaskFields.DefaultQuery);

        using (app)
        using (window)
        {
            Ids(window).Should().Equal("b-login", "a-release");
            Status(window).Should().Contain("-state:done,dropped").And.Contain("showing 2 of 4");
        }
    }

    [Fact]
    public void A_saved_query_is_what_it_opens_with()
    {
        var (window, app) = Open("login");

        using (app)
        using (window)
        {
            Ids(window).Should().Equal("b-login", "c-done");
        }
    }

    [Fact]
    public void Enter_starts_the_task_and_o_asks_the_sheet_first()
    {
        foreach (var (key, options) in new[] { (Key.Enter, false), (Key.O, true) })
        {
            var (window, app) = Open(TaskFields.DefaultQuery);

            using (app)
            using (window)
            {
                List(window).SelectedItem = 1;
                List(window).NewKeyDownEvent(key);

                window.Chosen.Should().Be(new TaskStart(Recorded[1], options));
            }
        }
    }

    [Fact]
    public void T_asks_a_team_to_run_the_task_and_shift_T_asks_which_team_first()
    {
        foreach (var (key, choose) in new[] { (Key.T, false), (Key.T.WithShift, true) })
        {
            var (window, app) = Open(TaskFields.DefaultQuery);

            using (app)
            using (window)
            {
                List(window).SelectedItem = 1;
                List(window).NewKeyDownEvent(key);

                window.Team.Should().NotBeNull($"{key} asks a team");
                window.Team!.Tasks.Should().Equal(Recorded[1]);
                window.Team.ChooseTeam.Should().Be(choose);
                window.Chosen.Should().BeNull("a team was asked, not a session started");
            }
        }
    }

    [Fact]
    public void Tasks_marked_with_m_are_run_by_a_team_in_the_order_marked_and_say_their_place()
    {
        var (window, app) = Open(TaskFields.DefaultQuery);

        using (app)
        using (window)
        {
            List(window).SelectedItem = 1;
            List(window).NewKeyDownEvent(Key.M);
            List(window).SelectedItem = 0;
            List(window).NewKeyDownEvent(Key.M);

            window.Marked.Should().Equal("a-release", "b-login");
            Rows(window)[1].Should().StartWith("[1]");
            Rows(window)[0].Should().StartWith("[2]");

            List(window).NewKeyDownEvent(Key.M);
            window.Marked.Should().Equal(["a-release"], "m again takes the mark off");
            List(window).NewKeyDownEvent(Key.M);

            List(window).NewKeyDownEvent(Key.T);

            window.Team!.Tasks.Select(task => task.Id).Should().Equal("a-release", "b-login");
        }
    }

    [Fact]
    public void A_row_says_when_a_run_is_going_or_waiting_on_its_task_and_only_on_this_project()
    {
        var app = Application.Create();
        app.Init(DriverRegistry.Names.ANSI);
        app.Screen = new Rectangle(0, 0, 160, 30);

        using (app)
        using (var window = new TasksWindow("website", Recorded, TaskFields.DefaultQuery, app, new FixedTime(Now), project: "website", going:
        [
            // First, so a lookup that forgot the project would find it before the right one.
            new ExistingRun("20261209-0800-e5f6", "homelab", "b-login", Blocked: false),
            new ExistingRun("20261209-1000-a1b2", "website", "b-login", Blocked: false),
            new ExistingRun("20261209-0900-c3d4", "website", "a-release", Blocked: true),
        ]))
        {
            app.Begin(window);

            Rows(window)[0].Should().EndWith("(run 20261209-1000-a1b2 going)");
            Rows(window)[1].Should().EndWith("(run 20261209-0900-c3d4 waiting for you)");
            Rows(window).Should().NotContain(row => row.Contains("20261209-0800-e5f6"), "that run is on another project");
        }
    }

    [Fact]
    public void The_launcher_types_team_launch_for_the_project_with_each_task_in_order()
    {
        Loadout.Tui.Terminal.TerminalLauncher.TeamLaunchArguments(null, "website", [Recorded[1], Recorded[0]])
            .Should().Equal("--project", "website", "--task", "a-release", "--task", "b-login");

        Loadout.Tui.Terminal.TerminalLauncher.TeamLaunchArguments("docs-crew", "website", [Recorded[0]])
            .Should().Equal("docs-crew", "--project", "website", "--task", "b-login");
    }

    [Fact]
    public void A_dropped_task_cannot_be_started_but_a_done_one_can()
    {
        var (window, app) = Open("state:dropped,done sort:id");

        using (app)
        using (window)
        {
            Ids(window).Should().Equal("c-done", "d-dropped");

            List(window).SelectedItem = 1;
            List(window).NewKeyDownEvent(Key.Enter);
            window.Chosen.Should().BeNull("the launch refuses a dropped task, so the key does nothing");

            List(window).SelectedItem = 0;
            List(window).NewKeyDownEvent(Key.Enter);
            window.Chosen!.Task.Id.Should().Be("c-done");
        }
    }

    [Fact]
    public void All_reset_and_sort_change_the_query_in_force()
    {
        var (window, app) = Open(TaskFields.DefaultQuery);

        using (app)
        using (window)
        {
            List(window).NewKeyDownEvent(Key.A);
            Ids(window).Should().HaveCount(4);
            window.Tasks.Query.Should().BeEmpty();

            List(window).NewKeyDownEvent(Key.S);
            window.Tasks.Query.Should().Be("sort:-updated");
            Ids(window).Should().Equal("b-login", "a-release", "c-done", "d-dropped");

            List(window).NewKeyDownEvent(Key.S);
            Ids(window).Should().Equal("a-release", "b-login", "c-done", "d-dropped");

            List(window).NewKeyDownEvent(Key.R);
            window.Tasks.Query.Should().Be(TaskFields.DefaultQuery);
        }
    }

    [Fact]
    public void A_query_the_list_cannot_take_keeps_the_list_and_says_why_in_the_shared_words()
    {
        var (window, app) = Open(TaskFields.DefaultQuery);

        using (app)
        using (window)
        {
            window.Tasks.Apply("colour:red");

            Ids(window).Should().Equal("b-login", "a-release");
            window.Tasks.Query.Should().Be(TaskFields.DefaultQuery);
            Status(window).Should().Contain("'colour' is not something tasks can be filtered on");
        }
    }

    [Fact]
    public void Slash_moves_to_the_filter_and_Enter_there_applies_it()
    {
        var (window, app) = Open(TaskFields.DefaultQuery);

        using (app)
        using (window)
        {
            List(window).NewKeyDownEvent(new Key('/'));
            var filter = Filter(window);
            filter.HasFocus.Should().BeTrue();

            filter.Text = "state:doing";
            filter.NewKeyDownEvent(Key.Enter);

            Ids(window).Should().Equal("a-release");
            List(window).HasFocus.Should().BeTrue();
        }
    }

    private static (TasksWindow Window, IApplication App) Open(string query)
    {
        var app = Application.Create();
        app.Init(DriverRegistry.Names.ANSI);
        app.Screen = new Rectangle(0, 0, 120, 30);

        var window = new TasksWindow("website", Recorded, query, app, new FixedTime(Now));

        app.Begin(window);
        app.LayoutAndDraw();

        return (window, app);
    }

    private static ListView List(TasksWindow window) => window.Tasks.List;

    private static List<string> Rows(TasksWindow window) =>
        [.. List(window).Source!.ToList().Cast<object>().Select(row => row.ToString()!)];

    private static TextField Filter(TasksWindow window) =>
        window.Tasks.SubViews.OfType<TextField>().Single(v => v.Id == "list-filter");

    private static string Status(TasksWindow window) =>
        window.Tasks.SubViews.OfType<Label>().Single(v => v.Id == "list-status").Text ?? string.Empty;

    private static List<string> Ids(TasksWindow window) => [.. window.Tasks.Shown.Select(task => task.Id)];

    private static TaskItem Task(string id, TaskState state, string title, int daysAgo) => new()
    {
        Id = id,
        State = state,
        Title = title,
        DeclaredBy = "nigel",
        DeclaredUtc = Now.AddDays(-daysAgo),
    };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
