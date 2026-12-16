using Loadout.Agents.Teams;
using Loadout.Core.Git;
using Loadout.Core.Teams;
using Loadout.Models.Results;
using Loadout.Models.Teams;
using Loadout.Platform.Abstractions;

namespace Loadout.Agents.Teams.Steps;

/// <summary>
/// Takes a finished run's branches through its merge gate and into the
/// repository, asking the node that wrote one to resolve a conflict once.
/// </summary>
internal sealed class MergeStep
{
    private readonly Core.Projects.IProjectService? _projects;
    private readonly IGitManager? _git;
    private readonly IPlatformPaths _paths;
    private readonly TidyStep _tidy;
    private readonly StartWorkersStep _workers;
    private readonly IntegrateStep _integrate;
    private readonly IRepositoryHosts? _hosts;

    public MergeStep(
        Core.Projects.IProjectService? projects,
        IGitManager? git,
        IPlatformPaths paths,
        TidyStep tidy,
        StartWorkersStep workers,
        IntegrateStep integrate,
        IRepositoryHosts? hosts = null)
    {
        _projects = projects;
        _git = git;
        _paths = paths;
        _tidy = tidy;
        _workers = workers;
        _integrate = integrate;
        _hosts = hosts;
    }

    /// <summary>
    /// The one word each reviewing role is told to hand back when it is
    /// satisfied. Anything else, including silence, is not satisfaction.
    /// </summary>
    private static readonly HashSet<string> Accepting = new(StringComparer.OrdinalIgnoreCase)
    {
        "accept", "accepted", "approve", "approved", "verified", "holds", "fit", "reads-true",
    };

    /// <summary>
    /// The gate's nodes that have not accepted, each with what it did
    /// instead, or nothing when there is no gate or nothing to take through
    /// it.
    /// </summary>
    internal static IReadOnlyList<string> Ungated(
        TeamDefinition team,
        IReadOnlyDictionary<string, string> branches,
        IReadOnlyDictionary<string, string> decisions)
    {
        if (branches.Count == 0 || team.Rules.Gates.Merge.Count == 0)
        {
            return [];
        }

        return team.Rules.Gates.Merge
            .Where(node => !decisions.TryGetValue(node, out var decision) || !Accepting.Contains(decision))
            .Select(node => decisions.TryGetValue(node, out var decision)
                ? $"{node} said '{decision}'"
                : $"{node} decided nothing")
            .ToList();
    }

