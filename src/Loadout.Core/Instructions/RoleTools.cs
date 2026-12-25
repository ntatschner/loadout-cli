namespace Loadout.Core.Instructions;

/// <summary>
/// The tools a role gets from its posture, before its own frontmatter says
/// anything.
/// </summary>
/// <remarks>
/// <para>
/// Every role file used to carry its whole allow and deny list, and 23 hand
/// copies of one list drifted the way copies do. The fixer's probe looks for
/// the reproduction being run before and after, and its role could not run
/// anything. The release validator's probe looks for the suite, and the
/// reproducer's for something that failed, and neither could run a test.
/// The tagger was the one role with no deny for <c>git push</c>. Every one of
/// those was a line somebody forgot to copy.
/// </para>
/// <para>
/// So what follows from the posture is written once, here, and a role file
/// lists only how it differs. A role's own word beats the default in both
/// directions: a rule it allows is never denied by its mode, and a rule it
/// denies is never allowed by it. Deny still wins between the two finished
/// lists, as it always has.
/// </para>
/// <para>
/// A role with no mode, which is <c>role.member</c>, gets nothing: it is the
/// contract every node reports against, not a job. Nor does a role that says
/// <c>defaults: false</c>, whose list is narrower than any posture's on
/// purpose: the roles guarding the tool catalogue and the remedies.
/// </para>
/// <para>
/// A shell command that writes by its arguments - <c>cp</c>, <c>mkdir</c>,
/// <c>git apply</c> - is every implementing role's, and is held at the gate to
/// where a node's tree can be, as a file tool is.
/// </para>
/// </remarks>
public static class RoleTools
{
    /// <summary>What every node may do whatever its posture: read the tree and its history.</summary>
    private static readonly string[] Reading =
    [
        "Read",
        "Grep",
        "Glob",
        "Bash(git diff:*)",
        "Bash(git log:*)",
        "Bash(git status:*)",
        "Bash(git show:*)",
        "Bash(git rev-parse:*)",
        "Bash(git worktree list:*)",
        "Bash(pwd)",
        "Bash(ls)",
        "Bash(ls :*)",
        "Bash(cat :*)",
        "Bash(head :*)",
        "Bash(tail :*)",
        "Bash(wc :*)",
        "Bash(grep :*)",

        // At the end of a pipe, which is where a node reaches for them: run
        // 20261208-2338-4440's reviewer was refused "... | head". Bare, so
        // the options that write (sort -o) are not reached.
        "Bash(head)",
        "Bash(tail)",
        "Bash(wc)",
        "Bash(sort)",
        "Bash(sort -u)",
        "Bash(sort -n)",
        "Bash(sort -r)",
        "Bash(sort -rn)",
        "Bash(sort -nr)",
        "Bash(uniq)",
        "Bash(uniq -c)",
        "Bash(uniq -d)",
        "Bash(cmp :*)",
        "Bash(diff :*)",

        // The same, from four runs in December 2026 that were refused 106
        // calls. None of these writes a file or runs another program, which
        // is what keeps awk, xargs and find off the list.
        "Bash(cut :*)",
        "Bash(tr :*)",
        "Bash(stat :*)",
        "Bash(basename :*)",
        "Bash(dirname :*)",
        "Bash(realpath :*)",
        "Bash(which :*)",
        "Bash(command -v :*)",
        "Bash(date)",

        // Reading part of a file. Its script can write and run things too, so
        // it always comes to the gate, which reads the script, and allows
        // changing a file in place only where the role may edit one.
        "Bash(sed :*)",

        // What a loop or a condition is made of.
        "Bash(true)",
        "Bash(false)",
        "Bash(test :*)",
        "Bash([ :*)",
        "Bash(sleep :*)",
        "Bash(break)",
        "Bash(continue)",
        "Bash(exit)",
        "Bash(exit :*)",

        // Exactly these: a prefix would carry "git branch -a -D main" with it.
        "Bash(git branch)",
        "Bash(git branch -a)",
        "Bash(git branch -r)",
        "Bash(git branch --show-current)",
        "Bash(git branch --list)",
        "Bash(git branch -v)",
        "Bash(git branch -vv)",
        "Bash(git cat-file :*)",
        "Bash(git ls-files)",
        "Bash(git ls-files :*)",
        "Bash(git ls-tree :*)",
        "Bash(git merge-base :*)",
        "Bash(git rev-list :*)",
        "Bash(git blame :*)",

        // What the launcher already knows about this project, which every
        // brief tells a node to look up, and four nodes were refused.
        "Bash(loadout task show:*)",
        "Bash(loadout memory show:*)",
        "Bash(loadout memory find:*)",
        "Bash(loadout docs find:*)",
        "Bash(loadout instructions show:*)",
        "Bash(loadout instructions explain:*)",
        "Bash(loadout voice check:*)",
        "Bash(loadout team status:*)",

        // To print an exit code, which half of what one run's reviewer and
        // verifier were refused came down to. Echo into a file is judged as
        // a write, so this does not let a reading role write one.
        "Bash(echo)",
        "Bash(echo :*)",
    ];

