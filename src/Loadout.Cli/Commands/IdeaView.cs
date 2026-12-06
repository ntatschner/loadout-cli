using Loadout.Cli.Infrastructure;
using Loadout.Core.Ideas;
using Loadout.Models.Ideas;
using Loadout.Tui;
using Spectre.Console;

namespace Loadout.Cli.Commands;

/// <summary>How an idea is shown: as JSON for a screen or a script, and as text for a person.</summary>
/// <remarks>
/// One JSON shape for every idea command, so the TUI and the dashboard read
/// the same thing whichever command they last ran, and a field added here
/// reaches both.
/// </remarks>
internal static class IdeaView
{
    public static string Stage(IdeaStage stage) => IdeaJson.Stage(stage);

    /// <summary>Where it stands, in the words a list shows.</summary>
    public static string Marked(IdeaStage stage, int unanswered) => stage switch
    {
        IdeaStage.Captured => "[dim]not refined yet[/]",
        IdeaStage.Answering => $"[yellow]{unanswered} to answer[/]",
        IdeaStage.Ready => "[blue]ready to refine[/]",
        IdeaStage.Proposed => "[green]plan proposed[/]",
        _ => "[dim]accepted[/]",
    };

    /// <summary>
    /// Where it stands in a list, a running round or a failed one first: a
    /// failed round left showing its stage reads as one still in progress,
    /// and a failure left showing while a new round runs reads as stuck.
    /// </summary>
    public static string Marked(IdeaSummary idea)
    {
        ArgumentNullException.ThrowIfNull(idea);

        return (idea.Running ? "[blue]round running[/]"
            : idea.Failure is not null ? "[red]last round failed[/]"
            : Marked(idea.Stage, idea.Unanswered)) + Outdated(idea.Outdated);
    }

    /// <summary>
    /// <c>, 2 possibly outdated</c>, or nothing: said in a list so answers
    /// needing another look are seen without opening each idea.
    /// </summary>
    public static string Outdated(int count) =>
        count > 0 ? $"[yellow], {count} possibly outdated[/]" : string.Empty;

    /// <summary>An agent and model as a person reads them.</summary>
    public static string Asked(string agent, string model) =>
        model.Length > 0 ? $"{agent}, model {model}" : $"{agent} with its default model";

    /// <summary>A failed round, as JSON, or null when there is none.</summary>
    public static object? Failure(IdeaAttempt? failure) => IdeaJson.Failure(failure);

    /// <summary>
    /// Says which agent and model a round asks and why, and what went wrong
    /// last time when that was something different.
    /// </summary>
    /// <param name="output">Where to say it.</param>
    /// <param name="choice">What the rule chose.</param>
    /// <param name="fallback">The machine's default agent, for when nothing named one.</param>
    public static void Choice(CommandOutput output, IdeaChoice choice, string fallback)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(choice);

        var asking = Asked(choice.Agent ?? fallback, choice.Model ?? string.Empty);

        output.WriteLine(choice.FromLastRound
            ? $"[dim]Asking {Markup.Escape(asking)}, as the last round did.[/]"
            : $"[dim]Asking {Markup.Escape(asking)}.[/]");

        if (choice.Failure is not { } failed)
        {
            return;
        }

        var tried = failed.Agent.Length > 0 ? $" with {Asked(failed.Agent, failed.Model)}" : string.Empty;

