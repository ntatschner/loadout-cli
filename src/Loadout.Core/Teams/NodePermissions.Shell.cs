using System.Text;
using System.Text.RegularExpressions;

namespace Loadout.Core.Teams;

/*
  Reading a shell command closely enough to judge every part of it.

  Between 13 and 24 December 2026 four team runs were refused 106 calls, and
  most were made of things the role allows: a loop round 'dotnet test', a
  'timeout' in front of one, 'cd "$(git rev-parse --show-toplevel)"', a copy to
  a directory named in a variable on the line before. Each was refused whole
  because the gate could not read it, not because anything in it was refused.

  So it reads them. Nothing here allows anything: it finds what a command would
  run, and each of those is judged by the role's rules as if written alone.
  What cannot be read is still refused.
*/
public static partial class NodePermissions
{
    /// <summary>What stands in for a command's output, which nothing here can know.</summary>
    internal const string Substituted = "$LOADOUT_SUBSTITUTED";

    /// <summary>How deep one command may sit inside another before it is refused unread.</summary>
    private const int Deepest = 4;

    /// <summary>One part of a command, and what the shell wrote after it.</summary>
    /// <param name="Text">The part, trimmed.</param>
    /// <param name="After"><c>&amp;&amp;</c>, <c>||</c>, <c>|</c>, <c>;</c>, <c>&amp;</c>, or empty for the last.</param>
    internal readonly record struct ShellPart(string Text, string After);

    /// <summary>
    /// A command with each <c>$( )</c>, <c>&lt;( )</c> and <c>&gt;( )</c> replaced
    /// by a stand-in, and what was inside each; or null where that cannot be told.
    /// </summary>
    internal static (string Command, IReadOnlyList<string> Inside)? Lifted(string command)
    {
        var outer = new StringBuilder();
        var inside = new List<string>();
        char? quote = null;

        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            var next = i + 1 < command.Length ? command[i + 1] : '\0';

            if (quote == '\'')
            {
                quote = c == '\'' ? null : quote;
                outer.Append(c);

                continue;
            }

            if (c == '\\' && next != '\0')
            {
                outer.Append(c).Append(next);
                i++;

                continue;
            }

            if (quote is null && StartsComment(command, i))
            {
                while (i + 1 < command.Length && command[i + 1] != '\n')
                {
                    i++;
                }

                continue;
            }

            // Backticks nest by escaping and $'...' escapes its own quote, so
            // neither can be read with the rest.
            if (c == '`' || (quote is null && c == '$' && next == '\''))
            {
                return null;
            }

            var opens = next == '(' && (c == '$' || (quote is null && c is ('<' or '>')));

            if (!opens)
            {
                if (quote == '"')
                {
                    quote = c == '"' ? null : quote;
                }
                else if (c is '\'' or '"')
                {
                    quote = c;
                }

                outer.Append(c);

                continue;
            }

            var close = Closing(command, i + 2);

            if (close < 0)
            {
                return null;
            }

            var body = command[(i + 2)..close];

            if (c == '$' && body.StartsWith('('))
            {
                // Arithmetic, which runs nothing as long as it is only that.
                if (!Arithmetic().IsMatch(body))
                {
                    return null;
                }
            }
            else
            {
                inside.Add(body);
            }

            // A space first for <( ), which is a word of its own.
            outer.Append(c == '$' ? Substituted : " " + Substituted);
            i = close;
        }

