using System.Globalization;
using System.Text.RegularExpressions;
using Loadout.Models.Results;
using Loadout.Models.Teams;

namespace Loadout.Core.Teams;

/// <summary>What a field of a team file holds, which is how its value is read and written.</summary>
public enum TeamFieldKind
{
    /// <summary>Words.</summary>
    Text,

    /// <summary>A whole number.</summary>
    Number,

    /// <summary>true or false.</summary>
    Flag,

    /// <summary>Several values.</summary>
    List,

    /// <summary>A figure in US dollars, or none for no cap.</summary>
    Money,

    /// <summary>Names with a value each, written <c>name=value</c>.</summary>
    Pairs,
}

/// <summary>One thing about a team that can be changed without opening its file.</summary>
/// <param name="Name">What the command calls it, such as <c>allow-on-request</c> or <c>nodes.reviewer.model</c>.</param>
/// <param name="Path">Where it is in the file.</param>
/// <param name="Kind">What it holds.</param>
/// <param name="Required">Whether a team cannot do without it.</param>
public sealed partial record TeamField(string Name, IReadOnlyList<string> Path, TeamFieldKind Kind, bool Required = false)
{
    /// <summary>A value as this field writes it in the file, or why it is not one.</summary>
    internal OperationResult<IReadOnlyList<string>> Written(IReadOnlyList<string> values)
    {
        if (Kind is not (TeamFieldKind.List or TeamFieldKind.Pairs) && values.Count != 1)
        {
            return OperationResult<IReadOnlyList<string>>.Fail($"'{Name}' holds one value. Put quotes round it if it has spaces in it.");
        }

        if (values.Count == 0 || values.Any(string.IsNullOrWhiteSpace))
        {
            return OperationResult<IReadOnlyList<string>>.Fail(
                $"'{Name}' was given nothing. To take it out of the file, use 'loadout team unset'.");
        }

        var one = values[0].Trim();

        return Kind switch
        {
            TeamFieldKind.List => Ok(values.Select(value => TeamText.Scalar(value.Trim()))),
            TeamFieldKind.Number => int.TryParse(one, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
                ? Ok([number.ToString(CultureInfo.InvariantCulture)])
                : OperationResult<IReadOnlyList<string>>.Fail($"'{Name}' is a whole number above zero, not '{one}'."),
            TeamFieldKind.Flag => one is "true" or "false"
                ? Ok([one])
                : OperationResult<IReadOnlyList<string>>.Fail($"'{Name}' is true or false, not '{one}'."),
            TeamFieldKind.Money => string.Equals(one, UsdCap.NoneWord, StringComparison.OrdinalIgnoreCase)
                ? Ok([UsdCap.NoneWord])
                : decimal.TryParse(one, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var usd) && usd > 0m
                    ? Ok([usd.ToString(CultureInfo.InvariantCulture)])
                    : OperationResult<IReadOnlyList<string>>.Fail(
                        $"'{Name}' is a figure in US dollars above zero, or '{UsdCap.NoneWord}' for no cap, not '{one}'."),
            TeamFieldKind.Pairs => Paired(values),
            _ => Ok([TeamText.Scalar(one)]),
        };
    }

    private OperationResult<IReadOnlyList<string>> Paired(IReadOnlyList<string> values)
    {
        var pairs = new List<(string Name, string Value)>();

        foreach (var value in values)
        {
            var at = value.IndexOf('=', StringComparison.Ordinal);
            var (name, said) = at < 0 ? (value.Trim(), string.Empty) : (value[..at].Trim(), value[(at + 1)..].Trim());

            if (!PairName().IsMatch(name) || said.Length == 0)
            {
                return OperationResult<IReadOnlyList<string>>.Fail($"'{Name}' takes name=value, such as department=engineering, not '{value}'.");
            }

            if (pairs.Any(one => one.Name == name))
            {
                return OperationResult<IReadOnlyList<string>>.Fail($"'{Name}' was given '{name}' twice.");
            }

            pairs.Add((name, said));
        }

        return Ok([$"{{{string.Join(", ", pairs.Select(one => $"{TeamText.Scalar(one.Name)}: {TeamText.Scalar(one.Value)}"))}}}"]);
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*$")]
    private static partial Regex PairName();

    private static OperationResult<IReadOnlyList<string>> Ok(IEnumerable<string> values) =>
        OperationResult<IReadOnlyList<string>>.Ok([.. values]);
}

/// <summary>The fields of a team file that a command can change.</summary>
/// <remarks>
/// Not its name, which is its file's; not <c>gates.outward</c>, which a team
/// file may only set to ask; and not its triggers, which only suggest rules a
/// person can add for any team with <c>loadout trigger add</c>. Nor
/// <c>stop_when</c> and <c>budget.wall_clock</c>: a run reads neither, and
/// offering to set one would promise a limit that is not there.
/// </remarks>
public static class TeamFields
{
    private static readonly TeamField[] Whole =
    [
        new("description", ["description"], TeamFieldKind.Text),
        new("goal", ["goal"], TeamFieldKind.Text),
        new("done-when", ["done_when"], TeamFieldKind.List),
        new("declarations", ["declarations"], TeamFieldKind.List),
        new("capabilities", ["capabilities"], TeamFieldKind.List),
        new("lead", ["lead"], TeamFieldKind.Text, Required: true),
        new("autonomy", ["rules", "autonomy"], TeamFieldKind.Text),
        new("budget", ["rules", "budget", "usd"], TeamFieldKind.Money),
        new("turns-per-node", ["rules", "budget", "turns_per_node"], TeamFieldKind.Number),
        new("allow", ["rules", "allow"], TeamFieldKind.List),
        new("allow-on-request", ["rules", "allow_on_request"], TeamFieldKind.List),
        new("merge", ["rules", "gates", "merge"], TeamFieldKind.List),
        new("outward-allowed-when-autonomous", ["rules", "gates", "outward_allowed_when_autonomous"], TeamFieldKind.List),
        new("deliver", ["rules", "gates", "deliver"], TeamFieldKind.Text),
        new("take-recommendation-after", ["rules", "take_recommendation_after"], TeamFieldKind.Text),
        new("on-timeout", ["rules", "on_timeout"], TeamFieldKind.Text),
        new("quiet-limit", ["rules", "quiet_limit"], TeamFieldKind.Text),
    ];

    private static readonly (string Name, TeamFieldKind Kind, bool Required)[] OfNode =
    [
        ("role", TeamFieldKind.Text, true),
        ("agent", TeamFieldKind.Text, false),
        ("model", TeamFieldKind.Text, false),
        ("delegates", TeamFieldKind.List, false),
        ("worktree", TeamFieldKind.Flag, false),
        ("parallel", TeamFieldKind.Number, false),
        ("parameters", TeamFieldKind.Pairs, false),
    ];

    /// <summary>Every field's name, a node's written with <c>&lt;node&gt;</c> for its name.</summary>
    public static IReadOnlyList<string> Names { get; } =
        [.. Whole.Select(one => one.Name), .. OfNode.Select(one => $"nodes.<node>.{one.Name}")];

    /// <summary>The field somebody named, or why there is none, for one team.</summary>
    /// <remarks>The file's own spelling, with underscores, is read as well as the command's.</remarks>
    public static OperationResult<TeamField> Find(TeamDefinition team, string? name)
    {
        ArgumentNullException.ThrowIfNull(team);

        var said = (name ?? string.Empty).Trim();
        var spelled = said.Replace('_', '-');

        if (Whole.FirstOrDefault(one => string.Equals(one.Name, spelled, StringComparison.OrdinalIgnoreCase)) is { } whole)
        {
            return OperationResult<TeamField>.Ok(whole);
        }

        if (spelled.ToLowerInvariant() is "wall-clock" or "stop-when")
        {
            return OperationResult<TeamField>.Fail(
                $"'{said}' does nothing: no run reads it. What stops one is its budget, turns-per-node, two rounds without progress, its lead, or you.");
        }

        if (said.StartsWith("nodes.", StringComparison.OrdinalIgnoreCase)
            && said.LastIndexOf('.') is var dot and > 6
            && said[6..dot] is var node
            && OfNode.FirstOrDefault(one => string.Equals(one.Name, said[(dot + 1)..], StringComparison.OrdinalIgnoreCase)) is { Name: { } part } field)
        {
            return team.Nodes.ContainsKey(node)
                ? OperationResult<TeamField>.Ok(new TeamField($"nodes.{node}.{part}", ["nodes", node, part], field.Kind, field.Required))
                : OperationResult<TeamField>.Fail(
                    $"Team '{team.Name}' has no node called '{node}'. It has: {string.Join(", ", team.Nodes.Keys)}.");
        }

        return OperationResult<TeamField>.Fail($"'{said}' is not something a team has. These are: {string.Join(", ", Names)}.");
    }
}