        output.WriteLine(choice.FailedDifferently
            ? $"[yellow]The latest attempt{Markup.Escape(tried)} went wrong, so this round does not repeat it:[/] "
              + Shown.Safely(failed.Error)
            : $"[yellow]The latest attempt{Markup.Escape(tried)} went wrong:[/] {Shown.Safely(failed.Error)}");
    }

    public static object Of(IdeaPlace place, IdeaRecord record, Models.Tasks.TaskItem? task = null, IdeaLevel? machine = null) =>
        IdeaJson.Of(place, record, task, machine);

    /// <param name="output">Where it is written.</param>
    /// <param name="place">Which idea, on which list.</param>
    /// <param name="record">The idea.</param>
    /// <param name="full">
    /// Every option's detail, pros and cons, rather than the chosen option's
    /// detail only: what Studio shows, at the length a terminal can make
    /// hard to read.
    /// </param>
    /// <param name="task">Its task, for its type, or null to leave the type out.</param>
    /// <param name="machine">The machine's objectivity level, or null for the fallback.</param>
    public static void Write(
        CommandOutput output,
        IdeaPlace place,
        IdeaRecord record,
        bool full = false,
        Models.Tasks.TaskItem? task = null,
        IdeaLevel? machine = null)
    {
        var stage = IdeaWork.StageOf(record);

        output.WriteLine(
            $"[bold]{Markup.Escape(place.Id)}[/] on {Markup.Escape(place.Where)}  {Marked(stage, IdeaWork.Unanswered(record).Count)}{Outdated(IdeaWork.OutdatedCount(record))}"
            + (task?.Type is { } type ? $"  {Markup.Escape(TaskTypeLine.Said(type, task.TypeBy))}" : string.Empty));
        output.WriteLine($"[dim]{Markup.Escape(record.Ask)}[/]");

        if (record.Accepted is null)
        {
            output.WriteLine(LevelLine(record, machine));
        }

        if (IdeaWork.FailureOf(record) is { } failed)
        {
            var tried = failed.Agent.Length > 0 ? $" ({Asked(failed.Agent, failed.Model)})" : string.Empty;

            output.WriteLine(
                $"[yellow]The last round went wrong{Markup.Escape(tried)}:[/] {Shown.Safely(failed.Error)}");
            output.WriteLine(
                $"[dim]Refine again, or clear this with: loadout idea dismiss {Markup.Escape(place.Id)}[/]");
        }

        if (record.Notes.Count > 0)
        {
            output.WriteBlankLine();
            output.WriteLine("[bold]Added since[/]");

            foreach (var note in record.Notes)
            {
                var unread = note.TakenUtc is null ? "  [yellow]not read by a round yet[/]" : string.Empty;

                output.WriteLine(
                    $"  [bold]{Markup.Escape(note.Id)}[/] [dim]by {Markup.Escape(note.By)}, {note.AddedUtc.UtcDateTime:yyyy-MM-dd}[/]{unread}");
                output.WriteLine($"     {Markup.Escape(note.Text)}");
            }
        }

        if (record.Rounds.Any(round => round.Questions.Count > 0))
        {
            output.WriteBlankLine();
            output.WriteLine("[bold]Questions[/]");
        }

        foreach (var round in record.Rounds)
        {
            // What the agent took the idea to be when it asked, so the
            // questions can be read against it later.
            if (round.Understanding.Length > 0 && round.Questions.Count > 0)
            {
                output.WriteLine($"  [dim]Understood as: {Markup.Escape(round.Understanding)}[/]");
            }

            foreach (var question in round.Questions)
            {
                var about = IdeaWork.About(record, question);

                output.WriteLine($"  [bold]{question.Id}[/] {Markup.Escape(question.Question)}");

                if (about.Line is { } line)
                {
                    output.WriteLine($"     [dim]{Markup.Escape(line)}[/]");
                }

                if (about.Outdated is { } outdated)
                {
                    output.WriteLine($"     [yellow]possibly outdated: {Markup.Escape(outdated)}[/] [dim](answering again clears it)[/]");
                }

                if (question.Answer.Length > 0)
                {
                    output.WriteLine($"     [green]{Markup.Escape(question.Answer)}[/]");
                    continue;
                }

                if (question.Why.Length > 0)
                {
                    output.WriteLine($"     [dim]Why: {Markup.Escape(question.Why)}[/]");
                }

                if (question.Options.Count > 0)
                {
                    output.WriteLine($"     [dim]Likely: {Markup.Escape(string.Join(" / ", question.Options))}[/]");
                }

                if (question.Recommendation.Length > 0)
                {
                    output.WriteLine($"     [dim]Recommended: {Markup.Escape(question.Recommendation)}[/]");
                }
            }
        }

        if (record.Plan is { } plan)
        {
            output.WriteBlankLine();
            output.WriteLine($"[bold]{Markup.Escape(plan.Title)}[/]  [dim]revision {plan.Revision}[/]");
            output.WriteLine(Markup.Escape(plan.Understanding));

            foreach (var layer in plan.Layers)
            {
                output.WriteBlankLine();
                output.WriteLine(
                    $"  [bold]{layer.Id}[/] {Markup.Escape(layer.Name)}  {Verdict(layer.Verdict, layer.Request)}");

                if (layer.Purpose.Length > 0)
                {
                    output.WriteLine($"     [dim]{Markup.Escape(layer.Purpose)}[/]");
                }

                foreach (var option in layer.Options)
                {
                    var chosen = option.Id == layer.Chosen;

                    output.WriteLine(
                        $"     {(chosen ? "[green]>[/]" : " ")} {option.Id,-4} {Markup.Escape(option.Title)}"
                        + (option.Recommended ? " [dim](recommended)[/]" : string.Empty));

                    if ((chosen || full) && option.Detail.Length > 0)
                    {
                        output.WriteLine($"            [dim]{Markup.Escape(option.Detail)}[/]");
                    }

                    if (full)
                    {
                        foreach (var pro in option.Pros)
                        {
                            output.WriteLine($"            [green]+[/] {Markup.Escape(pro)}");
                        }

                        foreach (var con in option.Cons)
                        {
                            output.WriteLine($"            [red]-[/] {Markup.Escape(con)}");
                        }
                    }
                }
            }

            // Said only when there is something --full would add, so a plan
            // with nothing more to it does not point at an empty flag.
            if (!full && plan.Layers.Any(layer => layer.Options.Any(option =>
                    option.Pros.Count > 0 || option.Cons.Count > 0 || (option.Detail.Length > 0 && option.Id != layer.Chosen))))
            {
                output.WriteBlankLine();
                output.WriteLine(
                    $"[dim]Every option's detail, pros and cons: loadout idea show {Markup.Escape(place.Id)} --full[/]");
            }

            if (plan.Additions.Count > 0)
            {
                output.WriteBlankLine();
                output.WriteLine("  [bold]Suggested additions[/] [dim]in the plan only once kept[/]");

                foreach (var addition in plan.Additions)
                {
                    output.WriteLine(
                        $"  [bold]{addition.Id}[/] {Markup.Escape(addition.Title)}  {Verdict(addition.Verdict, addition.Request)}");

                    if (addition.Why.Length > 0)
                    {
                        output.WriteLine($"     [dim]{Markup.Escape(addition.Why)}[/]");
                    }
                }
            }

            WriteConcerns(output, record, plan, full);

            output.WriteBlankLine();
            output.WriteLine(plan.DoneWhen.Count > 0
                ? "  [bold]Done when[/] [dim]confirmed when you accept it; change them with idea accept --done-when[/]"
                : "  [bold]Done when[/] [dim]none proposed: give some with idea accept --done-when, or a team queue will refuse the task[/]");

            foreach (var condition in plan.DoneWhen)
            {
                output.WriteLine($"  - {Markup.Escape(condition)}");
            }

            // Said until acceptance, which is where the person confirms
            // them, so nothing a pass wrote reads as something they had seen.
            if (plan.GapFilled.Count > 0 && record.Accepted is null)
            {
                output.WriteLine(
                    $"  [yellow]gap-filled:[/] [dim]{Markup.Escape(string.Join(", ", plan.GapFilled))} written in by a backfill "
                    + $"pass in revision {plan.Revision}, not proposed with the rest of the plan. Read them before accepting it.[/]");
            }

            if (record.Accepted is null && record.GapFillFailure is { Error.Length: > 0 } unfilled
                && Core.Backfill.ContractBackfill.MarkOf(record) != Core.Backfill.ContractMark.None)
            {
                output.WriteLine(
                    $"  [yellow]missing:[/] [dim]the last backfill pass, {unfilled.Utc:yyyy-MM-dd}, could not fill it: "
                    + $"{Shown.Safely(unfilled.Error)}[/]");
            }

            output.WriteBlankLine();
            output.WriteLine(Placement(plan.Project));

            if (record.Request.Length > 0)
            {
                output.WriteLine($"[blue]Asked of the whole plan:[/] {Markup.Escape(record.Request)}");
            }
        }

        if (record.Accepted is { } accepted)
        {
            output.WriteBlankLine();
            output.WriteLine(
                $"Accepted onto [bold]{Markup.Escape(accepted.Project)}[/] by {Markup.Escape(accepted.AcceptedBy)}, "
                + $"{accepted.AcceptedUtc:yyyy-MM-dd}. The plan is at {Markup.Escape(accepted.PlanPath)}.");
        }

        WriteNext(output, place, record);
    }

    /// <summary>What can be done next, as the commands that do it.</summary>
    public static void WriteNext(CommandOutput output, IdeaPlace place, IdeaRecord record)
    {
        var id = Markup.Escape(place.Id);
        var next = IdeaWork.StageOf(record) switch
        {
            IdeaStage.Captured => [$"loadout idea refine {id}"],
            IdeaStage.Answering =>
            [
                $"loadout idea answer {id} {IdeaWork.Unanswered(record)[0].Id} \"...\"",
            ],
            IdeaStage.Ready => [$"loadout idea refine {id}"],
            IdeaStage.Proposed =>
            [
                $"loadout idea choose {id} <layer> <option>",
                $"loadout idea keep|drop {id} <pieces>",
                $"loadout idea level {id} as-asked|balanced|challenge|default",
                $"loadout idea improve {id} <piece|plan> \"...\"",
                $"loadout idea accept {id}",
            ],
            _ => new List<string>(),
        };

        if (next.Count == 0)
        {
            return;
        }

        output.WriteBlankLine();
        output.WriteLine("[bold]Next[/]");

        foreach (var line in next)
        {
            output.WriteLine($"  [dim]{line}[/]");
        }
    }

    /// <summary>
    /// The level the next round is sent at and where it comes from, and the
    /// level the current plan was made at when that is different.
    /// </summary>
    private static string LevelLine(IdeaRecord record, IdeaLevel? machine)
    {
        var level = IdeaWork.LevelOf(record, machine);
        var line = $"[dim]Level:[/] {IdeaLevels.Name(level.Level)} "
            + (level.FromIdea ? "[dim](this idea's own)[/]" : "[dim](this machine's idea-objectivity)[/]");

        if (record.Plan is { } plan && IdeaWork.LevelChanged(record, level.Level))
        {
            line += $"  [yellow]the current plan was made at {IdeaLevels.Name(plan.Level ?? IdeaLevels.Fallback)}; "
                + "the next round uses the new level[/]";
        }

        return line;
    }

    /// <summary>The plan's concerns, the warning if the agent worked at another level, and any disagreement.</summary>
    private static void WriteConcerns(CommandOutput output, IdeaRecord record, IdeaPlan plan, bool full)
    {
        if (IdeaWork.LevelWarning(plan) is { } warning)
        {
            output.WriteBlankLine();
            output.WriteLine($"  [yellow]![/] {Markup.Escape(warning)}");
        }

        if (plan.Concerns.Count > 0)
        {
            output.WriteBlankLine();
            output.WriteLine("  [bold]Concerns[/] [dim]keep, drop or improve each; kept ones go on the task as constraints[/]");

            foreach (var concern in plan.Concerns)
            {
                output.WriteLine(
                    $"  [bold]{concern.Id}[/] {Markup.Escape(concern.What)}  {Verdict(concern.Verdict, concern.Request)}");

                if (concern.Why.Length > 0)
                {
                    output.WriteLine($"     [dim]Why: {Markup.Escape(concern.Why)}[/]");
                }

                if (concern.InsteadDo.Length > 0)
                {
                    output.WriteLine($"     [dim]Instead: {Markup.Escape(concern.InsteadDo)}[/]");
                }

                if (concern.Option.Length > 0)
                {
                    output.WriteLine($"     [dim]Argues for '{Markup.Escape(concern.Option)}' in {Markup.Escape(concern.Layer)}[/]");
                }
                else if (concern.Layer.Length > 0)
                {
                    output.WriteLine($"     [dim]About {Markup.Escape(concern.Layer)}[/]");
                }

                foreach (var source in concern.Sources)
                {
                    output.WriteLine($"     [dim]Source: {Markup.Escape(source)}[/]");
                }
            }
        }

        if (record.Accepted is null)
        {
            foreach (var disagreement in IdeaWork.Disagreements(plan))
            {
                output.WriteLine($"  [yellow]![/] {Markup.Escape(disagreement)} [dim]Accepting asks you to confirm.[/]");
            }
        }

        var earlier = record.DroppedConcerns;

        if (earlier.Count == 0)
        {
            return;
        }

        output.WriteBlankLine();
        output.WriteLine(
            $"  [dim]{earlier.Count} concern{(earlier.Count == 1 ? string.Empty : "s")} dropped in earlier revisions, "
            + "sent to every round so none comes back"
            + (full ? ":[/]" : $". --full lists {(earlier.Count == 1 ? "it" : "them")}.[/]"));

        if (full)
        {
            foreach (var dropped in earlier)
            {
                output.WriteLine($"   - {Markup.Escape(dropped.What)}");
            }
        }
    }

    private static string Verdict(IdeaVerdict verdict, string request) => verdict switch
    {
        IdeaVerdict.Keep => "[green]kept[/]",
        IdeaVerdict.Drop => "[red]dropped[/]",
        IdeaVerdict.Improve => $"[blue]to improve:[/] {Markup.Escape(request)}",
        IdeaVerdict.Later => "[yellow]later[/] [dim](a task of its own when accepted)[/]",
        _ => string.Empty,
    };

    private static string Placement(IdeaPlacement placement)
    {
        var reason = placement.Reason.Length > 0 ? $" [dim]{Markup.Escape(placement.Reason)}[/]" : string.Empty;

        if (placement.IsNew)
        {
            return "The agent thinks this is a project of its own"
                + (placement.Name.Length > 0 ? $", [bold]{Markup.Escape(placement.Name)}[/]" : string.Empty)
                + "." + reason;
        }

        return placement.Slug.Length > 0
            ? $"The agent places it on [bold]{Markup.Escape(placement.Slug)}[/].{reason}"
            : $"The agent could not say which project it belongs to.{reason}";
    }
}
