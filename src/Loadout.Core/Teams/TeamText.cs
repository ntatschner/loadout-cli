using System.Text;
using System.Text.RegularExpressions;
using Loadout.Models.Results;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Loadout.Core.Teams;

/// <summary>
/// Changes one thing in a team file's text and leaves the rest as it was
/// written.
/// </summary>
/// <remarks>
/// <para>
/// A team file is something a person writes, with comments saying why, so it is
/// never read into an object and written out again: that would lose every
/// comment and put the keys in another order. The text is parsed only to find
/// where the one value sits, and that much of it is replaced.
/// </para>
/// <para>
/// Whatever was done is then read back and compared with what was there. A
/// change that touched anything but what was asked for is refused, so a file
/// written in a way this does not follow is left for a person to edit.
/// </para>
/// </remarks>
public static partial class TeamText
{
    /// <summary>Puts a value where the path says, adding what is missing on the way to it.</summary>
    /// <param name="text">The file.</param>
    /// <param name="field">What to change.</param>
    /// <param name="values">What to change it to: one value, or several for a list.</param>
    public static OperationResult<string> Set(string text, TeamField field, IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(values);

        var written = field.Written(values);

        return written.Failed
            ? OperationResult<string>.Fail(written.Error!)
            : Change(text, [field.Path], root => Put(root, field.Path, written.Value!, field.Kind == TeamFieldKind.List));
    }

    /// <summary>Takes a field out of the file, so the team goes back to its default.</summary>
    public static OperationResult<string> Unset(string text, TeamField field)
    {
        ArgumentNullException.ThrowIfNull(field);

        return field.Required
            ? OperationResult<string>.Fail($"A team cannot do without '{field.Name}'. Set it to something else instead.")
            : Change(text, [field.Path], root => Take(root, field.Path));
    }

    /// <summary>Adds a node playing a role, at the end of the team's nodes.</summary>
    public static OperationResult<string> AddNode(string text, string name, string role) =>
        Change(text, [["nodes", name]], root => Put(root, ["nodes", name, "role"], [Scalar(role)], list: false));

    /// <summary>Takes a node out of the team.</summary>
    public static OperationResult<string> RemoveNode(string text, string name) =>
        Change(text, [["nodes", name]], root => Take(root, ["nodes", name]));

    /// <summary>A value as one YAML word, in quotes where it would otherwise read as something else.</summary>
    internal static string Scalar(string value) =>
        PlainWord().IsMatch(value) && !Special().IsMatch(value)
            ? value
            : "\"" + value
                .Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("\"", "\\\"", StringComparison.Ordinal)
                .ReplaceLineEndings("\\n")
                .Replace("\t", "\\t", StringComparison.Ordinal) + "\"";

    /// <summary>One replacement in the text.</summary>
    private readonly record struct Splice(int From, int To, string With);

    /// <summary>The file being changed: its text, and what it parsed to.</summary>
    private sealed record Document(string Text, YamlMappingNode Root);

    private static OperationResult<string> Change(
        string text, IReadOnlyList<IReadOnlyList<string>> touched, Func<Document, IReadOnlyList<Splice>?> how)
    {
        ArgumentNullException.ThrowIfNull(text);

        var windows = text.Contains("\r\n", StringComparison.Ordinal);
        var plain = text.ReplaceLineEndings("\n");

        if (Read(plain) is not { } before)
        {
            return OperationResult<string>.Fail("The file could not be read as a team, so nothing in it was changed. Open it with 'loadout team edit'.");
        }

        if (how(new Document(plain, before)) is not { } splices)
        {
            return ByHand();
        }

        var changed = new StringBuilder(plain);

        foreach (var splice in splices.OrderByDescending(one => one.From))
        {
            changed.Remove(splice.From, splice.To - splice.From).Insert(splice.From, splice.With);
        }

        var result = changed.ToString();

        // Everything but what was asked for has to read exactly as it did.
        if (Read(result) is not { } after
            || !Without(before, touched).SequenceEqual(Without(after, touched), StringComparer.Ordinal))
        {
            return ByHand();
        }

        return OperationResult<string>.Ok(windows ? result.ReplaceLineEndings("\r\n") : result);
    }

    private static OperationResult<string> ByHand() =>
        OperationResult<string>.Fail(
            "The file is written in a way this cannot change without touching something else. Open it with 'loadout team edit'.");

