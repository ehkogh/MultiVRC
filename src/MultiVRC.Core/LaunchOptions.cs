using System.Text;
using System.Text.RegularExpressions;

namespace MultiVRC.Core;

/// <summary>
/// Launch options written the way Steam takes them, e.g.
/// <c>WINEDLLOVERRIDES="version=n,b" VR_OVERRIDE=/path gamemoderun %command% --enable-avpro-in-proton</c>.
/// Before <c>%command%</c>: leading <c>NAME=value</c> pairs are environment variables, and
/// anything after them is a wrapper command the game runs inside. After it: arguments for the
/// game. Without <c>%command%</c> everything is arguments, as in Steam.
/// <para>
/// Quoting follows the shell: '…' is literal, "…" and bare words expand <c>$NAME</c> /
/// <c>${NAME}</c> from the launcher's environment and take backslash escapes.
/// </para>
/// </summary>
public sealed partial record LaunchOptions(
    IReadOnlyDictionary<string, string> Environment, IReadOnlyList<string> Wrapper, IReadOnlyList<string> Arguments)
{
    public const string CommandToken = "%command%";

    public static readonly LaunchOptions None = new(new Dictionary<string, string>(), [], []);

    public bool IsEmpty => Environment.Count == 0 && Wrapper.Count == 0 && Arguments.Count == 0;

    public static LaunchOptions Parse(string? text, Func<string, string?>? lookup = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return None;
        lookup ??= System.Environment.GetEnvironmentVariable;
        var words = Split(text, lookup);
        var at = words.FindIndex(w => w is { Command: true });
        if (at < 0) return new(new Dictionary<string, string>(), [], [.. words.Select(w => w.Text)]);

        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        var wrapper = new List<string>();
        foreach (var word in words.Take(at))
        {
            if (wrapper.Count == 0 && word.Assignment && Assignment().Match(word.Text) is { Success: true } pair)
                environment[pair.Groups[1].Value] = pair.Groups[2].Value;
            else wrapper.Add(word.Text);
        }
        return new(environment, wrapper, [.. words.Skip(at + 1).Select(w => w.Text)]);
    }

    /// <param name="Assignment">Its name part was unquoted (NAME=…), so it can set a variable.</param>
    private sealed record Word(string Text, bool Assignment, bool Command);

    private static List<Word> Split(string text, Func<string, string?> lookup)
    {
        var words = new List<Word>();
        var current = new StringBuilder();
        bool inWord = false, quotedBeforeEquals = false, sawEquals = false, anyQuote = false;
        var i = 0;

        void End()
        {
            if (!inWord) return;
            var value = current.ToString();
            words.Add(new Word(value, sawEquals && !quotedBeforeEquals, !anyQuote && value == CommandToken));
            current.Clear();
            inWord = quotedBeforeEquals = sawEquals = anyQuote = false;
        }

        void Expand()
        {
            // At '$': ${NAME} or $NAME, else a literal '$'.
            if (i + 1 < text.Length && text[i + 1] == '{' && text.IndexOf('}', i + 2) is var close and > 0)
            {
                current.Append(lookup(text[(i + 2)..close]) ?? "");
                i = close + 1;
                return;
            }
            var start = i + 1;
            var end = start;
            while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_')) end++;
            if (end == start) { current.Append('$'); i++; return; }
            current.Append(lookup(text[start..end]) ?? "");
            i = end;
        }

        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { End(); i++; continue; }
            inWord = true;
            if (c == '\'')
            {
                anyQuote = true;
                if (!sawEquals) quotedBeforeEquals = true;
                var close = text.IndexOf('\'', i + 1);
                if (close < 0) close = text.Length;
                current.Append(text[(i + 1)..close]);
                i = close + 1;
            }
            else if (c == '"')
            {
                anyQuote = true;
                if (!sawEquals) quotedBeforeEquals = true;
                i++;
                while (i < text.Length && text[i] != '"')
                {
                    if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] is '"' or '\\' or '$') { current.Append(text[i + 1]); i += 2; }
                    else if (text[i] == '$') Expand();
                    else current.Append(text[i++]);
                }
                i++;
            }
            else if (c == '\\' && i + 1 < text.Length) { current.Append(text[i + 1]); i += 2; }
            else if (c == '$') Expand();
            else
            {
                if (c == '=' && !sawEquals) sawEquals = true;
                current.Append(c);
                i++;
            }
        }
        End();
        return words;
    }

    [GeneratedRegex(@"^([A-Za-z_][A-Za-z0-9_]*)=(.*)$", RegexOptions.Singleline)]
    private static partial Regex Assignment();
}
