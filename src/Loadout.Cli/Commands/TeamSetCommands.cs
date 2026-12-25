using System.ComponentModel;
using Loadout.Cli.Infrastructure;
using Loadout.Core.Instructions;
using Loadout.Core.Projects;
using Loadout.Core.Teams;
using Loadout.Core.Workspace;
using Loadout.Models;
using Loadout.Models.Instructions;
using Loadout.Models.Results;
using Loadout.Models.Teams;
using Loadout.Tui;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Loadout.Cli.Commands;

/// <summary>
/// Changing one thing about a team of yours, checked before it is written.
/// </summary>
/// <remarks>
/// The file is still the thing, and still a person's: these change the value
/// asked for and leave every comment and every other line as it was. What they
/// add is that the change is read the way a run would read it first, so a role
/// that does not exist or a command that cannot be allowed is refused here
/// rather than found when the run starts.
/// </remarks>
public abstract class TeamChangeCommand<TSettings> : AsyncCommand<TSettings>
    where TSettings : TeamSettings
{
    private readonly ITeamCatalogue _teams;
    private readonly ISpecialistLibrary _library;
    private readonly IWorkspaceManager _workspace;
    private readonly IProjectService _projects;
    private readonly IAnsiConsole _console;

    /// <summary>What the command needs to find a team's file and check it.</summary>
    protected TeamChangeCommand(
        ITeamCatalogue teams,
        ISpecialistLibrary library,
        IWorkspaceManager workspace,
        IProjectService projects,
        IAnsiConsole console)
    {
        _teams = teams;
        _library = library;
        _workspace = workspace;
        _projects = projects;
        _console = console;
    }

    /// <summary>The change asked for: the new text, and what it was in a few words.</summary>
    protected abstract OperationResult<(string Text, string Said)> Change(TSettings settings, TeamDefinition team, string text);

    /// <summary>Changes the team's file, or says what would change.</summary>
    protected async Task<int> ApplyAsync(string name, TSettings settings, bool dryRun, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var output = new CommandOutput(_console, settings);

        var (catalogue, specialists, _) = await TeamLoading
            .LoadAsync(_teams, _library, _workspace, _projects, settings, ct)
            .ConfigureAwait(false);

        if (catalogue.Find(name) is not { } team)
        {
            return output.Fail($"No team named '{name}'. See what there is with: loadout team list", ExitCode.ProjectNotFound);
        }

        var path = catalogue.Source(team.Name);

        if (TeamFiles.Whyever(team.Name, catalogue.Origin(team.Name), path) is { } whyever)
        {
            return output.Fail(whyever, ExitCode.PolicyViolation);
        }

        string before;

        try
        {
            before = await File.ReadAllTextAsync(path!, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return output.Fail($"'{path}' could not be read: {ex.Message}");
        }

        var changed = Change(settings, team, before);

        if (changed.Failed)
        {
            return output.Fail(changed.Error!, ExitCode.InvalidArguments);
        }

        var (text, said) = changed.Value;

        // Read as a run would read it. What was already wrong with the team is
        // not this change's to answer for, or a broken team could never be mended
        // a field at a time.
        var problems = new List<RuleFinding>();

        if (TeamCatalogue.Parse(text, path!, problems) is not { } after)
        {
            return output.Fail($"Nothing was changed. {string.Join(" ", problems.Select(one => one.Detail))}", ExitCode.InvalidArguments);
        }

        var already = TeamCatalogue.Check(team, specialists, catalogue.Capabilities).Select(one => one.Detail).ToHashSet(StringComparer.Ordinal);
        var broken = TeamCatalogue.Check(after, specialists, catalogue.Capabilities)
            .Where(one => one.Severity == RuleFindingSeverity.Error && !already.Contains(one.Detail))
            .Select(one => one.Detail)
            .ToList();

        if (broken.Count > 0)
        {
            return output.Fail($"Nothing was changed. {string.Join(" ", broken)}", ExitCode.InvalidArguments);
        }

        var same = string.Equals(text, before, StringComparison.Ordinal);

        if (!dryRun && !same)
        {
            try
            {
                // Beside it and then over it, so nothing reading the team at
                // this moment finds half of one.
                var writing = path + ".writing";

                await File.WriteAllTextAsync(writing, text, ct).ConfigureAwait(false);
                File.Move(writing, path!, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return output.Fail($"'{path}' could not be written: {ex.Message}");
            }
        }

        var workspace = TeamRemoveCommand.InWorkspace(_workspace, path);

        if (output.IsJson)
        {
            output.WriteJson(new { team = team.Name, said, path, changed = !same, dryRun, workspaceChange = workspace && !same });

            return CommandOutput.Success();
        }

        if (same)
        {
            output.WriteLine("[dim]It says that already. Nothing was changed.[/]");

            return CommandOutput.Success();
        }

        output.WriteLine(dryRun
            ? $"[dim]Would change[/] {Markup.Escape(team.Name)}: {Markup.Escape(said)}"
            : $"[green]+[/] [bold]{Markup.Escape(team.Name)}[/]: {Markup.Escape(said)}");
        output.WriteLine($"  [dim]{Markup.Escape(path!)}[/]");

        if (dryRun)
        {
            output.WriteLine("[dim]Nothing was written.[/]");
        }
        else
        {
            output.WriteLine("[dim]A run already going keeps the team it started with.[/]");

            if (workspace)
            {
                output.WriteLine("[dim]Kept, and shared with your other machines, once saved with:[/] loadout workspace save");
            }
        }

        return CommandOutput.Success();
    }

    /// <summary>A change to one named field, said in words.</summary>
    protected static OperationResult<(string Text, string Said)> Result(OperationResult<string> changed, string said) =>
        changed.Failed
            ? OperationResult<(string, string)>.Fail(changed.Error!)
            : OperationResult<(string, string)>.Ok((changed.Value!, said));
}

/// <summary>Setting one field of a team.</summary>
[Description("Change one thing about a team you wrote: a rule, what it may run, or one of its nodes.")]
[CommandMeta(CommandCategory.Start,
    Intent = "team set change edit rule budget autonomy allow command model agent role delegates", Mutates = true)]
public sealed class TeamSetCommand(
    ITeamCatalogue teams, ISpecialistLibrary library, IWorkspaceManager workspace, IProjectService projects, IAnsiConsole console)
    : TeamChangeCommand<TeamSetCommand.Settings>(teams, library, workspace, projects, console)
{
    /// <summary>What to change, and to what.</summary>
    public sealed class Settings : TeamSettings
    {
        /// <summary>The team.</summary>
        [CommandArgument(0, "<team>")]
        [Description("The team, as 'team list' names it.")]
        public string Name { get; init; } = string.Empty;

        /// <summary>The field.</summary>
        [CommandArgument(1, "<field>")]
        [Description("What to change, such as budget, allow-on-request or nodes.reviewer.model.")]
        public string Field { get; init; } = string.Empty;

        /// <summary>The value, or every value of a list.</summary>
        [CommandArgument(2, "<value>")]
        [Description("What to change it to. A list is given whole, each one in quotes.")]
        public string[] Values { get; init; } = [];
    }

    /// <inheritdoc />
    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        ApplyAsync(settings.Name, settings, settings.DryRun, cancellationToken);

    /// <inheritdoc />
    protected override OperationResult<(string Text, string Said)> Change(Settings settings, TeamDefinition team, string text)
    {
        var field = TeamFields.Find(team, settings.Field);

        return field.Failed
            ? OperationResult<(string, string)>.Fail(field.Error!)
            : Result(
                TeamText.Set(text, field.Value!, settings.Values),
                $"{field.Value!.Name} is {string.Join(", ", settings.Values)}");
    }
}

/// <summary>Taking one field out of a team.</summary>
[Description("Take one thing out of a team you wrote, so it goes back to its default.")]
[CommandMeta(CommandCategory.Start, Intent = "team unset clear default remove rule", Mutates = true)]
public sealed class TeamUnsetCommand(
    ITeamCatalogue teams, ISpecialistLibrary library, IWorkspaceManager workspace, IProjectService projects, IAnsiConsole console)
    : TeamChangeCommand<TeamUnsetCommand.Settings>(teams, library, workspace, projects, console)
{
    /// <summary>What to take out.</summary>
    public sealed class Settings : TeamSettings
    {
        /// <summary>The team.</summary>
        [CommandArgument(0, "<team>")]
        [Description("The team, as 'team list' names it.")]
        public string Name { get; init; } = string.Empty;

        /// <summary>The field.</summary>
        [CommandArgument(1, "<field>")]
        [Description("What to take out, named as 'team set' names it.")]
        public string Field { get; init; } = string.Empty;
    }

    /// <inheritdoc />
    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        ApplyAsync(settings.Name, settings, settings.DryRun, cancellationToken);

    /// <inheritdoc />
    protected override OperationResult<(string Text, string Said)> Change(Settings settings, TeamDefinition team, string text)
    {
        var field = TeamFields.Find(team, settings.Field);

        return field.Failed
            ? OperationResult<(string, string)>.Fail(field.Error!)
            : Result(TeamText.Unset(text, field.Value!), $"{field.Value!.Name} is back to its default");
    }
}

/// <summary>Adding a node to a team.</summary>
[Description("Add a node to a team you wrote, playing a role, and let another node brief it.")]
[CommandMeta(CommandCategory.Start, Intent = "team node add agent member role worker", Mutates = true)]
public sealed class TeamNodeAddCommand(
    ITeamCatalogue teams, ISpecialistLibrary library, IWorkspaceManager workspace, IProjectService projects, IAnsiConsole console)
    : TeamChangeCommand<TeamNodeAddCommand.Settings>(teams, library, workspace, projects, console)
{
    /// <summary>The node to add.</summary>
    public sealed class Settings : TeamSettings
    {
        /// <summary>The team.</summary>
        [CommandArgument(0, "<team>")]
        [Description("The team, as 'team list' names it.")]
        public string Name { get; init; } = string.Empty;

        /// <summary>The node's name.</summary>
        [CommandArgument(1, "<node>")]
        [Description("What to call it. Lowercase and hyphenated, such as security-reviewer.")]
        public string Node { get; init; } = string.Empty;

        /// <summary>The role it plays.</summary>
        [CommandOption("--role <ROLE>")]
        [Description("The role it plays, such as role.reviewer. 'instructions list --kind role' names them.")]
        public string Role { get; init; } = string.Empty;

        /// <summary>The node that may ask for it.</summary>
        [CommandOption("--briefed-by <NODE>")]
        [Description("The node that may ask for it. The lead, unless you say.")]
        public string? BriefedBy { get; init; }
    }

    /// <inheritdoc />
    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        ApplyAsync(settings.Name, settings, settings.DryRun, cancellationToken);

    /// <inheritdoc />
    protected override OperationResult<(string Text, string Said)> Change(Settings settings, TeamDefinition team, string text)
    {
        // The name goes into a branch and a file, like a team's own.
        if (!TeamFiles.Names(settings.Node))
        {
            return OperationResult<(string, string)>.Fail(
                $"'{settings.Node}' cannot be a node's name. Lowercase letters, digits and hyphens, such as security-reviewer.");
        }

        if (team.Nodes.ContainsKey(settings.Node))
        {
            return OperationResult<(string, string)>.Fail($"Team '{team.Name}' already has a node called '{settings.Node}'.");
        }

        if (string.IsNullOrWhiteSpace(settings.Role))
        {
            return OperationResult<(string, string)>.Fail(
                "A node plays a role. Give it one with --role; 'loadout instructions list --kind role' names them.");
        }

        var by = settings.BriefedBy is { Length: > 0 } named ? named : team.Lead;

        if (!team.Nodes.TryGetValue(by, out var asks))
        {
            return OperationResult<(string, string)>.Fail(
                $"Team '{team.Name}' has no node called '{by}' to brief it. It has: {string.Join(", ", team.Nodes.Keys)}.");
        }

        var added = TeamText.AddNode(text, settings.Node, settings.Role.Trim());

        // A node nothing may ask for is never started.
        return Result(
            added.Failed ? added : TeamText.Set(
                added.Value!,
                TeamFields.Find(team, $"nodes.{by}.delegates").Value!,
                [.. asks.Delegates, settings.Node]),
            $"{settings.Node} plays {settings.Role.Trim()}, and {by} may ask for it");
    }
}

/// <summary>Taking a node out of a team.</summary>
[Description("Take a node out of a team you wrote, and out of what the others may ask for.")]
[CommandMeta(CommandCategory.Start, Intent = "team node remove agent member drop", Mutates = true)]
public sealed class TeamNodeRemoveCommand(
    ITeamCatalogue teams, ISpecialistLibrary library, IWorkspaceManager workspace, IProjectService projects, IAnsiConsole console)
    : TeamChangeCommand<TeamNodeRemoveCommand.Settings>(teams, library, workspace, projects, console)
{
    /// <summary>The node to take out.</summary>
    public sealed class Settings : TeamSettings
    {
        /// <summary>The team.</summary>
        [CommandArgument(0, "<team>")]
        [Description("The team, as 'team list' names it.")]
        public string Name { get; init; } = string.Empty;

        /// <summary>The node.</summary>
        [CommandArgument(1, "<node>")]
        [Description("The node to take out.")]
        public string Node { get; init; } = string.Empty;
    }

    /// <inheritdoc />
    public override Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken) =>
        ApplyAsync(settings.Name, settings, settings.DryRun, cancellationToken);

    /// <inheritdoc />
    protected override OperationResult<(string Text, string Said)> Change(Settings settings, TeamDefinition team, string text)
    {
        if (!team.Nodes.ContainsKey(settings.Node))
        {
            return OperationResult<(string, string)>.Fail(
                $"Team '{team.Name}' has no node called '{settings.Node}'. It has: {string.Join(", ", team.Nodes.Keys)}.");
        }

        if (settings.Node == team.Lead)
        {
            return OperationResult<(string, string)>.Fail(
                $"'{settings.Node}' leads team '{team.Name}'. Make another node the lead first: loadout team set {team.Name} lead <node>");
        }

        var changed = TeamText.RemoveNode(text, settings.Node);
        var lists = team.Nodes
            .Where(one => one.Key != settings.Node && one.Value.Delegates.Contains(settings.Node, StringComparer.Ordinal))
            .Select(one => (Field: $"nodes.{one.Key}.delegates", Left: one.Value.Delegates))
            .ToList();

        if (team.Rules.Gates.Merge.Contains(settings.Node, StringComparer.Ordinal))
        {
            // With nobody left to decide a merge there is no gate on one,
            // which is not something to arrive at by taking a node out.
            if (team.Rules.Gates.Merge.Count == 1)
            {
                return OperationResult<(string, string)>.Fail(
                    $"'{settings.Node}' is all that decides whether team '{team.Name}' merges. "
                    + $"Say who does first: loadout team set {team.Name} merge <node>");
            }

            lists.Add(("merge", team.Rules.Gates.Merge));
        }

        foreach (var (name, all) in lists)
        {
            if (changed.Failed)
            {
                break;
            }

            var field = TeamFields.Find(team, name).Value!;
            var left = all.Where(one => one != settings.Node).ToList();

            changed = left.Count > 0 ? TeamText.Set(changed.Value!, field, left) : TeamText.Unset(changed.Value!, field);
        }

        return Result(changed, $"{settings.Node} is out of the team");
    }
}