    private static YamlMappingNode? Read(string text)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(text));

            return stream.Documents is [{ RootNode: YamlMappingNode root }] ? root : null;
        }
        catch (YamlException)
        {
            return null;
        }
    }

    /// <summary>Every value in the file as "path = value", leaving out what is under the paths given.</summary>
    /// <remarks>A mapping that holds nothing else is left out as well: one made for the value, or left empty by it.</remarks>
    private static List<string> Without(YamlNode root, IReadOnlyList<IReadOnlyList<string>> paths)
    {
        var said = paths.Select(path => string.Join('\u001f', path)).ToList();
        var lines = new List<string>();

        void Walk(YamlNode node, string at)
        {
            if (said.Any(one => at == one || at.StartsWith(one + '\u001f', StringComparison.Ordinal)))
            {
                return;
            }

            switch (node)
            {
                case YamlMappingNode map:
                    foreach (var (key, value) in map.Children)
                    {
                        var name = (key as YamlScalarNode)?.Value ?? key.ToString();

                        Walk(value, at.Length == 0 ? name : at + '\u001f' + name);
                    }

                    break;

                case YamlSequenceNode list:
                    for (var i = 0; i < list.Children.Count; i++)
                    {
                        Walk(list.Children[i], $"{at}\u001f[{i}]");
                    }

                    lines.Add($"{at} # {list.Children.Count}");

                    break;

                default:
                    lines.Add($"{at} = {(node as YamlScalarNode)?.Value}");

                    break;
            }
        }

        Walk(root, string.Empty);
        lines.Sort(StringComparer.Ordinal);

        // An empty scalar where a mapping was to be, 'budget:' alone, says nothing.
        return [.. lines.Where(line => !paths.Any(path => IsEmptyParent(line, path)))];
    }

    private static bool IsEmptyParent(string line, IReadOnlyList<string> path) =>
        Enumerable.Range(1, Math.Max(0, path.Count - 1)).Any(count => line == string.Join('\u001f', path.Take(count)) + " = ");

    private static (YamlScalarNode Key, YamlNode Value)? Child(YamlMappingNode map, string name)
    {
        foreach (var (key, value) in map.Children)
        {
            if (key is YamlScalarNode scalar && scalar.Value == name)
            {
                return (scalar, value);
            }
        }

        return null;
    }

    private static bool IsFlow(YamlNode node) =>
        node is YamlMappingNode { Style: MappingStyle.Flow } or YamlSequenceNode { Style: SequenceStyle.Flow };

    private static bool IsEmpty(YamlNode node) =>
        node is YamlScalarNode { Style: ScalarStyle.Plain, Value: null or "" };

    private static int At(Mark mark) => (int)mark.Index;

    /// <summary>Where a node's own text ends, past none of the space or comments after it.</summary>
    private static int End(string text, YamlScalarNode key, YamlNode node)
    {
        if (IsEmpty(node))
        {
            return Colon(text, key) + 1;
        }

        var end = node switch
        {
            YamlMappingNode { Style: not MappingStyle.Flow } map when map.Children.Count > 0 =>
                map.Children.Max(one => End(text, (YamlScalarNode)one.Key, one.Value)),
            YamlSequenceNode { Style: not SequenceStyle.Flow } list when list.Children.Count > 0 =>
                list.Children.Max(one => End(text, key, one)),
            YamlMappingNode or YamlSequenceNode => Bracketed(text, At(node.Start)),
            _ => At(node.End),
        };

        while (end > 0 && end <= text.Length && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return end;
    }

    /// <summary>
    /// Past the bracket that closes the one at or after a place. The parser
    /// says where a bracketed value starts and not where it ends.
    /// </summary>
    private static int Bracketed(string text, int from)
    {
        var open = 0;
        char? quote = null;

        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];

            if (quote is not null)
            {
                if (c == '\\' && quote == '"')
                {
                    i++;
                }
                else if (c == quote)
                {
                    quote = null;
                }
            }
            else if (c is ('"' or '\'') && !char.IsLetterOrDigit(text[Math.Max(0, i - 1)]))
            {
                quote = c;
            }
            else if (c is '[' or '{')
            {
                open++;
            }
            else if (c is (']' or '}') && --open == 0)
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    private static int Colon(string text, YamlScalarNode key) => text.IndexOf(':', At(key.End));

    /// <summary>Where the line after this one starts, or the end of the text.</summary>
    private static int NextLine(string text, int at)
    {
        var end = text.IndexOf('\n', at);

        return end < 0 ? text.Length : end + 1;
    }

    private static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;

    private static string Flow(IReadOnlyList<string> values, bool list) =>
        list ? $"[{string.Join(", ", values)}]" : values[0];

    private static IReadOnlyList<Splice>? Put(Document file, IReadOnlyList<string> path, IReadOnlyList<string> values, bool list)
    {
        var (text, map) = (file.Text, file.Root);

        for (var depth = 0; ; depth++)
        {
            if (Child(map, path[depth]) is not { } child)
            {
                return Added(text, map, path.Skip(depth).ToList(), Flow(values, list));
            }

            var last = depth == path.Count - 1;

            if (!last && child.Value is YamlMappingNode { Children.Count: > 0 } inside)
            {
                map = inside;

                continue;
            }

            if (!last && !IsEmpty(child.Value) && child.Value is not YamlMappingNode)
            {
                return null;
            }

            if (last && list && child.Value is YamlSequenceNode { Style: not SequenceStyle.Flow, Children.Count: > 0 } items)
            {
                return Relisted(text, child.Key, items, values);
            }

            // Written again whole, so a comment inside it would be lost.
            if (last && child.Value is YamlMappingNode { Style: not MappingStyle.Flow, Children.Count: > 0 }
                && text[Colon(text, child.Key)..End(text, child.Key, child.Value)].Contains('#', StringComparison.Ordinal))
            {
                return null;
            }

            // The value, or nested in braces where what holds it was empty.
            var rest = path.Skip(depth + 1).Reverse().Aggregate(Flow(values, list), (inner, key) => $"{{{Scalar(key)}: {inner}}}");
            var colon = Colon(text, child.Key);

            return colon < 0 ? null : [new Splice(colon + 1, End(text, child.Key, child.Value), " " + rest)];
        }
    }

    /// <summary>A key that was not there, put after the last one beside it.</summary>
    private static Splice[]? Added(string text, YamlMappingNode map, List<string> path, string value)
    {
        if (map.Children.Count == 0)
        {
            return null;
        }

        var (lastKey, lastValue) = map.Children.Last();
        var end = End(text, (YamlScalarNode)lastKey, lastValue);

        if (IsFlow(map))
        {
            var nested = path.Skip(1).Reverse().Aggregate(value, (inner, key) => $"{{{Scalar(key)}: {inner}}}");

            return [new Splice(end, end, $", {Scalar(path[0])}: {nested}")];
        }

        var first = At(map.Children.First().Key.Start);
        var indent = first - LineStart(text, first);
        var lines = new StringBuilder();

        for (var i = 0; i < path.Count; i++)
        {
            lines.Append(' ', indent + (2 * i)).Append(Scalar(path[i])).Append(':')
                .Append(i == path.Count - 1 ? " " + value : string.Empty).Append('\n');
        }

        var at = NextLine(text, end);

        return [new Splice(at, at, (at > 0 && text[at - 1] != '\n' ? "\n" : string.Empty) + lines)];
    }

    /// <summary>
    /// A list with an item on each line, changed an item at a time, so the
    /// comment beside one that stays is kept.
    /// </summary>
    private static Splice[] Relisted(string text, YamlScalarNode key, YamlSequenceNode items, IReadOnlyList<string> values)
    {
        var wanted = values.ToList();
        var splices = new List<Splice>();
        var kept = new List<string>();
        var first = LineStart(text, At(items.Children[0].Start));
        var dash = text.IndexOf('-', first);

        foreach (var item in items.Children)
        {
            var value = item is YamlScalarNode scalar ? Scalar(scalar.Value ?? string.Empty) : null;

            if (value is not null && wanted.Contains(value, StringComparer.Ordinal) && !kept.Contains(value, StringComparer.Ordinal))
            {
                kept.Add(value);
            }
            else
            {
                splices.Add(new Splice(LineStart(text, At(item.Start)), NextLine(text, End(text, key, item)), string.Empty));
            }
        }

        // In another order, or with none left, it is written again.
        if (kept.Count == 0 || !kept.SequenceEqual(wanted.Take(kept.Count), StringComparer.Ordinal))
        {
            return [new Splice(Colon(text, key) + 1, End(text, key, items), " " + Flow(values, list: true))];
        }

        var after = NextLine(text, End(text, key, items));
        var more = string.Concat(wanted.Skip(kept.Count).Select(value => $"{text[first..dash]}- {value}\n"));

        if (more.Length > 0)
        {
            splices.Add(new Splice(after, after, (text[after - 1] != '\n' ? "\n" : string.Empty) + more));
        }

        return [.. splices];
    }

    private static IReadOnlyList<Splice>? Take(Document file, IReadOnlyList<string> path)
    {
        var (text, map) = (file.Text, file.Root);
        var chain = new List<(YamlMappingNode Map, YamlScalarNode Key, YamlNode Value)>();

        foreach (var name in path)
        {
            if (map is null || Child(map, name) is not { } child)
            {
                return [];
            }

            chain.Add((map, child.Key, child.Value));
            map = (child.Value as YamlMappingNode)!;
        }

        // What held only this goes with it: 'budget:' with nothing under it
        // would read as a budget that is nothing, not as none given.
        var at = chain.Count - 1;

        while (at > 0 && chain[at].Map.Children.Count == 1)
        {
            at--;
        }

        var (holder, key, value) = chain[at];
        var end = End(text, key, value);

        if (!IsFlow(holder))
        {
            return [new Splice(LineStart(text, At(key.Start)), NextLine(text, end), string.Empty)];
        }

        var start = At(key.Start);
        var comma = end;

        while (comma < text.Length && char.IsWhiteSpace(text[comma]))
        {
            comma++;
        }

        if (comma < text.Length && text[comma] == ',')
        {
            comma++;

            while (comma < text.Length && text[comma] == ' ')
            {
                comma++;
            }

            return [new Splice(start, comma, string.Empty)];
        }

        // The last one, so the comma before it goes instead.
        var back = text.LastIndexOf(',', start);

        return back < 0 ? null : [new Splice(back, end, string.Empty)];
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_./-]*$")]
    private static partial Regex PlainWord();

    [GeneratedRegex("^(?:true|false|yes|no|on|off|null|y|n)$", RegexOptions.IgnoreCase)]
    private static partial Regex Special();
}
