using System.Globalization;
using Loadout.Models.Teams;

namespace Loadout.Core.Teams;

/// <summary>
/// How a finished run hands its work over: one branch, and a draft pull
/// request from it where the run may open one.
/// </summary>
/// <remarks>
/// <para>
/// Before this a run that finished merged each node's branch into the
/// project's own checkout, and only when every gate node had accepted. Of ten
/// runs on one machine, one merged anything, and that one left the person's
/// <c>main</c> out of step with what shipped. Nothing ever reached a pull
/// request, which is where a change gets read.
/// </para>
/// <para>
/// The decisions are kept here as plain functions over what the run already
/// knows, so they can be tested without a run, and so the command line and the
/// runner read the same rule.
/// </para>
/// </remarks>
public static class RunDelivery
{
    /// <summary>Combine the work on <c>teams-&lt;run&gt;</c> and open a draft pull request from it.</summary>
    public const string PullRequest = "pull-request";

    /// <summary>Merge each node's branch into the project's own checkout.</summary>
    public const string Checkout = "checkout";

    /// <summary>
    /// The outward action an autonomous run must be allowed before it pushes
    /// its branch, named as a team's <c>outward_allowed_when_autonomous</c> and
    /// the machine's <c>team-outward-allowed</c> name it.
    /// </summary>
    public const string Push = "git push";

    /// <summary>Whether a team file's <c>deliver</c> is a word this understands. Blank is the default.</summary>
    public static bool IsKnown(string? deliver) =>
        string.IsNullOrWhiteSpace(deliver)
        || string.Equals(deliver.Trim(), PullRequest, StringComparison.OrdinalIgnoreCase)
        || string.Equals(deliver.Trim(), Checkout, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a team merges into the project's checkout rather than delivering a branch.</summary>
    public static bool IntoCheckout(TeamDefinition team)
    {
        ArgumentNullException.ThrowIfNull(team);

        return string.Equals(team.Rules.Gates.Deliver?.Trim(), Checkout, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether a run may push its branch and open a draft pull request without
    /// asking anybody.
    /// </summary>
    /// <remarks>
    /// Autonomous only, and only where the push is among the outward actions
    /// the run was given: what the team asked for, cut down to what this
    /// machine agreed to. Any other run asks the person at its console.
    /// </remarks>
    /// <param name="autonomy">The run's autonomy.</param>
    /// <param name="outwardAllowed">The outward actions the run was given.</param>
    public static bool MayPushUnasked(string autonomy, IReadOnlyList<string>? outwardAllowed) =>
        string.Equals(autonomy, "autonomous", StringComparison.Ordinal)
        && (outwardAllowed ?? []).Any(one => string.Equals(one.Trim(), Push, StringComparison.Ordinal));

    /// <summary>The command that opens the pull request by hand, when the run did not.</summary>
    public static string Command(string runId) => $"loadout team pr {runId} --draft";

    /// <summary>A pull request's title: the goal's first line, cut to a length a list shows.</summary>
    public static string Title(string goal, string runId)
    {
        var first = (goal ?? string.Empty).Trim().Split('\n', 2)[0].Trim();

        if (first.Length == 0)
        {
            return $"Team run {runId}";
        }

        return first.Length > 70 ? first[..69].TrimEnd() + "…" : first;
    }

    /// <summary>
    /// What a pull request says about where it came from.
    /// </summary>
    /// <remarks>
    /// Whoever reviews it did not watch the run, so it carries what they would
    /// otherwise ask for: the goal, what the lead said it did, the done-when it
    /// was held to and how the lead last read each, and which branches went in.
    /// </remarks>
    public static string Body(
        string goal,
        string runId,
        string team,
        Report? final,
        IReadOnlyList<string>? criteria,
        IReadOnlyDictionary<string, string>? readings,
        IReadOnlyList<string> combined,
        decimal costUsd)
    {
        ArgumentNullException.ThrowIfNull(combined);

        var lines = new List<string> { (goal ?? string.Empty).Trim(), string.Empty };

        if (final?.Summary is { Length: > 0 } summary)
        {
            lines.Add("## What the run did");
            lines.Add(string.Empty);
            lines.Add(summary.Trim());
            lines.Add(string.Empty);
        }

        if (criteria is { Count: > 0 })
        {
            lines.Add("## Done when");
            lines.Add(string.Empty);

            foreach (var criterion in criteria)
            {
                var reading = readings is not null && readings.TryGetValue(criterion, out var read) && read.Length > 0
                    ? $" ({read})"
                    : string.Empty;

                lines.Add($"- {criterion}{reading}");
            }

            lines.Add(string.Empty);
        }

        lines.Add(
            string.Create(CultureInfo.InvariantCulture, $"From team run {runId}, team {team}, at ${costUsd:0.00}.")
            + (combined.Count > 1 ? $" Combines {string.Join(", ", combined)}." : string.Empty));

        lines.Add(string.Empty);
        lines.Add("Opened as a draft: nobody has read this change yet.");

        return string.Join("\n", lines);
    }
}
