// SPDX-License-Identifier: GPL-2.0-only
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AmericasLauncher.Services;

/// <summary>
/// Launcher language (English, Russian, Spanish, French or Turkish). The interface text is written in English in XAML and in code; this class
/// swaps it for the translation on screen: <see cref="T"/> translates one string, and <see cref="ApplyAll"/> walks every open
/// window and translates the text it finds (it keeps the English original, so switching back restores it). While a translation is
/// on, a timer repeats the walk so text that code sets later is translated too. Logs and release notes stay in English.
/// </summary>
public static partial class Localizer
{
    public const string English = "en";
    public const string Russian = "ru";
    public const string Spanish = "es";
    public const string French = "fr";
    public const string Turkish = "tr";

    /// <summary>True while a language other than English is on.</summary>
    public static bool Translating => Language != English;

    public static string Language { get; private set; } = English;

    // ---------------------------------------------------------------- translation

    private static readonly Dictionary<string, string> Exact = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<(Regex Pattern, string Target)> Patterns = new();
    private static readonly ConcurrentDictionary<string, string> Cache = new();
    private static readonly Regex Placeholder = new(@"\{(n?)(\d)\}", RegexOptions.CultureInvariant);
    private static string _loadedFor = "";

    // The translation table of the language on (Russian or Spanish), read again when the language changes.
    private static void Load()
    {
        if (_loadedFor == Language) return;
        _loadedFor = Language;
        Exact.Clear();
        Patterns.Clear();
        Cache.Clear();
        var data = Language == Spanish ? EsData : Language == French ? FrData : Language == Turkish ? TrData : RuData;
        foreach (var raw in data.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#') continue;
            var at = line.IndexOf(" ||| ", StringComparison.Ordinal);
            if (at < 0) continue;
            Add(line[..at], line[(at + 5)..]);
        }
    }

    private static void Add(string english, string translation)
    {
        if (!Placeholder.IsMatch(english))
        {
            Exact[english] = translation;
            return;
        }
        var sb = new StringBuilder("^");
        var pos = 0;
        foreach (Match m in Placeholder.Matches(english))
        {
            sb.Append(Regex.Escape(english[pos..m.Index]));
            sb.Append(m.Groups[1].Length > 0 ? $"(?<g{m.Groups[2].Value}>\\d+)" : $"(?<g{m.Groups[2].Value}>.+?)");
            pos = m.Index + m.Length;
        }
        sb.Append(Regex.Escape(english[pos..])).Append('$');
        Patterns.Add((new Regex(sb.ToString(), RegexOptions.Singleline | RegexOptions.CultureInvariant), translation));
    }

    /// <summary>The text in the current language (the text itself when it has no translation or the language is English).</summary>
    public static string T(string text)
    {
        if (!Translating || string.IsNullOrEmpty(text)) return text;
        Load();
        if (Cache.Count > 4000) Cache.Clear();
        return Cache.GetOrAdd(text, Translate);
    }

