// SPDX-License-Identifier: GPL-2.0-only
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using AmericasLauncher.Services;

namespace AmericasLauncher.Controls;

/// <summary>
/// A scrolling, selectable log with ANSI colours. Keeps only the newest lines so a long run cannot fill memory.
/// </summary>
public sealed class AnsiLogBox : ScrollViewer
{
    private const int MaxChars = 200_000;
    private const int MaxLines = 2_500;

    private readonly SelectableTextBlock _text = new()
    {
        FontFamily = new FontFamily("monospace"),
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
    };
    // Per line: its character count and how many inlines it produced, so old lines can be dropped cheaply.
    private readonly Queue<(int Chars, int Inlines)> _lines = new();
    private readonly Dictionary<Color, IBrush> _brushes = new();
    private int _charCount;

    public AnsiLogBox()
    {
        Content = _text;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
    }

    internal void AppendLines(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;

        var atEnd = Offset.Y >= Extent.Height - Viewport.Height - 4;
        foreach (var line in lines)
        {
            var segments = TerminalText.Segments(line).ToArray();
            var total = segments.Sum(segment => segment.Text.Length);
            var clipped = Math.Max(0, total - MaxChars / 2 + 1);
            var skip = clipped;
            var inlines = 0;
            foreach (var segment in segments)
            {
                if (skip >= segment.Text.Length)
                {
                    skip -= segment.Text.Length;
                    continue;
                }
                _text.Inlines?.Add(CreateRun(segment.Text[skip..], segment.Style));
                inlines++;
                skip = 0;
            }
            _text.Inlines?.Add(new LineBreak());
            inlines++;

            var length = total - clipped + 1;
            _lines.Enqueue((length, inlines));
            _charCount += length;
            if (_charCount > MaxChars || _lines.Count > MaxLines)
            {
                while (_charCount > MaxChars / 2 || _lines.Count > MaxLines * 4 / 5)
                {
                    var old = _lines.Dequeue();
                    _charCount -= old.Chars;
                    _text.Inlines?.RemoveRange(0, Math.Min(old.Inlines, _text.Inlines.Count));
                }
            }
        }

        if (atEnd) ScrollToEnd();
    }

    private Run CreateRun(string text, TerminalText.Style style)
    {
        var run = new Run(text);
        var foreground = style.Foreground;
        if (style.Dim)
        {
            var baseColor = foreground ?? (_text.Foreground as ISolidColorBrush)?.Color ?? Colors.LightGray;
            foreground = Color.FromArgb(160, baseColor.R, baseColor.G, baseColor.B);
        }
        if (foreground is { } fg) run.Foreground = GetBrush(fg);
        if (style.Background is { } bg) run.Background = GetBrush(bg);
        if (style.Bold) run.FontWeight = FontWeight.Bold;
        if (style.Italic) run.FontStyle = FontStyle.Italic;
        if (style.Underline) run.TextDecorations = Avalonia.Media.TextDecorations.Underline;
        return run;
    }

    private IBrush GetBrush(Color color)
    {
        if (_brushes.TryGetValue(color, out var existing)) return existing;

        var brush = new SolidColorBrush(color);
        if (_brushes.Count < 512) _brushes[color] = brush;
        return brush;
    }
}