        return (outer.ToString(), inside);
    }

    /// <summary>Where the bracket opened just before <paramref name="from"/> closes, or -1.</summary>
    private static int Closing(string text, int from)
    {
        char? quote = null;

        for (var i = from; i < text.Length; i++)
        {
            var c = text[i];

            if (quote == '\'')
            {
                quote = c == '\'' ? null : quote;

                continue;
            }

            if (c == '\\')
            {
                i++;

                continue;
            }

            // A comment inside a substitution may hold the bracket that looks
            // like its end. Nobody needs one there, so it is not read.
            if (quote is null && StartsComment(text, i))
            {
                return -1;
            }

            if ((c == '$' && i + 1 < text.Length && text[i + 1] == '(') || (c == '(' && quote is null))
            {
                i = Closing(text, c == '$' ? i + 2 : i + 1);

                if (i < 0)
                {
                    return -1;
                }

                continue;
            }

            if (quote == '"')
            {
                quote = c == '"' ? null : quote;
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == ')')
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Whether a <c>#</c> outside quotes starts a comment: only at the start of a word.</summary>
    private static bool StartsComment(string text, int at) =>
        text[at] == '#' && (at == 0 || char.IsWhiteSpace(text[at - 1]) || text[at - 1] is ';' or '&' or '|' or '(');

    /// <summary>A command split where the shell would split it, or null where its quotes do not close.</summary>
    internal static IReadOnlyList<string>? Parts(string command) =>
        Split(command)?.Select(part => part.Text).ToList();

    /// <summary>A command split where the shell would split it, with what split it; null where its quotes do not close.</summary>
    internal static IReadOnlyList<ShellPart>? Split(string command, bool posix = true)
    {
        var parts = new List<ShellPart>();
        var current = new StringBuilder();
        char? quote = null;

        void Finish(string after)
        {
            var text = current.ToString().Trim();

            if (text.Length > 0)
            {
                parts.Add(new ShellPart(text, after));
            }

            current.Clear();
        }

        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];

            if (quote is { } open)
            {
                if (c == open)
                {
                    quote = null;
                }
                else if (c == '\\' && open == '"' && i + 1 < command.Length)
                {
                    current.Append(c);
                    c = command[++i];
                }

                current.Append(c);

                continue;
            }

            // An escaped quote opens nothing: 'echo \" ; rm x' is two commands.
            if (posix && c == '\\' && i + 1 < command.Length)
            {
                current.Append(c).Append(command[++i]);

                continue;
            }

            // An apostrophe in a comment used to open a quote that hid the
            // next line from every rule.
            if (posix && StartsComment(command, i))
            {
                while (i + 1 < command.Length && command[i + 1] is not '\n')
                {
                    i++;
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                current.Append(c);

                continue;
            }

            var next = i + 1 < command.Length ? command[i + 1] : '\0';
            var previous = i > 0 ? command[i - 1] : '\0';

            // An & that belongs to a redirection - 2>&1, &> file - is part of
            // the command it redirects, not a place it splits.
            if (c == '&' && (previous == '>' || next == '>'))
            {
                current.Append(c);

                continue;
            }

            if (c is ';' or '\n' or '\r' or '|' or '&')
            {
                var twice = (c == '&' && next == '&') || (c == '|' && next == '|');

                Finish(twice ? $"{c}{c}" : c is '\n' or '\r' ? ";" : c.ToString());

                if (twice || (c == '|' && next == '&'))
                {
                    i++;
                }

                continue;
            }

            current.Append(c);
        }

        if (quote is not null)
        {
            return null;
        }

        Finish(string.Empty);

        return parts;
    }

    /// <summary>
    /// A part without the shell's own words in front of it: <c>do dotnet test</c>
    /// is <c>dotnet test</c>, and <c>done</c> is nothing.
    /// </summary>
    /// <param name="part">The part.</param>
    /// <param name="opened">How many subshells it opens.</param>
    /// <param name="negated">Whether a <c>!</c> turns its outcome round.</param>
    internal static string Bare(string part, out int opened, out bool negated)
    {
        var rest = part.Trim();

        opened = 0;
        negated = false;

        while (true)
        {
            if (rest.StartsWith('(') && !rest.StartsWith("((", StringComparison.Ordinal))
            {
                opened++;
                rest = rest[1..].TrimStart();
            }
            else if (Keyword().Match(rest) is { Success: true } word)
            {
                negated |= word.Value == "!";
                rest = rest[word.Length..].TrimStart();
            }
            else
            {
                return rest;
            }
        }
    }

    /// <summary>A part without the brackets that close the subshells open round it, and how many it closes.</summary>
    private static string Shut(string words, int open, out int closed)
    {
        closed = 0;

        while (closed < open && words.EndsWith(')') && !words.EndsWith("\\)", StringComparison.Ordinal))
        {
            closed++;
            words = words[..^1].TrimEnd();
        }

        return words;
    }

    /// <summary>Whether what a part writes to could be read wrongly, because a quote in it is escaped.</summary>
    private static bool EscapesQuotes(string words) =>
        words.Contains("\\\"", StringComparison.Ordinal) || words.Contains("\\'", StringComparison.Ordinal);

    /// <summary>
    /// The deny rule a command could turn out to fall under, once the shell has
    /// filled in what cannot be read here, or null.
    /// </summary>
    /// <remarks><c>git commit $FLAGS</c> could be <c>git commit --amend</c>.</remarks>
    private static string? CouldBeDenied(NodePolicy policy, string words)
    {
        var at = words.IndexOf('$', StringComparison.Ordinal);

        if (at < 0)
        {
            return null;
        }

        var before = $"Bash({words[..at].TrimEnd('"')}";

        return policy.Deny.FirstOrDefault(rule => rule.StartsWith(before, StringComparison.Ordinal));
    }

    /// <summary>A command without a <c>timeout</c> in front, which changes how long it runs and not what.</summary>
    internal static string Untimed(string words) => Timeout().Replace(words, string.Empty, 1);

    /// <summary>Whether a part defines a function, which could give an allowed command's name to anything.</summary>
    private static bool DefinesFunction(string words) => Function().IsMatch(words);

    /// <summary>What a command's own variables hold, as far as that is certain.</summary>
    /// <remarks>
    /// <para>
    /// Only what must be true when a path is read. A variable set in a run of
    /// assignments at the start of the command always holds. One set later
    /// holds only while everything since was joined by <c>&amp;&amp;</c>: past a
    /// <c>;</c> the assignment may have been skipped, and the path would then
    /// be something else. One set in a pipe holds nowhere, one set twice in a
    /// loop could hold either, and a value the shell would split or expand
    /// again is not one path.
    /// </para>
    /// <para>
    /// Whatever is not known stays as it was written, and a write to a path
    /// with a variable left in it is refused as before.
    /// </para>
    /// </remarks>
    private sealed class ShellValues
    {
        private readonly Dictionary<string, (string Value, bool Certain)> _held = new(StringComparer.Ordinal);
        private readonly HashSet<string> _unclear;
        private readonly bool _compound;
        private readonly bool _none;
        private bool _leading = true;

        public ShellValues(IReadOnlyList<ShellPart> parts, bool compound)
        {
            _compound = compound;

            var names = parts
                .SelectMany(part => AnySet().Matches(part.Text).Select(one => one.Groups[1].Value + one.Groups[2].Value))
                .ToList();

            // How a value splits into words is no longer the usual way.
            _none = names.Contains("IFS", StringComparer.Ordinal);

            _unclear =
            [
                .. names
                    .GroupBy(name => name, StringComparer.Ordinal)
                    .Where(group => compound && group.Count() > 1)
                    .Select(group => group.Key),
            ];

            // Git Bash names the same directory by these, and a node told to
            // use the temporary directory writes them.
            if (OperatingSystem.IsWindows())
            {
                var temporary = Path.GetTempPath().TrimEnd('\\', '/').Replace('\\', '/');

                foreach (var name in (string[])["TEMP", "TMP"])
                {
                    if (!Plain().IsMatch(temporary) || names.Contains(name, StringComparer.Ordinal))
                    {
                        continue;
                    }

                    _held[name] = (temporary, true);
                }
            }
        }

        /// <summary>Takes in one part that only sets variables.</summary>
        /// <param name="words">The assignments.</param>
        /// <param name="before">What joined it to the part before.</param>
        /// <param name="after">What joins it to the part after.</param>
        /// <param name="nested">Whether it is in a subshell, which keeps what it sets to itself.</param>
        public void Set(string words, string before, string after, bool nested)
        {
            var lost = nested || before is ("|" or "||") || after is ("|" or "&");
            var certain = _leading && !lost && before is ("" or ";") && after is ("" or ";");

            foreach (Match set in Setting().Matches(words))
            {
                var name = set.Groups[1].Value;
                var raw = set.Groups[2].Value;

                _held.Remove(name);

                var value = raw.StartsWith('\'') ? raw.Trim('\'') : Expand(raw).Trim('"');

                if (!lost && !_unclear.Contains(name) && (certain || !_compound) && Plain().IsMatch(value))
                {
                    _held[name] = (value, certain);
                }
            }

            _leading = certain;
        }

        /// <summary>Notes that a part ran something, so nothing after it is a leading assignment.</summary>
        public void Ran() => _leading = false;

        /// <summary>Forgets what stops being certain past a separator.</summary>
        public void Past(string separator)
        {
            if (separator is "&&" or "|")
            {
                return;
            }

            foreach (var name in _held.Where(one => !one.Value.Certain).Select(one => one.Key).ToList())
            {
                _held.Remove(name);
            }
        }

        /// <summary>The words with every variable that is known put in, outside single quotes.</summary>
        public string Expand(string words)
        {
            if (_none || _held.Count == 0 || !words.Contains('$', StringComparison.Ordinal))
            {
                return words;
            }

            return Quoted().Replace(words, match =>
                match.Groups[1].Success || match.Groups[2].Success
                    ? _held.TryGetValue(match.Groups[1].Value + match.Groups[2].Value, out var known)
                        ? known.Value
                        : match.Value
                    : match.Value);
        }
    }

    /// <summary>
    /// Why a <c>sed</c> may not run, or null where it only prints, deletes and
    /// substitutes lines.
    /// </summary>
    /// <remarks>
    /// sed is how a node reads part of a file, and it can also write any file
    /// (<c>w</c>) and run any command (<c>e</c>) from inside its script. So the
    /// script is read, and anything but those three is refused.
    /// </remarks>
    /// <param name="words">The command.</param>
    /// <param name="edited">The files it changes in place, empty where it changes none.</param>
    internal static string? SedRefusal(string words, out IReadOnlyList<string> edited)
    {
        edited = [];

        const string Plainly = "Only a sed that prints, deletes or substitutes lines can be checked, with its script "
            + "in single quotes. Use the Read or Edit tool for anything else.";

        if (Expands(words) || Unescaped(words))
        {
            return Plainly;
        }

        var arguments = Words(words).Skip(1).ToList();
        var scripts = new List<string>();
        var files = new List<string>();
        var inPlace = false;
        var named = false;

        for (var i = 0; i < arguments.Count; i++)
        {
            var one = arguments[i];

            if (one is "-e" or "--expression" && i + 1 < arguments.Count)
            {
                scripts.Add(arguments[++i]);
                named = true;
            }
            else if (one == "-i" || (one.StartsWith("-i.", StringComparison.Ordinal) && !one.Contains('/', StringComparison.Ordinal)))
            {
                inPlace = true;
            }
            else if (SedOption().IsMatch(one))
            {
                continue;
            }
            else if (one.StartsWith('-') && one.Length > 1)
            {
                return Plainly;
            }
            else
            {
                files.Add(one);
            }
        }

        if (!named && files.Count > 0)
        {
            scripts.Add(files[0]);
            files.RemoveAt(0);
        }

        try
        {
            if (scripts.Count == 0 || !scripts.TrueForAll(script => SedScript().IsMatch(script)))
            {
                return Plainly;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return Plainly;
        }

        edited = inPlace ? files : [];

        return null;
    }

    /// <summary>Whether the shell would put something in place of part of this: a <c>$</c> outside single quotes.</summary>
    private static bool Expands(string words)
    {
        char? quote = null;

        for (var i = 0; i < words.Length; i++)
        {
            var c = words[i];

            if (quote == '\'')
            {
                quote = c == '\'' ? null : quote;
            }
            else if (c == '\\')
            {
                i++;
            }
            else if (c == '$')
            {
                return true;
            }
            else if (quote == '"')
            {
                quote = c == '"' ? null : quote;
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
        }

        return false;
    }

    /// <summary>Whether the shell would take a backslash away, so what runs is not what is written.</summary>
    private static bool Unescaped(string words)
    {
        char? quote = null;

        for (var i = 0; i < words.Length; i++)
        {
            var c = words[i];

            if (quote is null && c is ('\'' or '"'))
            {
                quote = c;
            }
            else if (c == quote)
            {
                quote = null;
            }
            else if (c == '\\' && quote != '\''
                && (quote is null || i + 1 >= words.Length || words[i + 1] is '\\' or '"' or '$' or '`' or '\n'))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^\([\w\s+*/%$-]*\)$")]
    private static partial Regex Arithmetic();

    [GeneratedRegex(@"^(?:(?:if|then|elif|else|while|until|do|time|!|\{)(?=\s|$)|(?:done|fi|\})(?=\s|\)|$))")]
    private static partial Regex Keyword();

    [GeneratedRegex(@"^for\s+[A-Za-z_]\w*(?:\s+in(?:\s+.*)?)?$", RegexOptions.Singleline)]
    private static partial Regex ForLoop();

    [GeneratedRegex(@"^timeout\s+(?:(?:-k\s*[\d.]+[smhd]?|-s\s*\w+|--foreground|--preserve-status|-v)\s+)*\d+(?:\.\d+)?[smhd]?\s+")]
    private static partial Regex Timeout();

    [GeneratedRegex(@"^(?:function\s|[^\s()""'$=]+\s*\(\s*\))")]
    private static partial Regex Function();

    /// <summary>A part that begins a loop, whose body runs again from wherever it ended.</summary>
    [GeneratedRegex(@"^(?:[({\s!]|if\s|then\s|do\s|else\s)*(?:for|while|until)\s")]
    private static partial Regex Loop();

    /// <summary>A variable being set, anywhere in a part: by assignment or by a loop.</summary>
    [GeneratedRegex(@"(?:(?<=^|\s)([A-Za-z_]\w*)\+?=|(?<=^|\s)for\s+([A-Za-z_]\w*))")]
    private static partial Regex AnySet();

    [GeneratedRegex("""(?<=^|\s)([A-Za-z_][A-Za-z0-9_]*)=("[^"]*"|'[^']*'|\S*)""")]
    private static partial Regex Setting();

    /// <summary>A value that is one word however it is used: nothing the shell splits, expands or unescapes.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9_./:@%+=,-]+$")]
    internal static partial Regex Plain();

    /// <summary>A single-quoted run or an escape, kept; or a variable, captured.</summary>
    [GeneratedRegex("""'[^']*'|\\.|\$\{([A-Za-z_]\w*)\}|\$([A-Za-z_]\w*)""")]
    private static partial Regex Quoted();

    [GeneratedRegex("^(?:-[nErsuz]+|--quiet|--silent|--regexp-extended)$")]
    private static partial Regex SedOption();

    [GeneratedRegex(
        """
        ^\s*(?:
          (?:(?:\d+|\$|/(?:[^/\\\n]|\\.)*/I?)(?:,(?:\+?\d+|\$|/(?:[^/\\\n]|\\.)*/I?))?\s*)?!?
          (?:[pdq=]|s([/|\#,@:!])(?:(?!\1)[^\\\n]|\\.)*\1(?:(?!\1)[^\\\n]|\\[\s\S])*\1[gpIi0-9]*)
          \s*(?:[;\n]\s*|$)
        )+$
        """,
        RegexOptions.IgnorePatternWhitespace,
        matchTimeoutMilliseconds: 500)]
    private static partial Regex SedScript();
}
