using System.Globalization;
using Loadout.Core.Ideas;
using Loadout.Core.Tasks;
using Loadout.Models.Ideas;
using Loadout.Models.Tasks;

namespace Loadout.Tui.Terminal;

/// <summary>A command the ideas screen hands back, to be run once it has closed.</summary>
/// <param name="Command">The command, as it would be typed.</param>
/// <param name="Arguments">
/// Its arguments as a list, never joined into a line: answers and requests are
/// prose, and the catalogue splits a line on spaces.
/// </param>
/// <param name="Pause">
/// Whether what it prints is worth stopping to read before the screen comes
/// back: a round's questions or plan, or where an accepted idea went. Marking a
/// piece prints a line that says it worked, and stopping for that every time
/// would make working through a plan a chore.
/// </param>
/// <param name="Select">The idea to put the cursor on when the screen comes back, or null.</param>
internal sealed record IdeaStep(string Command, IReadOnlyList<string> Arguments, bool Pause, string? Select);

/// <summary>Where an accepted idea should go, as the person chose it.</summary>
/// <param name="Project">A registered project, or null.</param>
/// <param name="NewProject">A name for a project to make, or null.</param>
internal sealed record IdeaTarget(string? Project, string? NewProject);

/// <summary>The list a misplaced idea belongs on, as the person chose it.</summary>
/// <param name="Project">A registered project, or null for the workspace-wide list.</param>
internal sealed record IdeaHome(string? Project);

/// <summary>
/// The command lines the ideas screen builds, one per thing it offers.
/// </summary>
/// <remarks>
/// <para>
/// Prose goes joined to its option, <c>--answer=...</c>. The parser refuses a
/// value that starts with a dash wherever else it stands, and an answer or a
/// request is prose somebody typed.
/// </para>
/// Every one names the list the idea is on outright, <c>--project</c> or
/// <c>--global</c>, rather than leaving the command to look: two lists can
/// hold ideas of the same name, and the one the cursor was on is the one meant.
/// </remarks>
internal static class IdeaSteps
{
    internal static IdeaStep Add(string text, string? project) => new(
        LauncherCommands.IdeaAdd,
        [$"--text={text}", .. List(project)],
        Pause: false,
        Select: null);

    /// <remarks>
    /// The refine choice is said outright either way, so the command never
    /// stops to ask it again. Paused only when a round ran, for its questions
    /// or plan.
    /// </remarks>
    internal static IdeaStep AddTo(IdeaPlace place, string text, bool refine) => new(
        LauncherCommands.IdeaAdd,
        ["--to", place.Id, $"--text={text}", refine ? "--refine" : "--no-refine", .. List(place.Project)],
        Pause: refine,
        place.Id);

    internal static IdeaStep RemoveNote(IdeaPlace place, string note) => new(
        LauncherCommands.IdeaNoteRemove, [place.Id, note, .. List(place.Project)], Pause: false, place.Id);

    /// <summary>Takes up an offer, naming the stack only when it is not the default.</summary>
    internal static IdeaStep TakeOffer(IdeaPlace place, Loadout.Core.Capabilities.CapabilityOffer offer, string? stack) => new(
        LauncherCommands.TaskOffers,
        [
            place.Id,
            .. List(place.Project),
            $"--accept={offer.Check}",
            .. stack is { Length: > 0 } && stack != offer.Stacks.FirstOrDefault() ? (string[])[$"--stack={stack}"] : [],
        ],
        Pause: false,
        place.Id);

    /// <summary>Says the project will do without a check.</summary>
    internal static IdeaStep NotNeeded(IdeaPlace place, string project, string check) => new(
        LauncherCommands.ProjectCapabilities, [project, $"--not-needed={check}"], Pause: true, place.Id);