    /// <summary>
    /// Takes the run's branches into the repository, where the team's gate
    /// says they may go and a person agrees.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Mechanical, and deliberately: no model decides this and none performs
    /// it. The coordinator reads what the gate's nodes decided, asks whoever
    /// is there, and then it is git's business. A conflict is not resolved
    /// here at all.
    /// </para>
    /// <para>
    /// Nothing is merged unless the run finished, the team names a gate, and
    /// every node in that gate handed back an accepting decision. Each of
    /// those is a reason a person would want to hear, so each is said.
    /// </para>
    /// </remarks>
    public async Task<IReadOnlyList<string>> RunAsync(
        RunContext run,
        JournalWriter journal,
        TeamRunRequest request,
        TeamDefinition team,
        string runId,
        string autonomy,
        ITeamConsole console,
        List<decimal> spent,
        CancellationToken ct)
    {
        var (ended, branches, decisions, warnings) = (run.Ended, run.Branches, run.Decisions, run.Warnings);
        var merged = new List<string>();

        if (branches.Count == 0)
        {
            return merged;
        }

        var left = string.Join(", ", branches.Values);

        // Delivered as one branch and a draft pull request, unless the team
        // asks to merge into the checkout or the run is already working in a
        // tree of its own - a queued run's worktree is its delivery branch,
        // and the queue opens its pull request.
        if (!RunDelivery.IntoCheckout(team) && await OwnCheckoutAsync(request, ct).ConfigureAwait(false) is { } primary)
        {
            await DeliverAsync(run, journal, request, team, runId, autonomy, console, primary, ct).ConfigureAwait(false);

            return merged;
        }

        if (!string.Equals(ended, "done", StringComparison.Ordinal))
        {
            warnings.Add($"Nothing was merged: the run ended {ended}. What the nodes committed is on {left}.");

            return merged;
        }

        var gate = team.Rules.Gates.Merge;

        if (gate.Count == 0)
        {
            warnings.Add(
                $"Nothing was merged: '{team.Name}' names no merge gate, and a change nobody is required to "
                + $"look at is not one this will land for you. It is on {left}.");

            return merged;
        }

        var missing = Ungated(team, branches, decisions);

        if (missing.Count > 0)
        {
            warnings.Add($"Nothing was merged: the gate needs {string.Join(" and ", gate)}, and {string.Join("; ", missing)}. It is on {left}.");
            await journal.WriteAsync("gate.refused", null, new { gate, decisions }, ct).ConfigureAwait(false);

            return merged;
        }

        if (_projects is null || _git is null)
        {
            warnings.Add($"Nothing was merged: this runner was built without a project service or git. It is on {left}.");

            return merged;
        }

        var resolution = await _projects.ResolveAsync(request.ProjectHandle, ct).ConfigureAwait(false);

        if (resolution.Failed || resolution.Value?.LocalPath is not { Length: > 0 } repository)
        {
            warnings.Add($"Nothing was merged: the project could not be resolved. It is on {left}.");

            return merged;
        }

        var state = await _git.GetStateAsync(repository, ct).ConfigureAwait(false);

        if (state.Failed)
        {
            warnings.Add($"Nothing was merged: {state.Error} It is on {left}.");

            return merged;
        }

        if (!state.Value!.IsClean)
        {
            // Merging into a tree somebody is working in would mix the run's
            // change with theirs, and untangling that is worse than waiting.
            warnings.Add(
                $"Nothing was merged: {repository} has uncommitted changes, and merging into a tree "
                + $"somebody is working in mixes their work with the run's. It is on {left}.");

            return merged;
        }

        var target = state.Value.Branch ?? "the current branch";

        foreach (var (node, branch) in branches)
        {
            await journal.WriteAsync("gate.opened", node, new { gate = "merge", branch, target }, ct).ConfigureAwait(false);

            // Autonomous has already been given the rules to follow and the
            // gate's nodes have agreed; anything else asks, because this is
            // the moment the run changes the repository somebody works in.
            var allowed = autonomy == "autonomous"
                || await console.ConfirmAsync($"Merge {branch} into {target}", GateKind.Merge, ct).ConfigureAwait(false);

            await journal.WriteAsync("gate.decided", node, new { gate = "merge", branch, allowed }, ct).ConfigureAwait(false);

            if (!allowed)
            {
                warnings.Add($"{branch} was not merged, because you said not to. It is still there.");

                continue;
            }

            var result = await _git.MergeAsync(repository, branch, ct).ConfigureAwait(false);

            if (result.Failed)
            {
                warnings.Add($"{branch} could not be merged: {result.Error}");
                await journal.WriteAsync("merge.failed", node, new { branch, error = result.Error }, ct).ConfigureAwait(false);

                continue;
            }

            if (!result.Value!.Merged)
            {
                await journal.WriteAsync("merge.conflicted", node, new { branch, result.Value.Conflicts }, ct).ConfigureAwait(false);

                // Back to whoever wrote it. The node still has its worktree,
                // it knows why it made the change, and it is better placed to
                // reconcile the two than a person reading a list of file
                // names afterwards.
                //
                // Once only. A node that cannot resolve its own conflict on a
                // second look will not on a third, and the person needs to
                // hear about it rather than watch it spend.
                var second = await ResolveAsync(
                    run, request, team, runId, node, branch, target, result.Value.Conflicts,
                    autonomy, repository, console, journal, warnings, spent, ct).ConfigureAwait(false);

                if (second is null)
                {
                    warnings.Add(
                        $"{branch} conflicts with {target} in {string.Join(", ", result.Value.Conflicts)}, so nothing "
                        + "was merged and the repository is as it was.");

                    continue;
                }

                if (!second.Merged)
                {
                    warnings.Add(
                        $"{branch} still conflicts with {target} in {string.Join(", ", second.Conflicts)}, after "
                        + $"{node} was asked to resolve it. Nothing was merged and the repository is as it was.");

                    await journal.WriteAsync("merge.conflicted", node, new { branch, conflicts = second.Conflicts, again = true }, ct)
                        .ConfigureAwait(false);

                    continue;
                }

                result = OperationResult<GitMerge>.Ok(second);
            }

            merged.Add(branch);

            // What the target now points at, so that whoever reads the run
            // afterwards can ask whether the merge has been pushed. Left out
            // rather than written as null when it cannot be read, so a journal
            // says nothing it does not know.
            var head = await _git.ResolveAsync(repository, "HEAD", ct).ConfigureAwait(false);

            await journal.WriteAsync(
                "merge.done",
                node,
                head.Succeeded
                    ? new { branch, target, result.Value!.FastForward, commit = head.Value }
                    : (object)new { branch, target, result.Value!.FastForward },
                ct).ConfigureAwait(false);

            console.Note(
                result.Value.FastForward
                    ? $"Merged {branch} into {target}, fast-forward."
                    : $"Merged {branch} into {target} with a merge commit.");

            await _tidy.RunAsync(run, journal, repository, branch, node, warnings, ct).ConfigureAwait(false);
        }

        return merged;
    }

