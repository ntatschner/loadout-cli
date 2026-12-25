namespace Loadout.Core.Teams;

/// <summary>
/// Commands and tools a run's nodes may use without asking, said before the
/// run starts or while it is going, rather than agreed one question at a time.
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
public static partial class RunAllowances
{
    /// <summary>One command asked for and why it was not taken.</summary>
    public sealed record Refusal(string Asked, string Because);

    /// <summary>
    /// The rules for what was asked, and what was refused, in the order given.
    /// </summary>
    /// <remarks>
    /// A plain command - <c>git apply</c> - is a shell prefix: it allows that
    /// command with any arguments, as "don't ask again" does. A rule already
    /// written as <c>Bash(...)</c> or <c>PowerShell(...)</c> is kept as it is,
    /// and so is a tool, named alone or with what it may be pointed at.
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
                refused.Add(new Refusal(said, "it is not a shell command or a tool: write it as the command, such as git apply, or the tool, such as WebFetch"));
            }
        }

        return (rules, refused);
    }

    /// <summary>
    /// Which of the commands a lead asked for the team agreed to beforehand,
    /// as rules, and which it did not.
    /// </summary>
    /// <remarks>
    /// What is given is what was asked for, never the wider rule it falls
    /// under: a team that agreed to <c>npm install</c> and a lead that asked
    /// for one package comes to that package. Covered by whole words, so
    /// <c>npm install</c> agrees to nothing called <c>npm installer</c>.
    /// </remarks>
    /// <param name="agreed">The team's <c>allow_on_request</c>.</param>
    /// <param name="asked">What the lead's question names.</param>
    public static (IReadOnlyList<string> Rules, IReadOnlyList<string> Beyond) Within(
        IEnumerable<string>? agreed, IEnumerable<string>? asked)
    {
        var covering = Parse(agreed).Rules;
        var rules = new List<string>();
        var beyond = new List<string>();

        foreach (var one in asked ?? [])
        {
            if (string.IsNullOrWhiteSpace(one))
            {
                continue;
            }

            if (Parse([one]).Rules is [var rule] && covering.Any(wide => Covers(wide, rule)))
            {
                rules.Add(rule);
            }
            else
            {
                beyond.Add(one.Trim());
            }
        }

        return ([.. rules.Distinct(StringComparer.Ordinal)], beyond);
    }

    private static bool Covers(string wide, string rule)
    {
        if (string.Equals(wide, rule, StringComparison.Ordinal))
        {
            return true;
        }

        if (!wide.EndsWith(":*)", StringComparison.Ordinal))
        {
            return false;
        }

        var prefix = wide[..^3].TrimEnd();

        return rule.StartsWith(prefix, StringComparison.Ordinal) && rule.Length > prefix.Length && rule[prefix.Length] is (' ' or ':');
    }

    /// <summary>A refusal in a sentence, naming each command and why.</summary>
    public static string Explain(IReadOnlyList<Refusal> refused) =>
        string.Join(" ", refused.Select(one => $"'{one.Asked}' cannot be allowed: {one.Because}."));

    /// <summary>The rule a command or a tool comes to, or null where it is neither.</summary>
    /// <remarks>
    /// A tool is named as the agent names it: <c>WebFetch</c> for every use of
    /// it, or <c>WebFetch(https://learn.microsoft.com/*)</c> for some. An MCP
    /// tool is recognised so that it can be refused by name. Anything else is
    /// a shell command.
    /// </remarks>
    private static string? Rule(string said)
    {
        if (said.Contains('(', StringComparison.Ordinal) && said.EndsWith(')'))
        {
            var tool = said[..said.IndexOf('(', StringComparison.Ordinal)];

            return ToolName().IsMatch(tool) ? said : null;
        }

        if (ToolName().IsMatch(said) && !said.Contains(' ', StringComparison.Ordinal))
        {
            return said;
        }

        var words = said.EndsWith(":*", StringComparison.Ordinal) ? said[..^2].TrimEnd() : said;

        return $"Bash({words}:*)";
    }

    /// <summary>
    /// A tool's name: a capital and letters after it, as <c>WebFetch</c>, or an
    /// MCP tool's <c>mcp__server__tool</c>.
    /// </summary>
    [System.Text.RegularExpressions.GeneratedRegex("^([A-Z][A-Za-z0-9_]*|mcp__[A-Za-z0-9_-]+__[A-Za-z0-9_-]+)$")]
    private static partial System.Text.RegularExpressions.Regex ToolName();

    /// <summary>Why a rule cannot be allowed up front, or null where it can.</summary>
    private static string? Why(string rule)
    {
        var open = rule.IndexOf('(', StringComparison.Ordinal);
        var tool = open < 0 ? rule : rule[..open];

        // Handing work to an agent of the node's own making is never given,
        // by a role or by anybody, because what that agent may do is nothing
        // this run decided.
        if (tool is "Agent" or "Task")
        {
            return "a node never starts agents of its own";
        }

        // What an MCP server's tool does is the server's to say, and sending,
        // posting and publishing are all things one can do. A run's list is not
        // a way past the two keys outward actions need, so these are allowed
        // only by answering a node that asks, with the call in front of you.
        if (tool.StartsWith("mcp__", StringComparison.Ordinal))
        {
            return "an MCP tool can reach outside this machine, so allow it by answering when a node asks";
        }

        if (tool is not ("Bash" or "PowerShell"))
        {
            return null;
        }

        if (open < 0)
        {
            return "it allows every command";
        }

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