    /// <summary>What the project lacks before an idea, for the top of its detail. Empty when nothing is.</summary>
    internal static IReadOnlyList<string> BeforeThis(
        Loadout.Core.Capabilities.OfferSheet sheet,
        Func<Loadout.Core.Capabilities.CapabilityOffer, string?> stackOf,
        int width)
    {
        if (sheet.Offers.Count == 0 && sheet.Unseen.Count == 0)
        {
            return [];
        }

        var lines = new List<string> { "Before this" };

        void Say(string text)
        {
            foreach (var line in Wrap(text, Math.Max(20, width - 2)))
            {
                lines.Add("  " + line);
            }
        }

        foreach (var offer in sheet.Offers)
        {
            Say(offer.Linked
                ? $"{offer.Check}: waits for {offer.Prerequisite}."
                : offer.CanOffer
                    ? $"{offer.Check}: {offer.Evidence}" + (stackOf(offer) is { Length: > 0 } stack ? $" For {stack}." : string.Empty)
                    : $"{offer.Check}: {offer.Evidence} No offer.");
        }

        foreach (var unseen in sheet.Unseen)
        {
            Say($"{unseen.Check} could not be looked at, so it holds nothing. {unseen.Hint}");
        }

        lines.Add(string.Empty);

        return lines;
    }

    internal static IdeaStep Refine(IdeaPlace place) => new(
        LauncherCommands.IdeaRefine, [place.Id, .. List(place.Project)], Pause: true, place.Id);

    internal static IdeaStep Answer(IdeaPlace place, string question, string answer) => new(
        LauncherCommands.IdeaAnswer, [place.Id, question, $"--answer={answer}", .. List(place.Project)], Pause: false, place.Id);

    internal static IdeaStep Choose(IdeaPlace place, string layer, string option) => new(
        LauncherCommands.IdeaChoose, [place.Id, layer, option, .. List(place.Project)], Pause: false, place.Id);

    internal static IdeaStep Judge(IdeaPlace place, IdeaVerdict verdict, IReadOnlyList<string> pieces) => new(
        verdict switch
        {
            IdeaVerdict.Keep => LauncherCommands.IdeaKeep,
            IdeaVerdict.Later => LauncherCommands.IdeaLater,
            _ => LauncherCommands.IdeaDrop,
        },
        [place.Id, .. pieces, .. List(place.Project)],
        Pause: false,
        place.Id);

    internal static IdeaStep Improve(IdeaPlace place, string piece, string request) => new(
        LauncherCommands.IdeaImprove, [place.Id, piece, $"--request={request}", .. List(place.Project)], Pause: false, place.Id);

    internal static IdeaStep Accept(IdeaPlace place, IdeaTarget target) => new(
        LauncherCommands.IdeaAccept,
        [
            place.Id,
            .. List(place.Project),
            .. target.NewProject is { Length: > 0 } made ? (string[])[$"--new-project={made}"] : ["--to", target.Project!],
        ],
        Pause: true,
        Select: null);

    internal static IdeaStep Retype(IdeaPlace place, string type) => new(
        LauncherCommands.IdeaType, [place.Id, type, .. List(place.Project)], Pause: false, place.Id);

    internal static IdeaStep Dismiss(IdeaPlace place) => new(
        LauncherCommands.IdeaDismiss, [place.Id, .. List(place.Project)], Pause: false, place.Id);

    internal static IdeaStep Move(IdeaPlace place, IdeaHome home) => new(
        LauncherCommands.IdeaMove,
        [
            place.Id,
            .. List(place.Project),
            .. home.Project is { Length: > 0 } project ? (string[])["--to", project] : ["--to-global"],
        ],
        Pause: false,
        Select: place.Id);

    internal static IdeaStep Remove(IdeaPlace place) => new(
        LauncherCommands.IdeaRemove, [place.Id, .. List(place.Project)], Pause: false, Select: null);

    private static string[] List(string? project) =>
        project is { Length: > 0 } ? ["--project", project] : ["--global"];