    /// <summary>
    /// Asks the node that wrote a branch to reconcile it with the target, and
    /// tries the merge once more.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Null when nobody was asked: the node is not in the team any more, its
    /// role is gone, a person said no, or it came back without doing the
    /// work. The caller then reports the first conflict as it stands.
    /// </para>
    /// <para>
    /// The node is briefed under the same instance name, which resolves to
    /// the same branch and therefore the same worktree it was working in.
    /// It is a fresh session with no memory of the first one, so the brief
    /// has to carry everything: which branch, which target, which files.
    /// </para>
    /// </remarks>
    private async Task<GitMerge?> ResolveAsync(
        RunContext run,
        TeamRunRequest request,
        TeamDefinition team,
        string runId,
        string nodeName,
        string branch,
        string target,
        IReadOnlyList<string> conflicts,
        string autonomy,
        string repository,
        ITeamConsole console,
        JournalWriter journal,
        List<string> warnings,
        List<decimal> spent,
        CancellationToken ct)
    {
        if (!team.Nodes.TryGetValue(TeamRunner.BaseNode(nodeName), out var node)
            || request.Specialists.Find(node.Role) is not { } role)
        {
            return null;
        }

        var files = string.Join(", ", conflicts);

        var task =
            $"Your branch '{branch}' cannot be merged into '{target}': the two changed {files}. "
            + $"In your own worktree, merge '{target}' into '{branch}' and resolve every conflict, "
            + "keeping what both sides were trying to do. Do not change "
            + $"'{target}' itself, and do not merge your branch anywhere. Commit the resolution on "
            + "your own branch and report that commit.";

        if (!await TeamRunner.GateAsync(autonomy, console, $"Ask {nodeName} to resolve the conflict between {branch} and {target}", ct)
            .ConfigureAwait(false))
        {
            return null;
        }

        await journal.WriteAsync("conflict.briefed", nodeName, new { branch, target, conflicts }, ct).ConfigureAwait(false);

        var brief = TeamRunner.MakeBrief(
            runId, nodeName, team.Lead, node, role, task, conflicts,
            doneWhen: [$"'{branch}' merges into '{target}' with no conflict"],
            team, autonomy, request.OutwardAllowed ?? [], request.Specialists.Find,
            TeamDirectory(team.Name));

        var ask = new ReportRequest(nodeName, task, DeliverableKind.Commit);

        using var alone = new SemaphoreSlim(1, 1);

        var outcome = await _workers.RunOneAsync(
            run, journal, request, team, new Briefed(ask, node, role, brief), alone, ct).ConfigureAwait(false);

        warnings.AddRange(outcome.Warnings);
        spent.Add(outcome.Cost);

        if (outcome.Report is not { Status: ReportStatus.Done })
        {
            return null;
        }

        var again = await _git!.MergeAsync(repository, branch, ct).ConfigureAwait(false);

        if (again.Failed)
        {
            warnings.Add($"{branch} could not be merged after {nodeName} resolved it: {again.Error}");

            return null;
        }

        return again.Value;
    }

