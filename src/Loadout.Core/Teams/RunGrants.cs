using System.Text.Json;
using System.Text.Json.Nodes;

namespace Loadout.Core.Teams;

/// <summary>One "don't ask again" a person gave a role during a run, and still in force.</summary>
/// <param name="Role">
/// The role it was given to, which every node of that role shares, or
/// <see cref="RunGrants.EveryRole"/> where it was given to every role.
/// </param>
/// <param name="Rule">The rule as stored and matched, such as <c>Bash(git status:*)</c>.</param>
/// <param name="Said">The rule in words, as the question offered it.</param>
/// <param name="At">When it was given, or null for one written before that was kept.</param>
public sealed record RunGrant(string Role, string Rule, string Said, DateTimeOffset? At);

/// <summary>
/// What a person agreed to during a run, read and taken back.
/// </summary>
/// <remarks>
/// <para>
/// Each role's agreements are one file in the run's directory, appended a line
/// at a time because two nodes of one role can be answered at once, in two
/// processes. Taking one back is appended too, rather than rewriting the file,
/// so a revoke and an agreement made at the same moment cannot lose each
/// other. The file is read in order: a later line wins.
/// </para>
/// <para>
/// A line is a JSON string - the rule, from builds before anything else was
/// kept - or an object naming the rule agreed or revoked, with the role and the
/// time. Both are read, so a run written by an older build still lists.
/// </para>
/// <para>
/// A revoke reaches a node still running at its next call: the permission
/// server reads this file on every question and never tells the agent to
/// remember an answer itself.
/// </para>
/// </remarks>
public static class RunGrants
{
    private const string Prefix = "agreed-";
    private const string Suffix = ".jsonl";

    /// <summary>
    /// The role a grant for every role in the run is given to. Not a name a
    /// team can give a role, since a role is a specialist's id.
    /// </summary>
    public const string EveryRole = "*";

    /// <summary>A role as a person reads it: "every role" for <see cref="EveryRole"/>.</summary>
    public static string Named(string role) => role == EveryRole ? "every role" : role;

    /// <summary>
    /// The rules in force for one role's nodes: its own, then those given to
    /// every role, each once.
    /// </summary>
    /// <remarks>
    /// Kept apart from <see cref="For"/>, which is one role's file alone,
    /// because a revoke is written to the file the grant came from: taking
    /// back an every-role grant under one role's name would write it where it
    /// takes nothing back.
    /// </remarks>
    public static IReadOnlyList<string> InForce(string directory, string role)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(role);

        return role == EveryRole
            ? For(directory, role)
            : [.. For(directory, role).Concat(For(directory, EveryRole)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Every grant still in force in a run, by role then in the order given.</summary>
    public static IReadOnlyList<RunGrant> In(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);

        try
        {
            if (!Directory.Exists(directory))
            {
                return [];
            }

            return
            [
                .. Directory
                    .EnumerateFiles(directory, Prefix + "*" + Suffix)
                    .Order(StringComparer.Ordinal)
                    .SelectMany(Read),
            ];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The rules in force for one role, in the order given.</summary>
    public static IReadOnlyList<string> For(string directory, string role)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(role);

        return [.. Read(Path.Combine(directory, NodePermissions.AgreedFileName(role))).Select(one => one.Rule)];
    }

    /// <summary>Records that a person agreed to a rule for one role, for the rest of the run.</summary>
    public static void Agree(string directory, string role, string rule, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(rule);

        Append(directory, role, new JsonObject { ["rule"] = rule, ["role"] = role, ["at"] = at });
    }

    /// <summary>
    /// Takes back a rule given to one role, so its next call like it is asked
    /// about again. False, and nothing written, where the rule is not in force.
    /// </summary>
    public static bool Revoke(string directory, string role, string rule, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(rule);

        if (!For(directory, role).Contains(rule, StringComparer.Ordinal))
        {
            return false;
        }

        Append(directory, role, new JsonObject { ["revoked"] = rule, ["role"] = role, ["at"] = at });

        return true;
    }

    private static void Append(string directory, string role, JsonObject line)
    {
        Directory.CreateDirectory(directory);

        File.AppendAllText(
            Path.Combine(directory, NodePermissions.AgreedFileName(role)),
            line.ToJsonString() + "\n");
    }

    private static List<RunGrant> Read(string path)
    {
        // The role as the file names it, for lines that do not say: a role's
        // file name is the role with anything unsafe in a path replaced, so
        // for every role a team defines it is the role itself.
        var name = Path.GetFileName(path);
        var fallback = name.Length > Prefix.Length + Suffix.Length
            ? name[Prefix.Length..^Suffix.Length]
            : name;

        var standing = new List<RunGrant>();

        try
        {
            if (!File.Exists(path))
            {
                return standing;
            }

            foreach (var line in File.ReadAllLines(path))
            {
                if (line.Length == 0)
                {
                    continue;
                }

                JsonNode? node;

                try
                {
                    node = JsonNode.Parse(line);
                }
                catch (JsonException)
                {
                    // Half a line from a write in progress. The next read
                    // has it whole.
                    continue;
                }

                if (node is JsonValue value && value.TryGetValue<string>(out var bare) && bare.Length > 0)
                {
                    Add(standing, new RunGrant(fallback, bare, AskWording.Rule(bare), null));
                }
                else if (node is JsonObject entry)
                {
                    var role = Text(entry, "role") ?? fallback;
                    var at = Time(entry);

                    if (Text(entry, "rule") is { } agreed)
                    {
                        Add(standing, new RunGrant(role, agreed, AskWording.Rule(agreed), at));
                    }
                    else if (Text(entry, "revoked") is { } revoked)
                    {
                        standing.RemoveAll(one => string.Equals(one.Rule, revoked, StringComparison.Ordinal));
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Nothing agreed is the safe reading: the call is asked about
            // again rather than allowed on a file nobody could read.
            return [];
        }

        return standing;
    }

    // Agreeing twice to one rule keeps the first: the list says when it was
    // first allowed, and one revoke takes it away.
    private static void Add(List<RunGrant> standing, RunGrant grant)
    {
        if (!standing.Exists(one => string.Equals(one.Rule, grant.Rule, StringComparison.Ordinal)))
        {
            standing.Add(grant);
        }
    }

    private static string? Text(JsonObject entry, string name) =>
        entry[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    private static DateTimeOffset? Time(JsonObject entry) =>
        entry["at"] is JsonValue value
        && value.TryGetValue<string>(out var text)
        && DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var at)
            ? at
            : null;
}
