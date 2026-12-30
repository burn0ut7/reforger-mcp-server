using System.Text;

namespace ReforgerMcp;

// This identifies the narrow edit we can project into a child module. It never declares an
// edit valid. Only Workbench can check the original class layout, defines and callers.
internal sealed record ScriptMethod(string Owner, string Name, bool Modded, int Start, int Open, int End,
    int NameAt, int OverrideAt, int Line, string SuperCalls)
{
    private readonly record struct Token(string Word, int Offset);
    private static bool Identifier(string word) => word.Length > 0 && (char.IsAsciiLetter(word[0]) || word[0] == '_');
    private const string Child = "RST_ScriptCheckMethod", Method = "RST_ScriptCheckBody";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly HashSet<string> Unsupported = new(StringComparer.OrdinalIgnoreCase)
        { "static", "proto", "external", "event", "sealed", "native", "private", "owned", "typedef", "~", "[", "]", "=" };

    internal string Project(string source)
    {
        var header = source[Start..NameAt] + Method + source[(NameAt + Name.Length)..Open];
        if (OverrideAt >= 0)
            header = header.Remove(OverrideAt - Start, 8).Insert(OverrideAt - Start, "        ");
        return $"class {Child} : {Owner} {{" + new string('\n', Line - 1) + header + source[Open..End] + "\n}\n";
    }

    internal static (ScriptMethod Method, string Control, string Candidate)? Change(byte[] original, byte[] changed)
    {
        if (original.Length > 2 * 1024 * 1024 || changed.Length > 2 * 1024 * 1024) return null;
        string before, after;
        try { before = Utf8.GetString(original); after = Utf8.GetString(changed); }
        catch (DecoderFallbackException) { return null; }
        int offset = before.AsSpan().CommonPrefixLength(after);
        if (offset == before.Length || offset == after.Length) return null;
        var prior = Find(before).FirstOrDefault(m => m.Open < offset && offset < m.End);
        if (prior is null) return null;
        int end = prior.End + after.Length - before.Length;
        if (end <= prior.Open + 1 || !before.AsSpan(prior.End - 1).SequenceEqual(after.AsSpan(end - 1))) return null;
        var edit = Find(after).FirstOrDefault(m => m.Open == prior.Open && m.End == end);
        if (edit is null || edit.SuperCalls != prior.SuperCalls) return null;
        return (prior, prior.Project(before), edit.Project(after));
    }

    private static List<Token>? Lex(string source)
    {
        if (source.Contains('\0')) return null;
        List<Token> result = [];
        for (int i = 0; i < source.Length;)
        {
            int start = i;
            char c = source[i++];
            if (char.IsWhiteSpace(c) || (c == '\uFEFF' && start == 0)) continue;
            if (c == '#') return null;
            if (c == '/' && i < source.Length && source[i] == '/')
            {
                while (i < source.Length && source[i] is not ('\r' or '\n')) i++;
                continue;
            }
            if (c == '/' && i < source.Length && source[i] == '*')
            {
                int at = source.IndexOf("*/", i + 1, StringComparison.Ordinal);
                if (at < 0) return null;
                i = at + 2;
                continue;
            }
            if (c is '"' or '\'')
            {
                bool closed = false;
                while (i < source.Length)
                {
                    char x = source[i++];
                    if (x == c) { closed = true; break; }
                    if (x == '\\' && i < source.Length) i++;
                }
                if (!closed) return null;
                result.Add(new("\"\"", start));
                continue;
            }
            if (char.IsAsciiLetter(c) || c == '_')
                while (i < source.Length && (char.IsAsciiLetterOrDigit(source[i]) || source[i] == '_')) i++;
            var word = source[start..i];
            if (word is Child or Method or "RST_ScriptCheckReceipt") return null;
            result.Add(new(word, start));
        }
        return result;
    }

    internal static IEnumerable<ScriptMethod> Find(string text)
    {
        if (Lex(text) is not { } tokens) yield break;
        var words = tokens.Select(t => t.Word).ToArray();
        var stack = new Stack<int>();
        var ends = new Dictionary<int, int>();
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i] == "{") stack.Push(i);
            if (words[i] != "}") continue;
            if (!stack.TryPop(out var at)) yield break;
            ends[at] = i;
        }
        if (stack.Count != 0) yield break;
        for (int i = 0; i + 1 < words.Length; i++)
        {
            if (ends.TryGetValue(i, out var close)) { i = close; continue; }
            if (words[i] != "class" || !Identifier(words[i + 1])) continue;
            string owner = words[i + 1];
            int top = i + 2;
            while (top < words.Length && words[top] is not ("{" or ";")) top++;
            if (!ends.TryGetValue(top, out var stop)) continue;
            int start = top + 1;
            for (int j = start; j < stop; j++)
            {
                if (words[j] == ";") start = j + 1;
                if (!ends.TryGetValue(j, out int end)) continue;
                int name = Array.IndexOf(words, "(", start, j - start) - 1;
                if (name > start && words[j - 1] == ")" && Identifier(words[name]) && words[name] != owner &&
                    !words[start..name].Any(Unsupported.Contains))
                {
                    var calls = new StringBuilder();
                    for (int k = j + 1; k < end; k++)
                        if (words[k] == "super") calls.AppendJoin(' ', words[k..Math.Min(k + 3, end)]).Append('\n');
                    int overrideIndex = Array.IndexOf(words, "override", start, name - start);
                    int from = tokens[start].Offset;
                    yield return new(owner, words[name], i > 0 && words[i - 1] == "modded", from,
                        tokens[j].Offset, tokens[end].Offset + 1, tokens[name].Offset,
                        overrideIndex < 0 ? -1 : tokens[overrideIndex].Offset,
                        text.AsSpan(0, from).Count('\n') + 1, calls.ToString());
                }
                j = end;
                start = end + 1;
            }
            i = stop;
        }
    }
}