    /// <summary>
    /// The project's own checkout, where the run is working in it, or null
    /// where it is working in a linked worktree or cannot be resolved.
    /// </summary>
    /// <remarks>
    /// Asked of git's own list of worktrees, so a run given a tree with
    /// <c>--work-in</c> is told apart from one in the checkout without being
    /// told which it is.
    /// </remarks>
    private async Task<string?> OwnCheckoutAsync(TeamRunRequest request, CancellationToken ct)
    {
        if (_projects is null || _git is null)
        {
            return null;
        }

        var resolution = await _projects.ResolveAsync(request.ProjectHandle, ct).ConfigureAwait(false);

        if (resolution.Failed || resolution.Value?.LocalPath is not { Length: > 0 } repository)
        {
            return null;
        }

        var listed = await _git.ListWorktreesAsync(repository, ct).ConfigureAwait(false);

        if (listed.Failed)
        {
            return null;
        }

        var here = Path.GetFullPath(repository).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var tree = listed.Value!.FirstOrDefault(one => string.Equals(
            Path.GetFullPath(one.Path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), here, comparison));

        return tree is { IsPrimary: true } ? repository : null;
    }

    /// <summary>
    /// Hands the run's work over as one branch, and opens a draft pull
    /// request from it where the run finished and may.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The branch is made whatever the run's ending, in a tree of its own,
    /// so a run that failed still hands over what it built and the person's
    /// checkout is never touched. Only a run that finished with its gate
    /// satisfied goes further, because a pull request is the run saying the
    /// work is ready to be read.
    /// </para>
    /// <para>
    /// Pushing is outward. An autonomous run does it where it was given
    /// <c>git push</c>; any other run asks, with a no leaving the branch where
    /// it is. Either way, what was not done is said with the command that
    /// does it.
    /// </para>
    /// </remarks>
    private async Task DeliverAsync(
        RunContext run,
        JournalWriter journal,
        TeamRunRequest request,
        TeamDefinition team,
        string runId,
        string autonomy,
        ITeamConsole console,
        string repository,
        CancellationToken ct)
    {
        var warnings = run.Warnings;
        var branches = await _integrate.RunAsync(run, journal, ct).ConfigureAwait(false);

        if (branches.Count != 1)
        {
            warnings.Add(
                $"The run's work is on {string.Join(", ", branches)}, which could not be combined into one branch. "
                + "Open a pull request from each with: loadout team pr " + runId + " --node <node> --draft");

            return;
        }

        var branch = branches[0];
        var by = RunDelivery.Command(runId);

        await journal.WriteAsync(
            "delivery.ready", null, new { branch, from = run.Branches.Values.Distinct(StringComparer.Ordinal) }, ct)
            .ConfigureAwait(false);

        if (!string.Equals(run.Ended, "done", StringComparison.Ordinal))
        {
            warnings.Add($"The run ended {run.Ended}, so no pull request was opened. What it built is on {branch}: {by}");

            return;
        }

        if (Ungated(team, run.Branches, run.Decisions) is { Count: > 0 } missing)
        {
            warnings.Add(
                $"No pull request was opened: the gate needs {string.Join(" and ", team.Rules.Gates.Merge)}, and "
                + $"{string.Join("; ", missing)}. The work is on {branch}: {by}");
            await journal.WriteAsync("gate.refused", null, new { gate = team.Rules.Gates.Merge, run.Decisions }, ct)
                .ConfigureAwait(false);

            return;
        }

        if (_hosts is null)
        {
            warnings.Add($"The work is on {branch}. This runner cannot open pull requests: {by}");

            return;
        }

        var chosen = await _hosts.ForAsync(run.Slug.Length > 0 ? run.Slug : request.ProjectHandle, repository, ct)
            .ConfigureAwait(false);

        if (chosen.Failed)
        {
            warnings.Add($"The work is on {branch}. No pull request was opened: {chosen.Error}");

            return;
        }

        var host = chosen.Value!.Host;

        if (!host.OpensPullRequests)
        {
            warnings.Add($"The work is on {branch}. This project lands with local git, which has no pull requests: loadout pr merge {branch}");

            return;
        }

        if (await host.UnavailableAsync(repository, ct).ConfigureAwait(false) is { } cannot)
        {
            warnings.Add($"The work is on {branch}. No pull request was opened: {cannot} Then: {by}");

            return;
        }

        var what = $"Push {branch} and open a draft pull request";

        await journal.WriteAsync("gate.opened", null, new { gate = "deliver", branch }, ct).ConfigureAwait(false);

        var allowed = RunDelivery.MayPushUnasked(autonomy, request.OutwardAllowed)
            || (autonomy != "autonomous" && await console.ConfirmAsync(what, GateKind.Merge, ct).ConfigureAwait(false));

        await journal.WriteAsync("gate.decided", null, new { gate = "deliver", branch, allowed }, ct).ConfigureAwait(false);

        if (!allowed)
        {
            warnings.Add(
                autonomy == "autonomous"
                    ? $"The work is on {branch}. Nothing was pushed: this run was not given '{RunDelivery.Push}'. "
                      + $"A team allows it with outward_allowed_when_autonomous, and this machine with "
                      + $"'loadout config set team-outward-allowed'. Or by hand: {by}"
                    : $"The work is on {branch}, not pushed, because you said not to: {by}");

            return;
        }

        var pushed = await _git!.PushWithUpstreamAsync(repository, "origin", branch, ct).ConfigureAwait(false);

        if (pushed.Failed)
        {
            warnings.Add($"{branch} could not be pushed: {pushed.Error} Then: {by}");
            await journal.WriteAsync("delivery.failed", null, new { branch, error = pushed.Error }, ct).ConfigureAwait(false);

            return;
        }

        var opened = await host.OpenAsync(
            repository,
            new PullRequestOpening(
                branch,
                RunDelivery.Title(request.Goal, runId),
                RunDelivery.Body(
                    request.Goal, runId, team.Name, run.Final, run.Criteria, run.LastReadings,
                    [.. run.Branches.Values.Distinct(StringComparer.Ordinal)], run.Cost),
                Draft: true),
            ct).ConfigureAwait(false);

        if (opened.Failed)
        {
            warnings.Add($"{branch} was pushed, but the pull request could not be opened: {opened.Error} Then: {by}");
            await journal.WriteAsync("delivery.failed", null, new { branch, error = opened.Error }, ct).ConfigureAwait(false);

            return;
        }

        await journal.WriteAsync("delivery.opened", null, new { branch, pullRequest = opened.Value }, ct).ConfigureAwait(false);
        console.Note($"Opened a draft pull request from {branch}: {opened.Value}");
        warnings.Add($"Draft pull request: {opened.Value}");

        // The node trees have done their work: everything in them is on the
        // branch the pull request is from. Their branches stay, because a
        // branch git cannot see is merged is not one to delete.
        foreach (var node in run.Branches)
        {
            var trees = await _git.ListWorktreesAsync(repository, ct).ConfigureAwait(false);

            if (trees.Value?.FirstOrDefault(one => !one.IsPrimary && string.Equals(one.Branch, node.Value, StringComparison.Ordinal))
                is { } tree)
            {
                var removed = await _git.RemoveWorktreeAsync(repository, tree.Path, ct).ConfigureAwait(false);

                if (removed.Failed)
                {
                    warnings.Add($"The worktree at {tree.Path} was kept: {removed.Error}");
                }
            }
        }
    }

    // The same place TeamRunner keeps a team's work, worked out the same way.
    private string TeamDirectory(string team) =>
        Path.Combine(_paths.Paths.State, "teams", "work", TeamRunner.Slug(team));
}
