using System.Text.RegularExpressions;

namespace IndustrialFrontier.SE2.ContractTests;

/// <summary>
/// Formatting-tolerant source checks for the Dev probes (issue #96). <see cref="Mask"/> blanks comments and string and
/// char literals (same length, line breaks kept), so a regex or a brace count never sees their text; member methods are
/// then found by brace depth, not by indentation or line breaks, and a method's first statement is compared with its
/// whitespace removed. ProbeSourceScanTests runs it against reformatted and broken samples.
/// </summary>
internal static class ProbeSourceScan
{
    // Modifiers only (no "new": "= new Foo(x) { ... }" in a field initializer is not a method). A member method needs one.
    private static readonly Regex Declaration = new(
        @"(?<![\w.])(?:(?:private|internal|public|protected|static|async|unsafe|override|sealed|virtual|extern|partial)\s+)+" +
        @"[\w<>\[\]?,.()\s]*?(?<name>\w+)\s*(?:<[^<>(){};=]*>)?\s*\((?<params>[^(){};]*(?:\([^(){};]*\)[^(){};]*)*)\)\s*" +
        @"(?:where\s[^{;=]*)?(?<body>\{|=>)");

    /// <summary>The source with every comment and string or char literal replaced by spaces (line breaks kept).</summary>
    public static string Mask(string source)
    {
        var s = source.ToCharArray();
        var i = 0;
        while (i < s.Length)
        {
            if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                var end = i;
                while (end < s.Length && s[end] != '\n') end++;
                Blank(s, i, end);
                i = end;
            }
            else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                var close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                var end = close < 0 ? s.Length : close + 2;
                Blank(s, i, end);
                i = end;
            }
            else if (StringStart(source, i) is { } quote)
            {
                var end = SkipString(source, i, quote);
                Blank(s, i, end);
                i = end;
            }
            else if (s[i] == '\'')
            {
                var end = SkipChar(source, i);
                Blank(s, i, end);
                i = end;
            }
            else i++;
        }
        return new string(s);
    }

    /// <summary>Brace depth at <paramref name="index"/> of masked source.</summary>
    public static int DepthAt(string masked, int index)
    {
        var depth = 0;
        for (var i = 0; i < index; i++)
        {
            if (masked[i] == '{') depth++;
            else if (masked[i] == '}') depth--;
        }
        return depth;
    }

    /// <summary>The member methods declared in [from, to) of masked source, at the brace depth of <paramref name="from"/>,
    /// in order: name, declaration index, body span (the braces' contents; empty for an expression body) and the first
    /// statement of the body with all whitespace removed (null for an expression body).</summary>
    public static IReadOnlyList<ScannedMethod> Methods(string masked, int from, int to)
    {
        var memberDepth = DepthAt(masked, from);
        var found = new List<ScannedMethod>();
        foreach (Match m in Declaration.Matches(masked[..to], from))
        {
            if (DepthAt(masked, m.Index) != memberDepth) continue;
            var body = m.Groups["body"];
            if (body.Value == "=>") { found.Add(new(m.Groups["name"].Value, m.Index, body.Index, body.Index, null)); continue; }
            var close = MatchingBrace(masked, body.Index);
            found.Add(new(m.Groups["name"].Value, m.Index, body.Index + 1, close, FirstStatement(masked, body.Index + 1, close)));
        }
        return found;
    }

    /// <summary>The single member method <paramref name="name"/> of the whole source.</summary>
    public static ScannedMethod Method(string masked, string name)
    {
        var classBody = masked.IndexOf('{', masked.IndexOf(" class ", StringComparison.Ordinal));
        var hits = Methods(masked, classBody + 1, masked.Length).Where(m => m.Name == name).ToArray();
        if (hits.Length != 1) throw new InvalidOperationException($"{hits.Length} member methods named {name}.");
        return hits[0];
    }

    /// <summary>True when a first statement (whitespace removed) is the Survey guard: if (!Survey) return; (or return null,
    /// or throw), optionally widened with || and optionally braced.</summary>
    public static bool IsSurveyGuard(string? first) =>
        first is not null && Regex.IsMatch(first, @"^if\(!Survey(?:\|\|[^{};]*)?\)\{?(?:return(?:null)?$|throw)");

    /// <summary>
    /// The Dev probes' write region: the member methods between "// ==== SURVEY WRITES" and "// ==== END SURVEY WRITES" are
    /// exactly <paramref name="writers"/>, in order, and each starts with the Survey guard; outside the region,
    /// SurveyTimeline is called <paramref name="timelineCalls"/> times, each as "if (Survey) SurveyTimeline(args);" with args
    /// matching <paramref name="timelineArguments"/>, and no other writer is called at all.
    /// </summary>
    public static void AssertSurveyRegion(string probe, string[] writers, string timelineArguments, int timelineCalls)
    {
        var masked = Mask(probe);
        var start = probe.IndexOf("// ==== SURVEY WRITES", StringComparison.Ordinal);
        var end = probe.IndexOf("// ==== END SURVEY WRITES", StringComparison.Ordinal);
        Xunit.Assert.True(start > 0 && end > start);
        var methods = Methods(masked, start, end);
        Xunit.Assert.Equal(writers, methods.Select(m => m.Name).ToArray());
        Xunit.Assert.Equal(writers, methods.Where(m => IsSurveyGuard(m.FirstStatement)).Select(m => m.Name).ToArray());
        var outside = masked[..start] + masked[end..];
        Xunit.Assert.Equal(timelineCalls, Regex.Matches(outside, @"(?<![\w.])SurveyTimeline\s*\(").Count);
        Xunit.Assert.Equal(timelineCalls,
            Regex.Matches(outside, @"(?<![\w.])if\s*\(\s*Survey\s*\)\s*SurveyTimeline\s*\(\s*" + timelineArguments + @"\s*\)\s*;").Count);
        foreach (var name in writers.Skip(1))
            Xunit.Assert.DoesNotMatch(new Regex(@"(?<![\w.])" + name + @"\s*\("), outside);
    }

    /// <summary>All whitespace removed.</summary>
    public static string Squash(string text) => Regex.Replace(text, @"\s+", "");

    internal sealed record ScannedMethod(string Name, int Index, int BodyStart, int BodyEnd, string? FirstStatement)
    {
        public string Body(string source) => source[BodyStart..BodyEnd];
    }

    private static string FirstStatement(string masked, int start, int end)
    {
        var stop = start;
        while (stop < end && masked[stop] != ';' && masked[stop] != '}') stop++;
        return Squash(masked[start..stop]);
    }

    private static int MatchingBrace(string masked, int open)
    {
        var depth = 0;
        for (var i = open; i < masked.Length; i++)
        {
            if (masked[i] == '{') depth++;
            else if (masked[i] == '}' && --depth == 0) return i;
        }
        throw new InvalidOperationException("Unbalanced braces.");
    }

    private static void Blank(char[] s, int start, int end)
    {
        for (var i = start; i < end && i < s.Length; i++)
            if (s[i] != '\n' && s[i] != '\r') s[i] = ' ';
    }

    // A string literal starting at i: its prefix flags and the index of its opening quote.
    private static (bool Verbatim, bool Interpolated, int Quote)? StringStart(string s, int i)
    {
        var j = i;
        bool verbatim = false, interpolated = false;
        while (j < s.Length && j - i < 2 && (s[j] == '@' || s[j] == '$'))
        {
            if (s[j] == '@') verbatim = true; else interpolated = true;
            j++;
        }
        if (j >= s.Length || s[j] != '"') return null;
        if (j > i && i > 0 && (char.IsLetterOrDigit(s[i - 1]) || s[i - 1] == '_')) return null;
        return (verbatim, interpolated, j);
    }

    private static int SkipString(string s, int start, (bool Verbatim, bool Interpolated, int Quote) literal)
    {
        var i = literal.Quote;
        if (i + 2 < s.Length && s[i + 1] == '"' && s[i + 2] == '"')
        {
            // A raw string literal: up to the next run of three quotes.
            var close = s.IndexOf("\"\"\"", i + 3, StringComparison.Ordinal);
            if (close < 0) return s.Length;
            var end = close + 3;
            while (end < s.Length && s[end] == '"') end++;
            return end;
        }
        i++;
        while (i < s.Length)
        {
            var c = s[i];
            if (literal.Verbatim && c == '"')
            {
                if (i + 1 < s.Length && s[i + 1] == '"') { i += 2; continue; }
                return i + 1;
            }
            if (!literal.Verbatim && c == '\\') { i += 2; continue; }
            if (!literal.Verbatim && c == '"') return i + 1;
            if (!literal.Verbatim && c == '\n') return i;
            if (literal.Interpolated && c == '{')
            {
                if (i + 1 < s.Length && s[i + 1] == '{') { i += 2; continue; }
                i = SkipHole(s, i + 1);
                continue;
            }
            i++;
        }
        return s.Length;
    }

    // An interpolation hole: code up to its closing brace, nested strings, chars and braces included.
    private static int SkipHole(string s, int i)
    {
        var depth = 1;
        while (i < s.Length)
        {
            if (StringStart(s, i) is { } quote) { i = SkipString(s, i, quote); continue; }
            if (s[i] == '\'') { i = SkipChar(s, i); continue; }
            if (s[i] == '{') depth++;
            else if (s[i] == '}' && --depth == 0) return i + 1;
            i++;
        }
        return s.Length;
    }

    private static int SkipChar(string s, int i)
    {
        var j = i + 1;
        if (j < s.Length && s[j] == '\\') j += 2; else j++;
        while (j < s.Length && s[j] != '\'' && s[j] != '\n') j++;
        return Math.Min(j + 1, s.Length);
    }
}
