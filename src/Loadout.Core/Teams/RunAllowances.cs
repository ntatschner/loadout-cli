namespace Loadout.Core.Teams;

/// <summary>
/// Commands a run's nodes may run without asking, said before the run starts
/// rather than agreed one question at a time.
/// </summary>
/// <remarks>
/// <para>
/// Until this, a command a role does not cover reached a person as a question,
/// and "yes, don't ask again" was the only way to widen a run. An autonomous
/// run asks nobody, so it could never be widened at all: its node was refused,
/// and the run stopped.
/// </para>
/// <para>
/// Each one becomes the same grant that answer makes, for every role in the
/// team, so the run's page lists it and it can be taken back the same way. A
/// grant is still held to the role's deny list and to its write scope, so this
/// widens what a node may run, never where it may write.
/// </para>
/// </remarks>
public static class RunAllowances
{
    /// <summary>One command asked for and why it was not taken.</summary>
    public sealed record Refusal(string Asked, string Because);

    /// <summary>
    /// The rules for what was asked, and what was refused, in the order given.
    /// </summary>
    /// <remarks>
    /// A plain command - <c>git apply</c> - is a shell prefix: it allows that
    /// command with any arguments, as "don't ask again" does. A rule already
    /// written as <c>Bash(...)</c> or <c>PowerShell(...)</c> is kept as it is.
    /// </remarks>
    public static (IReadOnlyList<string> Rules, IReadOnlyList<Refusal> Refused) Parse(IEnumerable<string>? asked)
    {
        var rules = new List<string>();
        var refused = new List<Refusal>();

        foreach (var one in asked ?? [])
        {
            var said = (one ?? string.Empty).Trim();

            if (said.Length == 0)
            {
                continue;
            }

            if (Rule(said) is { } rule)
            {
                if (Why(rule) is { } because)
                {
                    refused.Add(new Refusal(said, because));
                }
                else if (!rules.Contains(rule, StringComparer.Ordinal))
                {
                    rules.Add(rule);
                }
            }
            else
            {
                refused.Add(new Refusal(said, "it is not a shell command: write it as the command, such as git apply"));
            }
        }

        return (rules, refused);
    }

    /// <summary>A refusal in a sentence, naming each command and why.</summary>
    public static string Explain(IReadOnlyList<Refusal> refused) =>
        string.Join(" ", refused.Select(one => $"'{one.Asked}' cannot be allowed: {one.Because}."));

    /// <summary>The rule a command comes to, or null where it names another tool.</summary>
    private static string? Rule(string said)
    {
        foreach (var tool in (string[])["Bash", "PowerShell"])
        {
            if (said.StartsWith(tool + "(", StringComparison.Ordinal) && said.EndsWith(')'))
            {
                return said;
            }
        }

        if (said.Contains('(', StringComparison.Ordinal) && said.EndsWith(')') && char.IsUpper(said[0]))
        {
            return null;
        }

        var words = said.EndsWith(":*", StringComparison.Ordinal) ? said[..^2].TrimEnd() : said;

        return $"Bash({words}:*)";
    }

    /// <summary>Why a rule cannot be allowed up front, or null where it can.</summary>
    private static string? Why(string rule)
    {
        var open = rule.IndexOf('(', StringComparison.Ordinal);
        var tool = rule[..open];
        var words = rule[(open + 1)..^1];

        if (words.EndsWith(":*", StringComparison.Ordinal))
        {
            words = words[..^2];
        }
        else if (words.EndsWith('*'))
        {
            words = words[..^1];
        }

        words = words.Trim();

        if (words.Length == 0)
        {
            return "it allows every command";
        }

        // A prefix covers that command and nothing chained after it, the same
        // as a grant given by answering; one written with the chain in it would
        // be agreement to the chain.
        if (NodePermissions.Parts(NodePermissions.Literal(words)) is not { Count: 1 })
        {
            return "it chains commands, and each would need allowing on its own";
        }

        // Outward actions have their own two keys: the team asks with
        // outward_allowed_when_autonomous and this machine agrees with
        // team-outward-allowed. A run's own list is not a third way in.
        if (AskWording.Flags(tool, words).Contains(AskWording.Pushes))
        {
            return "it reaches outside this machine, which a team allows with outward_allowed_when_autonomous";
        }

        return null;
    }
}
