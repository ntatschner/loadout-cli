using FluentAssertions;
using Loadout.Models.Tasks;
using Xunit;

namespace Loadout.Tests.Unit;

/// <summary>
/// A run started on the task an idea became takes what the idea left for
/// later with it, and says so on the list as it goes.
/// </summary>
public sealed partial class TeamRunnerTests
{
    private static FakeTasks IdeaWithFollowUps(TaskState parent)
    {
        var tasks = new FakeTasks();

        tasks.Items.Add(new TaskItem { Id = "explain-toggle", State = parent });
        tasks.Items.Add(FollowUp("check-other-explain", TaskState.Open));
        tasks.Items.Add(FollowUp("explain-in-tui", TaskState.Blocked));
        tasks.Items.Add(FollowUp("explain-docs", TaskState.Done));
        tasks.Items.Add(new TaskItem { Id = "unrelated", State = TaskState.Open });

        return tasks;

        static TaskItem FollowUp(string id, TaskState state) => new()
        {
            Id = id,
            State = state,
            Source = new TaskSource { Kind = TaskSourceKind.Idea, Id = "explain-toggle" },
        };
    }

    [Fact]
    public async Task A_run_on_an_idea_s_task_moves_its_open_follow_ups_with_it()
    {
        var tasks = IdeaWithFollowUps(TaskState.Open);

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m), Result(LeadDone(), 0.05m));

        (await RunAsync(tasks: tasks, task: "explain-toggle")).Failed.Should().BeFalse();

        tasks.Declared.Select(one => $"{one.Id}:{one.State}").Should().Equal(
            "explain-toggle:Doing", "check-other-explain:Doing", "explain-in-tui:Doing",
            "explain-toggle:Done", "check-other-explain:Done", "explain-in-tui:Done");
    }

    [Fact]
    public async Task A_run_on_a_finished_idea_s_task_leaves_it_finished_and_moves_the_follow_ups()
    {
        var tasks = IdeaWithFollowUps(TaskState.Done);

        _launcher.Script("role.project-lead", Init("lead-1"), Result(LeadDone(), 0.05m), Result(LeadDone(), 0.05m));

        (await RunAsync(tasks: tasks, task: "explain-toggle")).Failed.Should().BeFalse();

        tasks.Declared.Should().NotContain(one => one.Id == "explain-toggle", "its own part was already done");
        tasks.Declared.Select(one => one.Id).Should().OnlyContain(id => id == "check-other-explain" || id == "explain-in-tui");
        tasks.Items.Single(one => one.Id == "explain-toggle").State.Should().Be(TaskState.Done);
    }
}
