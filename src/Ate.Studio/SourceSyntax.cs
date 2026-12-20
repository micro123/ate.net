using System.Text.RegularExpressions;
using SimpleSharp.Gui;
using Microsoft.CodeAnalysis.CSharp;
using CsKind = Microsoft.CodeAnalysis.CSharp.SyntaxKind;

namespace Ate;

internal enum SyntaxKind { Keyword, String, Number, Comment, Function, Property }
internal readonly record struct SourceSpan(int Start, int End, SyntaxKind Kind);

internal static partial class SourceSyntax
{
    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "function", "const", "let", "var", "yield", "if", "else", "for", "in", "of", "break", "continue",
        "return", "new", "throw", "try", "catch", "finally", "while", "do", "class", "extends", "switch",
        "case", "default", "true", "false", "null", "undefined", "this", "typeof", "instanceof", "delete",
        "void", "async", "await", "import", "export", "from", "static", "super", "debugger"
    };

    internal static Color Ink(SyntaxKind kind) => kind switch
    {
        SyntaxKind.Keyword => Color.FromRgb(0x003CC1),
        SyntaxKind.String => Color.FromRgb(0xA62E16),
        SyntaxKind.Number => Color.FromRgb(0x135F4B),
        SyntaxKind.Comment => Color.FromRgb(0x347331),
        SyntaxKind.Function => Color.FromRgb(0x825402),
        _ => Color.FromRgb(0x78429B)
    };

    internal static bool NameChar(char c) => c is '_' or '$' || char.IsLetterOrDigit(c);

    internal static IEnumerable<SourceSpan> ScanCSharp(string source)
    {
        foreach (var token in SyntaxFactory.ParseTokens(source))
        {
            foreach (var trivia in token.LeadingTrivia)
                if (trivia.Kind() is CsKind.SingleLineCommentTrivia or CsKind.MultiLineCommentTrivia)
                    yield return new(trivia.SpanStart, trivia.Span.End, SyntaxKind.Comment);
            SyntaxKind? kind = token.Kind() switch
            {
                CsKind.NumericLiteralToken => SyntaxKind.Number,
                CsKind.StringLiteralToken or CsKind.CharacterLiteralToken or CsKind.InterpolatedStringToken
                    or CsKind.SingleLineRawStringLiteralToken or CsKind.MultiLineRawStringLiteralToken => SyntaxKind.String,
                CsKind.IdentifierToken when SyntaxFacts.GetContextualKeywordKind(token.ValueText) != CsKind.None => SyntaxKind.Keyword,
                CsKind.IdentifierToken when token.Span.End < source.Length && source[token.Span.End] == '(' => SyntaxKind.Function,
                CsKind.IdentifierToken when token.SpanStart > 0 && source[token.SpanStart - 1] == '.' => SyntaxKind.Property,
                var k when SyntaxFacts.IsKeywordKind(k) => SyntaxKind.Keyword,
                _ => null
            };
            if (kind != null) yield return new(token.SpanStart, token.Span.End, kind.Value);
            foreach (var trivia in token.TrailingTrivia)
                if (trivia.Kind() is CsKind.SingleLineCommentTrivia or CsKind.MultiLineCommentTrivia)
                    yield return new(trivia.SpanStart, trivia.Span.End, SyntaxKind.Comment);
        }
    }

    // Tolerate partially typed strings and comments without running the script.
    internal static IEnumerable<SourceSpan> Scan(string text, bool json)
    {
        int n = text.Length;
        for (int i = 0; i < n;)
        {
            int start = i;
            char c = text[i++];
            int Next()
            {
                int p = i;
                while (p < n && char.IsWhiteSpace(text[p])) p++;
                return p;
            }
            if (!json && c == '/' && i < n && text[i] is '/' or '*')
            {
                bool block = text[i++] == '*';
                int end = block ? text.IndexOf("*/", i, StringComparison.Ordinal) : text.IndexOfAny(['\n','\r'], i);
                i = end < 0 ? n : end + (block ? 2 : 0);
                yield return new(start, i, SyntaxKind.Comment);
            }
            else if (c is '"' or '\'' or '`')
            {
                while (i < n)
                {
                    if (text[i] is '\r' or '\n' && c != '`') break;
                    char current = text[i++];
                    if (current == '\\' && i < n) i++;
                    else if (current == c) break;
                }
                int next = Next();
                yield return new(start, i, next < n && text[next] == ':' ? SyntaxKind.Property : SyntaxKind.String);
            }
            else if (char.IsAsciiDigit(c))
            {
                while (i < n && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '.' or '_')) i++;
                yield return new(start, i, SyntaxKind.Number);
            }
            else if (NameChar(c))
            {
                while (i < n && NameChar(text[i])) i++;
                int next = Next();
                if (Keywords.Contains(text[start..i])) yield return new(start, i, SyntaxKind.Keyword);
                else if (next < n && text[next] == '(') yield return new(start, i, SyntaxKind.Function);
                else if (start > 0 && text[start - 1] == '.') yield return new(start, i, SyntaxKind.Property);
            }
        }
    }

    [GeneratedRegex(@"[\p{L}_$][\p{L}_$\p{N}]*", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Identifier();

    internal static string[] Suggest(string text, int index, string prefix, int editing = -1)
    {
        string[] sdk = index switch
        {
            0 => ["ate", "waveform", "command", "argument", "station", "route", "dut", "Channel", "nominal", "resistance", "seated", "current", "samples", "period", "value"],
            1 => ["ate", "waveform", "period", "evaluate", "item", "raw", "argument", "samples", "Math", "length", "reduce", "identity", "span"],
            2 => ["ate", "device", "read", "run", "sequence", "verdict", "waveform", "timeoutMs", "delayMs", "variables", "flow", "station", "serial", "test", "recipe", "lab", "pass", "raw", "value"],
            _ => ["SdkVersion", "Variables", "Bindings", "Scope", "Expression", "Product", "Nominal", "Resistance", "Routes", "Library", "Sequence", "Products", "FaultStation", "UnseatedStation", "Role", "Driver", "Channel", "Resource", "Unit", "Item", "Argument", "High", "Low", "Enabled"]
        };
        var words = Identifier().Matches(text).Where(match => match.Index != editing).Select(match => match.Value);
        return sdk.Concat(index == 3 ? [] : Keywords).Concat(words)
            .Where(s => s.Length > prefix.Length && s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal).Take(10).ToArray();
    }
}