    /// <summary>
    /// Building and testing, for the postures that prove something: a change
    /// made, a change judged, a cause found.
    /// </summary>
    /// <remarks>
    /// The toolchains a repository is most often built with, rather than only
    /// this one's: a team runs against whatever project it was pointed at, and
    /// a role that can only run <c>dotnet test</c> cannot verify anything else.
    /// </remarks>
    private static readonly string[] Proving =
    [
        "Bash(dotnet --version)",
        "Bash(dotnet --info)",
        "Bash(dotnet --list-sdks)",
        "Bash(dotnet --list-runtimes)",
        "Bash(dotnet restore:*)",
        "Bash(dotnet build:*)",
        "Bash(dotnet test:*)",
        "Bash(npm test:*)",
        "Bash(npm run test:*)",
        "Bash(npm run build:*)",
        "Bash(npm run check:*)",
        "Bash(npm run lint:*)",
        "Bash(npx vitest)",
        "Bash(npx vitest :*)",
        "Bash(cargo build:*)",
        "Bash(cargo test:*)",
        "Bash(go build:*)",
        "Bash(go test:*)",
        "Bash(go vet:*)",
        "Bash(pytest:*)",
        "Bash(python -m pytest:*)",
        "Bash(npm ci)",

        // To judge a change against where the base branch is now. Exactly
        // these: a refspec, "git fetch origin main:main", moves a branch.
        "Bash(git fetch)",
        "Bash(git fetch origin)",
        "Bash(git fetch -q origin)",
        "Bash(git fetch --quiet origin)",
        "Bash(git fetch --prune origin)",
    ];

    /// <summary>Changing files in the node's own tree.</summary>
    private static readonly string[] Editing = ["Edit", "Write", "MultiEdit"];

    /// <summary>
    /// Shell commands that change files in the node's own tree, for the
    /// postures that change it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Ten runs, one of them merged. The implementers were refused <c>git
    /// apply</c>, <c>git restore</c>, <c>mkdir</c> and <c>mv</c>, gave up at
    /// the first refusal as they are told to, and the leads reported failure.
    /// </para>
    /// <para>
    /// Each writes the files its arguments name, so none is handed to the
    /// agent to run unasked: every call comes to the gate, which reads the
    /// arguments and allows what lands where a node's tree can be
    /// (<see cref="Loadout.Core.Teams.NodePermissions.WritesByArguments"/>).
    /// Not <c>git stash</c>: the stash is shared by every tree of the
    /// repository, the person's checkout included.
    /// </para>
    /// </remarks>
    private static readonly string[] Changing =
    [
        "Bash(mkdir :*)",
        "Bash(touch :*)",
        "Bash(cp :*)",
        "Bash(mv :*)",
        "Bash(rm :*)",
        "Bash(git apply:*)",
        "Bash(git restore:*)",
        "Bash(git checkout -- :*)",
        "Bash(git mv:*)",
        "Bash(git rm:*)",

        // What package.json already names. Adding a package is a choice, and
        // is the team's to allow beforehand.
        "Bash(npm install)",
    ];

