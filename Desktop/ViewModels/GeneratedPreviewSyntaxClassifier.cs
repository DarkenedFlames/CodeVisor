using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace CodeVisor.Desktop.ViewModels;

internal static class GeneratedPreviewSyntaxClassifier
{
    private const string DefaultColor = "#D4D4D4";
    private const string KeywordColor = "#569CD6";
    private const string StringColor = "#CE9178";
    private const string NumberColor = "#B5CEA8";
    private const string CommentColor = "#6A9955";

    public static IReadOnlyList<GeneratedPreviewLine> Classify(string source)
    {
        SourceText text = SourceText.From(source);
        SyntaxNode root = CSharpSyntaxTree.ParseText(text).GetRoot();
        List<ClassifiedSpan> spans = [];

        foreach (SyntaxToken token in root.DescendantTokens())
        {
            string? color = GetTokenColor(token);
            if (color is not null && !token.Span.IsEmpty)
                spans.Add(new ClassifiedSpan(token.Span, color));
        }

        foreach (SyntaxTrivia trivia in root.DescendantTrivia())
        {
            if (trivia.Kind() is SyntaxKind.SingleLineCommentTrivia
                or SyntaxKind.MultiLineCommentTrivia
                or SyntaxKind.SingleLineDocumentationCommentTrivia
                or SyntaxKind.MultiLineDocumentationCommentTrivia)
                spans.Add(new ClassifiedSpan(trivia.Span, CommentColor));
        }

        spans.Sort((left, right) => left.Span.Start.CompareTo(right.Span.Start));

        List<GeneratedPreviewLine> lines = [];
        int firstSpan = 0;
        foreach (TextLine line in text.Lines)
        {
            string lineText = line.ToString();
            if (lineText.Length == 0)
                continue;

            while (firstSpan < spans.Count && spans[firstSpan].Span.End <= line.Start)
                firstSpan++;

            List<GeneratedPreviewSegment> segments = [];
            int cursor = line.Start;
            for (int index = firstSpan;
                 index < spans.Count && spans[index].Span.Start < line.End;
                 index++)
            {
                ClassifiedSpan span = spans[index];

                int start = Math.Max(cursor, Math.Max(span.Span.Start, line.Start));
                int end = Math.Min(span.Span.End, line.End);
                if (start >= end)
                    continue;

                AddSegment(segments, text.ToString(TextSpan.FromBounds(cursor, start)), DefaultColor);
                AddSegment(segments, text.ToString(TextSpan.FromBounds(start, end)), span.Color);
                cursor = end;
            }

            AddSegment(segments, text.ToString(TextSpan.FromBounds(cursor, line.End)), DefaultColor);
            lines.Add(new GeneratedPreviewLine(lineText, segments));
        }

        return lines;
    }

    private static string? GetTokenColor(SyntaxToken token)
    {
        SyntaxKind kind = token.Kind();
        if (kind is SyntaxKind.StringLiteralToken
            or SyntaxKind.CharacterLiteralToken
            or SyntaxKind.InterpolatedStringTextToken
            or SyntaxKind.InterpolatedStringStartToken
            or SyntaxKind.InterpolatedStringEndToken
            or SyntaxKind.InterpolatedVerbatimStringStartToken)
            return StringColor;

        if (kind == SyntaxKind.NumericLiteralToken)
            return NumberColor;

        return SyntaxFacts.GetKeywordKind(token.Text) != SyntaxKind.None ||
               SyntaxFacts.GetContextualKeywordKind(token.Text) != SyntaxKind.None
            ? KeywordColor
            : null;
    }

    private static void AddSegment(
        ICollection<GeneratedPreviewSegment> segments,
        string value,
        string color)
    {
        if (value.Length == 0)
            return;

        if (segments.LastOrDefault() is { } previous && previous.Color == color)
        {
            segments.Remove(previous);
            segments.Add(previous with { Text = previous.Text + value });
        }
        else
        {
            segments.Add(new GeneratedPreviewSegment(value, color));
        }
    }

    private sealed record ClassifiedSpan(TextSpan Span, string Color);
}