    private static string Translate(string s)
    {
        if (Exact.TryGetValue(s, out var exact)) return MatchCase(s, exact);

        // The same text with spaces around it.
        var trimmed = s.Trim();
        if (trimmed.Length > 0 && trimmed.Length != s.Length)
        {
            var inner = Translate(trimmed);
            if (inner != trimmed)
            {
                var start = s.Length - s.TrimStart().Length;
                return s[..start] + inner + s[(start + trimmed.Length)..];
            }
        }

        foreach (var (pattern, target) in Patterns)
        {
            var m = pattern.Match(s);
            if (!m.Success) continue;
            return Placeholder.Replace(target, p =>
            {
                var g = m.Groups["g" + p.Groups[2].Value];
                return g.Success ? Translate(g.Value) : p.Value;
            });
        }

        // A text of several lines: each line on its own.
        if (s.Contains('\n'))
        {
            var lines = s.Split('\n');
            var changed = false;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var cr = line.EndsWith('\r');
                var core = cr ? line[..^1] : line;
                if (core.Length == 0) continue;
                var t = Translate(core);
                if (t == core) continue;
                lines[i] = cr ? t + "\r" : t;
                changed = true;
            }
            if (changed) return string.Join("\n", lines);
        }
        return s;
    }

    // Text that was all capitals in English (a label shown in capitals) stays in capitals.
    private static string MatchCase(string source, string translation)
    {
        var hasLetter = false;
        foreach (var c in source)
        {
            if (char.IsLower(c)) return translation;
            if (char.IsUpper(c)) hasLetter = true;
        }
        return hasLetter ? translation.ToUpperInvariant() : translation;
    }

    // ---------------------------------------------------------------- the screen

    private sealed class Slot { public string? Original; public string? Shown; }
    private sealed class Entry { public readonly Slot[] Slots = { new(), new(), new(), new(), new() }; }

    private static readonly ConditionalWeakTable<object, Entry> Entries = new();
    private static DispatcherTimer? _timer;

    /// <summary>The open windows of the desktop application.</summary>
    private static IEnumerable<Window> OpenWindows =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows ?? Enumerable.Empty<Window>();

    /// <summary>Sets the language and updates every open window. Russian keeps a timer running for text that code sets later.</summary>
    public static void SetLanguage(string language)
    {
        Language = language == Russian ? Russian : language == Spanish ? Spanish : language == French ? French : language == Turkish ? Turkish : English;
        Cache.Clear();
        ApplyAll();
        if (Translating)
        {
            _timer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, OnTick);
            _timer.Start();
        }
        else
        {
            _timer?.Stop();
        }
    }

    private static void OnTick(object? sender, EventArgs e) => ApplyAll();

    public static void ApplyAll()
    {
        foreach (var window in OpenWindows.ToList())
            Apply(window);
    }

    /// <summary>Translates (or, in English, restores) the text under <paramref name="root"/>.</summary>
    public static void Apply(Visual root)
    {
        try { Walk(root, new HashSet<object>()); }
        catch { /* the interface must never break over a translation */ }
    }

    private static void Walk(Visual d, HashSet<object> seen)
    {
        if (!seen.Add(d)) return;
        Handle(d);
        foreach (var child in d.GetVisualChildren())
            Walk(child, seen);
        if (d is ILogical logical)
            foreach (var child in logical.LogicalChildren.OfType<Visual>())
                Walk(child, seen);
    }

    private static void Handle(Visual d)
    {
        // Text set by code or binding is set with SetCurrentValue, so a binding stays in place.
        if (d is TextBlock tb && tb.IsSet(TextBlock.TextProperty))
        {
            var t = Next(tb, 0, tb.Text);
            if (t != null) tb.SetCurrentValue(TextBlock.TextProperty, t);
        }
        else if (d is Run run)
        {
            var t = Next(run, 0, run.Text);
            if (t != null) run.SetCurrentValue(Run.TextProperty, t);
        }

        // Items of a drop-down are left alone: the box shows a copy of the selected item that would not follow.
        if (d is ContentControl cc && d is not ComboBoxItem && cc.Content is string content)
        {
            var t = Next(cc, 1, content);
            if (t != null) cc.SetCurrentValue(ContentControl.ContentProperty, t);
        }
        if (d is HeaderedContentControl hc && hc.Header is string header)
        {
            var t = Next(hc, 3, header);
            if (t != null) hc.SetCurrentValue(HeaderedContentControl.HeaderProperty, t);
        }
        if (d is Window w && !string.IsNullOrEmpty(w.Title))
        {
            var t = Next(w, 4, w.Title);
            if (t != null) w.SetCurrentValue(Window.TitleProperty, t);
        }
        if (d is Control fe && ToolTip.GetTip(fe) is string tip)
        {
            var t = Next(fe, 2, tip);
            if (t != null) fe.SetCurrentValue(ToolTip.TipProperty, t);
        }
    }

    private static Dictionary<string, string>? _toEnglish;

    // Every translated text of the Russian and Spanish tables, mapped to its English original (exact entries only).
    private static string ToEnglish(string text)
    {
        if (_toEnglish == null)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var data in new[] { RuData, EsData, FrData, TrData })
                foreach (var raw in data.Split('\n'))
                {
                    var line = raw.TrimEnd('\r');
                    if (line.Length == 0 || line[0] == '#') continue;
                    var at = line.IndexOf(" ||| ", StringComparison.Ordinal);
                    if (at < 0) continue;
                    var english = line[..at].Trim();
                    var translated = line[(at + 5)..].Trim();
                    if (english.Length == 0 || translated.Length == 0 || Placeholder.IsMatch(english)) continue;
                    map.TryAdd(translated, english);
                }
            _toEnglish = map;
        }
        var core = text.Trim();
        if (core.Length == 0 || !_toEnglish.TryGetValue(core, out var original)) return text;
        var lead = text.Length - text.TrimStart().Length;
        var trail = text.Length - text.TrimEnd().Length;
        return text[..lead] + original + text[(text.Length - trail)..];
    }

    /// <summary>
    /// The text to show for one property, or null when it already shows it. A property is remembered by its English original;
    /// text that code changed since the last pass is a new original.
    /// </summary>
    private static string? Next(object owner, int slot, string? current)
    {
        if (string.IsNullOrEmpty(current)) return null;
        // Back in English: any text still in another language's translation goes back to its English original.
        // This does not depend on what was remembered for the control, so nothing is left in the old language.
        if (!Translating)
        {
            var english = ToEnglish(current);
            return english == current ? null : english;
        }
        if (!Entries.TryGetValue(owner, out var entry))
        {
            if (!Translating) return null;
            if (T(current) == current) return null;
            entry = Entries.GetOrCreateValue(owner);
        }
        var s = entry.Slots[slot];
        if (s.Shown == null || current != s.Shown) s.Original = current;
        var target = Translating ? T(s.Original!) : s.Original!;
        s.Shown = target;
        return target == current ? null : target;
    }
}