    /// <summary>
    /// What the detail pane shows for an idea, one line each, wrapped to the
    /// width given.
    /// </summary>
    /// <remarks>
    /// Plain text with the ids in front, because the ids are what every key
    /// asks for: a layer is picked as L2, an option as L2b. Words and not only
    /// marks for what was decided, for the reason the teams screen gives: a
    /// state somebody has to see the colour of is one some people cannot read.
    /// </remarks>
    internal static IReadOnlyList<string> Detail(IdeaPlace place, IdeaRecord? record, int width, TaskMove? moved = null)
    {
        var lines = new List<string>();

        void Say(string text, int indent = 0)
        {
            foreach (var line in Wrap(text, Math.Max(20, width - indent)))
            {
                lines.Add(new string(' ', indent) + line);
            }
        }

        if (record is null)
        {
            Say($"{place.Id} has no working record, so it cannot be refined from here.");

            return lines;
        }

        var stage = IdeaWork.StageOf(record);

        var outdatedCount = IdeaWork.OutdatedCount(record);

        Say($"{place.Id} on {place.Where}: {Stage(stage, IdeaWork.Unanswered(record).Count)}"
            + (outdatedCount > 0 ? $", {outdatedCount} possibly outdated" : string.Empty));

        if (moved is not null)
        {
            Say(string.Create(
                CultureInfo.InvariantCulture,
                $"Moved here from {TaskPaths.Describe(moved.From.Length > 0 ? moved.From : null)} on {moved.Utc:yyyy-MM-dd}."), 2);
        }

        Say(record.Ask, 2);

        if (IdeaWork.FailureOf(record) is { } failed)
        {
            var tried = failed.Agent.Length == 0 ? string.Empty
                : failed.Model.Length > 0 ? $" ({failed.Agent}, model {failed.Model})"
                : $" ({failed.Agent} with its default model)";

            lines.Add(string.Empty);
            Say($"The last round went wrong{tried}: {failed.Error}");
            Say("Refine again with r, or clear this with x.", 2);
        }

        // Numbered as 'idea show' numbers them, by the id the note was given,
        // because that is what 'idea note remove' takes.
        if (record.Notes.Count > 0)
        {
            lines.Add(string.Empty);
            lines.Add("Added since");

            foreach (var note in record.Notes)
            {
                Say(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{note.Id}  by {note.By}, {note.AddedUtc.UtcDateTime:yyyy-MM-dd}: {note.Text}"), 2);
                Say(note.TakenUtc is null
                    ? "Not read by a round yet. Take it back with t."
                    : "Read by a round, so it stays.", 6);
            }
        }

        if (record.Rounds.Any(round => round.Questions.Count > 0))
        {
            lines.Add(string.Empty);
            lines.Add("Questions");
        }

        foreach (var round in record.Rounds)
        {
            if (round.Understanding.Length > 0 && round.Questions.Count > 0)
            {
                Say($"Understood as: {round.Understanding}", 2);
            }

            foreach (var question in round.Questions)
            {
                var about = IdeaWork.About(record, question);

                Say($"{question.Id}  {question.Question}", 2);

                if (about.Line is { } line)
                {
                    Say(line, 6);
                }

                if (about.Outdated is { } outdated)
                {
                    Say($"Possibly outdated: {outdated}. Answering again clears it.", 6);
                }

                if (question.Answer.Length > 0)
                {
                    Say($"Answered: {question.Answer}", 6);
                }
                else
                {
                    if (question.Recommendation.Length > 0)
                    {
                        Say($"Recommended: {question.Recommendation}", 6);
                    }

                    Say("Not answered yet.", 6);
                }
            }
        }

        if (record.Plan is { } plan)
        {
            lines.Add(string.Empty);
            Say($"{plan.Title}  (revision {plan.Revision})");
            Say(plan.Understanding, 2);

            foreach (var layer in plan.Layers)
            {
                lines.Add(string.Empty);
                Say($"{layer.Id}  {layer.Name}{Verdict(layer.Verdict, layer.Request)}", 2);

                foreach (var option in layer.Options)
                {
                    var chosen = option.Id == layer.Chosen;

                    Say(
                        $"{(chosen ? "chosen " : "       ")}{option.Id,-5} {option.Title}"
                        + (option.Recommended ? " (recommended)" : string.Empty),
                        4);
                }
            }

            if (plan.Additions.Count > 0)
            {
                lines.Add(string.Empty);
                lines.Add("  Suggested additions, in the plan only once kept");

                foreach (var addition in plan.Additions)
                {
                    Say($"{addition.Id}  {addition.Title}{Verdict(addition.Verdict, addition.Request)}", 2);
                    Say(addition.Why, 6);
                }
            }

            if (plan.Concerns.Count > 0)
            {
                lines.Add(string.Empty);
                lines.Add("  Concerns the agent raises; a kept one goes on the task as a constraint");

                foreach (var concern in plan.Concerns)
                {
                    Say($"{concern.Id}  {concern.What}{Verdict(concern.Verdict, concern.Request)}", 2);
                    Say($"Why: {concern.Why}", 6);
                    Say($"Instead: {concern.InsteadDo}", 6);

                    if (concern.Option.Length > 0)
                    {
                        Say($"Argues for {concern.Option}{(concern.Layer.Length > 0 ? $" in {concern.Layer}" : string.Empty)}", 6);
                    }

                    foreach (var source in concern.Sources)
                    {
                        Say($"Source: {source}", 6);
                    }
                }
            }

            if (IdeaWork.LevelWarning(plan) is { } warning)
            {
                lines.Add(string.Empty);
                Say($"! {warning}");
            }

            lines.Add(string.Empty);
            Say(plan.Project.IsNew
                ? $"The agent thinks this is a project of its own{(plan.Project.Name.Length > 0 ? $", {plan.Project.Name}" : string.Empty)}."
                : plan.Project.Slug.Length > 0
                    ? $"The agent places it on {plan.Project.Slug}."
                    : "The agent could not say which project it belongs to.");

            if (record.Request.Length > 0)
            {
                Say($"Asked of the whole plan: {record.Request}");
            }
        }

        return lines;
    }

    /// <summary>What the detail pane shows for an idea that is a task on another list now.</summary>
    internal static IReadOnlyList<string> MovedOn(IdeaMovedOn gone, int width)
    {
        ArgumentNullException.ThrowIfNull(gone);

        var where = TaskPaths.Describe(gone.Where);
        var look = gone.Where is { Length: > 0 } project ? $"--project {project}" : "--global";

        return
        [
            .. Wrap(string.Create(
                CultureInfo.InvariantCulture,
                $"{gone.Id} was an idea on {TaskPaths.Describe(gone.From)}. It has been a task on {where} "
                + $"since {gone.Utc:yyyy-MM-dd}, so nothing here acts on it."), Math.Max(20, width)),
            string.Empty,
            $"  loadout task list {look}",
        ];
    }

    /// <summary>
    /// Where an idea stands in the list, a running or failed round first, as
    /// <c>loadout idea list</c> puts it.
    /// </summary>
    internal static string Stage(IdeaSummary idea) =>
        (idea.Running ? "round running"
        : idea.Failure is not null ? "last round failed"
        : Stage(idea.Stage, idea.Unanswered))
        + (idea.Outdated > 0 ? string.Create(CultureInfo.InvariantCulture, $", {idea.Outdated} possibly outdated") : string.Empty);

    /// <summary>Where an idea stands, in the words the list shows.</summary>
    internal static string Stage(IdeaStage stage, int unanswered) => stage switch
    {
        IdeaStage.Captured => "not refined yet",
        IdeaStage.Answering => string.Create(CultureInfo.InvariantCulture, $"{unanswered} to answer"),
        IdeaStage.Ready => "ready to refine",
        IdeaStage.Proposed => "plan proposed",
        _ => "accepted",
    };

    private static string Verdict(IdeaVerdict verdict, string request) => verdict switch
    {
        IdeaVerdict.Keep => "  [kept]",
        IdeaVerdict.Drop => "  [dropped]",
        IdeaVerdict.Improve => $"  [to improve: {request}]",
        IdeaVerdict.Later => "  [later: a task of its own on accept]",
        _ => string.Empty,
    };

    /// <summary>Breaks text at spaces to fit a width, keeping any line break it already has.</summary>
    internal static IEnumerable<string> Wrap(string text, int width)
    {
        foreach (var paragraph in text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n'))
        {
            var line = string.Empty;

            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width)
                {
                    yield return line;
                    line = string.Empty;
                }

                line = line.Length == 0 ? word : $"{line} {word}";
            }

            yield return line;
        }
    }
}
