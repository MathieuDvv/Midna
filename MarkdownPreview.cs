using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Midna;

internal static partial class MarkdownPreview
{

    internal static FlowDocumentScrollViewer Render(string source)
    {
        var document = new FlowDocument
        {
            FontFamily = Theme.UiFont, Foreground = Theme.Text, FontSize = 15, LineHeight = 24,
            PagePadding = new Thickness(30, 19, 30, 26), ColumnWidth = double.PositiveInfinity
        };
        var paragraph = new List<string>();
        var code = new StringBuilder();
        string? fence = null;
        List? list = null;
        foreach (var raw in source.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = raw.Trim();
            if (fence is not null)
            {
                if (line.StartsWith(fence, StringComparison.Ordinal))
                {
                    AddCode();
                    fence = null;
                }
                else code.AppendLine(raw);
                continue;
            }
            if (line.Length == 0) { Flush(); list = null; continue; }
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
            {
                Flush();
                list = null;
                fence = line[..3];
                continue;
            }
            var item = ListItemPattern().Match(line);
            if (item.Success)
            {
                Flush();
                var marker = char.IsDigit(item.Groups[1].Value[0]) ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc;
                if (list?.MarkerStyle != marker)
                {
                    list = new List { MarkerStyle = marker, Margin = new Thickness(0, 0, 0, 10), Padding = new Thickness(24, 0, 0, 0) };
                    document.Blocks.Add(list);
                }
                list.ListItems.Add(new ListItem(ParagraphFor(item.Groups[2].Value, new Thickness(0))));
                continue;
            }
            list = null;
            var heading = HeadingPattern().Match(line);
            if (heading.Success)
            {
                Flush();
                int level = heading.Groups[1].Length;
                var block = ParagraphFor(heading.Groups[2].Value, new Thickness(0, level <= 2 ? 13 : 7, 0, 8));
                block.FontSize = level switch { 1 => 30, 2 => 24, 3 => 20, _ => 17 };
                block.LineHeight = block.FontSize * 1.2;
                block.FontWeight = FontWeights.SemiBold;
                document.Blocks.Add(block);
            }
            else if (line.StartsWith('>'))
            {
                Flush();
                var quote = ParagraphFor(line[1..].TrimStart(), new Thickness(0, 0, 0, 10));
                quote.BorderBrush = Theme.Line;
                quote.BorderThickness = new Thickness(3, 0, 0, 0);
                quote.Padding = new Thickness(12, 0, 0, 0);
                quote.Foreground = Theme.Muted;
                document.Blocks.Add(quote);
            }
            else if (RulePattern().IsMatch(line))
            {
                Flush();
                document.Blocks.Add(new BlockUIContainer(new Border { Height = 1, Background = Theme.Line })
                    { Margin = new Thickness(0, 8, 0, 12) });
            }
            else paragraph.Add(line);
        }
        Flush();
        if (fence is not null) AddCode();
        return new FlowDocumentScrollViewer
        {
            Document = document, IsToolBarVisible = false, IsSelectionEnabled = false,
            Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };

        void Flush()
        {
            if (paragraph.Count == 0) return;
            document.Blocks.Add(ParagraphFor(string.Join(' ', paragraph), new Thickness(0, 0, 0, 12)));
            paragraph.Clear();
        }

        void AddCode()
        {
            var block = new Paragraph(new Run(code.ToString().TrimEnd('\r', '\n')))
            {
                FontFamily = Theme.UiFont, FontSize = 13, Background = Theme.Line, Padding = new Thickness(10),
                Margin = new Thickness(0, 0, 0, 12)
            };
            document.Blocks.Add(block);
            code.Clear();
        }
    }

    private static Paragraph ParagraphFor(string value, Thickness margin)
    {
        var result = new Paragraph { Margin = margin };
        int offset = 0;
        foreach (Match token in InlinePattern().Matches(value))
        {
            if (token.Index > offset) result.Inlines.Add(new Run(value[offset..token.Index]));
            if (token.Groups[1].Success) result.Inlines.Add(new Run(token.Groups[1].Value) { Background = Theme.Line });
            else if (token.Groups[2].Success) result.Inlines.Add(new Bold(new Run(token.Groups[2].Value)));
            else if (token.Groups[3].Success) result.Inlines.Add(new Italic(new Run(token.Groups[3].Value)));
            else result.Inlines.Add(new Run(token.Groups[4].Value) { TextDecorations = TextDecorations.Underline });
            offset = token.Index + token.Length;
        }
        if (offset < value.Length) result.Inlines.Add(new Run(value[offset..]));
        return result;
    }

    [GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^([-+*]|\d+[.)])\s+(.+)$")]
    private static partial Regex ListItemPattern();

    [GeneratedRegex(@"^(?:-{3,}|\*{3,}|_{3,})$")]
    private static partial Regex RulePattern();

    [GeneratedRegex(@"`([^`]+)`|\*\*([^*]+)\*\*|\*([^*]+)\*|\[([^\]]+)\]\([^)]*\)")]
    private static partial Regex InlinePattern();
}
