using Loadout.Models.Ideas;
using Loadout.Models.Tasks;

namespace Loadout.Core.Ideas;

/// <summary>An idea as JSON, the one shape every surface writes it in.</summary>
/// <remarks>
/// Here rather than beside the commands, so the daemon's routes, the agents'
/// tools and every idea command write the same thing, and a field added here
/// reaches all of them.
/// </remarks>
public static class IdeaJson
{
    public static string Stage(IdeaStage stage) => stage switch
    {
        IdeaStage.Captured => "captured",
        IdeaStage.Answering => "answering",
        IdeaStage.Ready => "ready",
        IdeaStage.Proposed => "proposed",
        _ => "accepted",
    };

    /// <summary>A failed round, as JSON, or null when there is none.</summary>
    public static object? Failure(IdeaAttempt? failure) => failure is null ? null : new
    {
        when = failure.Utc == default ? (DateTimeOffset?)null : failure.Utc,
        agent = failure.Agent.Length > 0 ? failure.Agent : null,
        model = failure.Model.Length > 0 ? failure.Model : null,
        error = failure.Error,
    };

    /// <summary>A concern, as JSON.</summary>
    public static object Concern(IdeaConcern concern) => new
    {
        id = concern.Id,
        what = concern.What,
        why = concern.Why,
        insteadDo = concern.InsteadDo,
        layer = concern.Layer.Length > 0 ? concern.Layer : null,
        option = concern.Option.Length > 0 ? concern.Option : null,
        sources = concern.Sources,
        verdict = concern.Verdict.ToString().ToLowerInvariant(),
        request = concern.Request.Length > 0 ? concern.Request : null,
    };

    /// <param name="place">Which idea, on which list.</param>
    /// <param name="record">The idea.</param>
    /// <param name="task">Its task, for its type, or null to leave the type out.</param>
    /// <param name="machine">
    /// The machine's objectivity level, from <see cref="IIdeaService.MachineLevelAsync"/>,
    /// or null for <see cref="IdeaLevels.Fallback"/>.
    /// </param>
    public static object Of(IdeaPlace place, IdeaRecord record, TaskItem? task = null, IdeaLevel? machine = null)
    {
        var stage = IdeaWork.StageOf(record);
        var failure = IdeaWork.FailureOf(record);
        var level = IdeaWork.LevelOf(record, machine);

        return new
        {
            id = place.Id,
            project = place.Project,
            stage = Stage(stage),
            type = task?.Type is { } type ? Tasks.TaskTypes.Name(type) : null,
            typeBy = task?.TypeBy is { } typeBy ? Tasks.TaskTypes.Name(typeBy) : null,
            ask = record.Ask,
            captured = record.CapturedUtc,
            error = failure?.Error,
            failure = Failure(failure),
            mark = Backfill.ContractBackfill.Name(Backfill.ContractBackfill.MarkOf(record)),
            level = new
            {
                effective = IdeaLevels.Name(level.Level),
                source = level.Source,
                own = record.Level is { } own ? IdeaLevels.Name(own) : null,
                changed = IdeaWork.LevelChanged(record, level.Level),
            },
            gapFillFailure = Failure(record.GapFillFailure),
            lastRound = record.LastRound is not { } last ? null : new
            {
                when = last.Utc,
                agent = last.Agent.Length > 0 ? last.Agent : null,
                model = last.Model.Length > 0 ? last.Model : null,
                level = last.Level is { } sent ? IdeaLevels.Name(sent) : null,
                echo = last.Echo is { } said ? IdeaLevels.Name(said) : null,
            },
            questions = record.Rounds.SelectMany((round, at) => round.Questions.Select(q => (q, at))).Select(one =>
            {
                var (q, at) = one;
                var about = IdeaWork.About(record, q);

                return new
                {
                    id = q.Id,
                    round = at + 1,
                    question = q.Question,
                    why = q.Why,
                    options = q.Options,
                    recommendation = q.Recommendation,
                    answer = q.Answer.Length > 0 ? q.Answer : null,
                    relatesTo = q.RelatesTo.Length > 0 ? q.RelatesTo : null,
                    about = about.Label,
                    context = q.Context.Length > 0 ? q.Context : null,
                    snapshot = q.Snapshot is not { } then ? null : new
                    {
                        name = then.Name.Length > 0 ? then.Name : null,
                        option = then.Option.Length > 0 ? then.Option : null,
                        text = then.Text,
                        revision = then.Revision,
                        missing = then.Missing,
                    },
                    outdated = about.Outdated,
                };
            }),
            rounds = record.Rounds.Select((round, at) => new
            {
                round = at + 1,
                asked = round.AskedUtc,
                revision = round.Revision,
                understanding = round.Understanding.Length > 0 ? round.Understanding : null,
                questions = round.Questions.Select(q => q.Id),
            }),
            outdated = IdeaWork.OutdatedCount(record),
            notes = record.Notes.Select(note => new
            {
                id = note.Id,
                text = note.Text,
                by = note.By,
                added = note.AddedUtc,
                taken = note.TakenUtc,
            }),
            request = record.Request.Length > 0 ? record.Request : null,
            droppedConcerns = IdeaWork.Dropped(record).Select(Concern),
            plan = record.Plan is not { } plan ? null : new
            {
                revision = plan.Revision,
                proposed = plan.ProposedUtc,
                level = plan.Level is { } made ? IdeaLevels.Name(made) : null,
                echo = plan.Echo is { } echo ? IdeaLevels.Name(echo) : null,
                levelWarning = IdeaWork.LevelWarning(plan),
                title = plan.Title,
                understanding = plan.Understanding,
                layers = plan.Layers.Select(layer => new
                {
                    id = layer.Id,
                    name = layer.Name,
                    purpose = layer.Purpose,
                    chosen = layer.Chosen,
                    verdict = layer.Verdict.ToString().ToLowerInvariant(),
                    request = layer.Request.Length > 0 ? layer.Request : null,
                    options = layer.Options.Select(option => new
                    {
                        id = option.Id,
                        title = option.Title,
                        detail = option.Detail,
                        pros = option.Pros,
                        cons = option.Cons,
                        recommended = option.Recommended,
                    }),
                }),
                additions = plan.Additions.Select(addition => new
                {
                    id = addition.Id,
                    title = addition.Title,
                    why = addition.Why,
                    verdict = addition.Verdict.ToString().ToLowerInvariant(),
                    request = addition.Request.Length > 0 ? addition.Request : null,
                }),
                concerns = plan.Concerns.Select(Concern),
                disagreements = IdeaWork.Disagreements(plan),
                doneWhen = plan.DoneWhen,
                gapFilled = plan.GapFilled,
                placement = new
                {
                    slug = plan.Project.Slug.Length > 0 ? plan.Project.Slug : null,
                    isNew = plan.Project.IsNew,
                    name = plan.Project.Name.Length > 0 ? plan.Project.Name : null,
                    reason = plan.Project.Reason,
                },
            },
            accepted = record.Accepted is not { } accepted ? null : new
            {
                project = accepted.Project,
                plan = accepted.PlanPath,
                by = accepted.AcceptedBy,
                when = accepted.AcceptedUtc,
            },
        };
    }
}