    /// <summary>Recording a change on the node's own branch.</summary>
    private static readonly string[] Committing = ["Bash(git add:*)", "Bash(git commit:*)"];

    /// <summary>
    /// What no node may do in any posture: change history, or reach past the
    /// machine. Merging and pushing are the run's and the person's.
    /// </summary>
    private static readonly string[] Rewriting =
    [
        "Bash(git push:*)",
        "Bash(git push --force:*)",
        "Bash(git rebase:*)",
        "Bash(git reset:*)",
        "Bash(git commit --amend:*)",
        "Bash(git branch -D:*)",
        "Bash(git tag -d:*)",
    ];

    /// <summary>One posture's defaults.</summary>
    private sealed record Posture(IReadOnlyList<string> Allow, IReadOnlyList<string> Deny);

    /// <summary>
    /// The five postures a role may name. The spelling is the mode
    /// specialists' own.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, Posture> Postures =
        new Dictionary<string, Posture>(StringComparer.OrdinalIgnoreCase)
        {
            // Writes a new document - a plan, a strategy, notes - and changes
            // nothing that is already there.
            ["advise"] = new([.. Reading, "Write"], [.. Rewriting, "Edit", "MultiEdit", .. Committing]),

            // Runs things to find out. Whether it may write a file to do so
            // is the role's to say: a reproducer writes one, a verifier none.
            ["investigate"] = new([.. Reading, .. Proving], [.. Rewriting, .. Committing]),

            // Changes the tree. Committing it is the deliverable's to say.
            ["implement"] = new([.. Reading, .. Proving, .. Editing, .. Changing], Rewriting),

            // Judges a change and makes none.
            ["review"] = new([.. Reading, .. Proving], [.. Rewriting, .. Editing, .. Committing]),

            // Delegates. A lead that edits is a lead doing a worker's job
            // with none of a worker's review.
            ["coordinate"] = new(Reading, [.. Rewriting, .. Editing, .. Committing]),
        };

    /// <summary>The postures that have defaults, for anything that wants to list them.</summary>
    public static IReadOnlyCollection<string> Modes => [.. Postures.Keys];

    /// <summary>
    /// A role's finished allow and deny lists: its posture's defaults with its
    /// own frontmatter laid over them.
    /// </summary>
    /// <param name="mode">The role's posture, or null for one with none.</param>
    /// <param name="deliverable">What its report carries; a commit brings <c>git add</c> and <c>git commit</c>.</param>
    /// <param name="allowed">What the role's own file allows.</param>
    /// <param name="denied">What the role's own file denies.</param>
    /// <remarks>
    /// A mode nothing here knows gets no defaults rather than a guess, and the
    /// role is exactly what its file says, which is what every role was before.
    /// </remarks>
    public static (IReadOnlyList<string> Allowed, IReadOnlyList<string> Denied) Compose(
        string? mode,
        string? deliverable,
        IReadOnlyList<string> allowed,
        IReadOnlyList<string> denied)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        ArgumentNullException.ThrowIfNull(denied);

        if (mode is null || !Postures.TryGetValue(mode, out var posture))
        {
            return (allowed, denied);
        }

        IEnumerable<string> defaults = posture.Allow;

        if (string.Equals(deliverable, "commit", StringComparison.OrdinalIgnoreCase))
        {
            defaults = defaults.Concat(Committing);
        }

        // Ordinal, as the gate matches: a role naming a rule in other words
        // has named a different rule, and gets both.
        var allow = defaults.Where(rule => !denied.Contains(rule, StringComparer.Ordinal))
            .Concat(allowed)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // A posture's deny never reaches what the role itself allows, nor
        // what its deliverable needs: a commit role in a posture that denied
        // committing would be a role that cannot deliver.
        var deny = posture.Deny.Where(rule => !allow.Contains(rule, StringComparer.Ordinal))
            .Concat(denied)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return (allow, deny);
    }
}