public enum MessageBoxButton { OK, OKCancel, YesNo, YesNoCancel }

public enum MessageBoxResult { None, OK, Cancel, Yes, No }

public enum MessageBoxImage { None, Information, Warning, Error, Question }

/// <summary>A small message dialog with the text and title in the launcher language (Avalonia has no MessageBox).</summary>
public static class LocBox
{
    public static Task<MessageBoxResult> Show(string text, string caption, MessageBoxButton button, MessageBoxImage icon) =>
        Show(Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d ? d.MainWindow : null,
            text, caption, button, icon);

    public static Task<MessageBoxResult> Show(Window? owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon)
    {
        var tcs = new TaskCompletionSource<MessageBoxResult>();
        var window = new Window
        {
            Title = Localizer.T(caption),
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            MinWidth = 360,
            MaxWidth = 640,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
        };

        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 16, 0, 0) };
        void Add(string label, MessageBoxResult result, bool isDefault = false)
        {
            var b = new Button { Content = Localizer.T(label), MinWidth = 90, IsDefault = isDefault };
            b.Click += (_, _) => { window.Close(); tcs.TrySetResult(result); };
            buttons.Children.Add(b);
        }
        switch (button)
        {
            case MessageBoxButton.OK: Add("OK", MessageBoxResult.OK, true); break;
            case MessageBoxButton.OKCancel: Add("OK", MessageBoxResult.OK, true); Add("Cancel", MessageBoxResult.Cancel); break;
            case MessageBoxButton.YesNo: Add("Yes", MessageBoxResult.Yes, true); Add("No", MessageBoxResult.No); break;
            default: Add("Yes", MessageBoxResult.Yes, true); Add("No", MessageBoxResult.No); Add("Cancel", MessageBoxResult.Cancel); break;
        }

        window.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Children =
            {
                new TextBlock { Text = Localizer.T(text), TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                buttons,
            },
        };
        window.Closed += (_, _) => tcs.TrySetResult(MessageBoxResult.None);

        if (owner != null) window.Show(owner); else window.Show();
        return tcs.Task;
    }
}
