using FluentAssertions;
using Loadout.Core.Tasks;
using Loadout.Models.Tasks;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// What an idea left for later sits under the task the idea became, so it can
/// be seen, started and finished as one piece.
/// </summary>
public sealed class TaskFollowUpsTests
{
    private static TaskItem Item(string id, TaskState state = TaskState.Open, string? idea = null, params string[] doneWhen) => new()
    {
        Id = id,
        Title = $"Title of {id}",
        State = state,
        DoneWhen = [.. doneWhen],
        Source = idea is null ? null : new TaskSource { Kind = TaskSourceKind.Idea, Id = idea },
    };

    private static readonly IReadOnlyList<TaskItem> List =
    [
        Item("explain-toggle", TaskState.Done),
        Item("unrelated"),
        Item("check-other-explain", idea: "explain-toggle"),
        Item("explain-in-tui", TaskState.Blocked, idea: "explain-toggle"),
        Item("explain-docs", TaskState.Done, idea: "explain-toggle"),
        Item("orphan", idea: "an-idea-not-on-this-list"),
        new TaskItem { Id = "from-a-run", Source = new TaskSource { Kind = TaskSourceKind.Run, Id = "explain-toggle" } },
    ];

    [Fact]
    public void A_task_s_follow_ups_are_the_tasks_its_idea_left_for_later()
    {
        TaskFollowUps.Of(List[0], List).Select(one => one.Id)
            .Should().Equal("check-other-explain", "explain-in-tui", "explain-docs");

        TaskFollowUps.Open(List[0], List).Select(one => one.Id)
            .Should().Equal(["check-other-explain", "explain-in-tui"], "done is finished, blocked is not");
    }

    [Fact]
    public void Only_an_idea_on_the_same_list_is_a_parent()
    {
        TaskFollowUps.ParentOf(List[2], List).Should().Be("explain-toggle");
        TaskFollowUps.ParentOf(List[5], List).Should().BeNull("its idea is not on this list");
        TaskFollowUps.ParentOf(List[6], List).Should().BeNull("a run is not a task on the list");
        TaskFollowUps.ParentOf(Item("self", idea: "self"), [Item("self", idea: "self")]).Should().BeNull("nothing sits under itself");
    }

    [Fact]
    public void The_list_puts_each_follow_up_under_its_parent()
    {
        TaskFollowUps.Nested(List).Select(one => $"{one.Depth}:{one.Task.Id}").Should().Equal(
            "0:explain-toggle",
            "1:check-other-explain",
            "1:explain-in-tui",
            "1:explain-docs",
            "0:unrelated",
            "0:orphan",
            "0:from-a-run");
    }

    [Fact]
    public void A_done_task_with_open_follow_ups_may_have_a_run_and_one_without_may_not()
    {
        TaskRuns.Rejection("explain-toggle", "demo", List).Should().BeNull("the run is for what it left");

        TaskRuns.Rejection("explain-docs", "demo", List).Should().Contain("is done");
    }

    [Fact]
    public void A_run_s_goal_lists_the_open_follow_ups_once()
    {
        var goal = TaskRuns.WithFollowUps("Make Explain fold again", List[0], List);

        goal.Should().Be(
            "Make Explain fold again\n\n"
            + TaskRuns.FollowUpsHeading + "\n"
            + "- check-other-explain: Title of check-other-explain\n"
            + "- explain-in-tui: Title of explain-in-tui");

        TaskRuns.WithFollowUps(goal, List[0], List).Should().Be(goal, "a goal passed on is not given them twice");
        TaskRuns.WithFollowUps("Unrelated", List[1], List).Should().Be("Unrelated");
    }

    [Fact]
    public void A_run_is_held_to_each_open_follow_up_and_to_the_task_while_it_is_unfinished()
    {
        IReadOnlyList<TaskItem> list =
        [
            Item("parent", TaskState.Open, null, "the toggle folds"),
            Item("with-criteria", idea: "parent", doneWhen: "the TUI folds too"),
            Item("without", idea: "parent"),
        ];

        TaskRuns.DoneWhen(list[0], list).Should().Equal(
            "the toggle folds",
            "with-criteria: the TUI folds too",
            "without is finished: Title of without");

        TaskRuns.DoneWhen(List[0], List).Should().Equal(
            "check-other-explain is finished: Title of check-other-explain",
            "explain-in-tui is finished: Title of explain-in-tui");
    }
}
