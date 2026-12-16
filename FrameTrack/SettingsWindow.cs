using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FrameTrack;

/// <summary>Settings, built in code. Every change previews live on the overlay; closing the window saves.</summary>
public sealed class SettingsWindow : Window
{
    private readonly Controller _c;
    private readonly AppSettings _original;
    private readonly TabControl _tabs = new() { Margin = new Thickness(12, 12, 12, 0) };

    private static string Fmt(float v) => float.IsNaN(v) ? "n/a" : v.ToString("0.##", CultureInfo.InvariantCulture);

    private AppSettings S => _c.Settings;

    public SettingsWindow(Controller controller)
    {
        _c = controller;
        _original = controller.Settings.Clone();
        Title = "FrameTrack settings";
        Width = 640;
        Height = 720;
        MinWidth = 520;
        MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        Background = new SolidColorBrush(Color.FromRgb(0xF6, 0xF7, 0xF9));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12) };
        buttons.Children.Add(MakeButton("Reset look to defaults", ResetLook));
        buttons.Children.Add(MakeButton("Open settings file", () =>
            Process.Start(new ProcessStartInfo(AppSettings.FilePath) { UseShellExecute = true })));
        buttons.Children.Add(MakeButton("Revert", Revert));
        buttons.Children.Add(MakeButton("Done", Close, primary: true));

        var root = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(_tabs);
        Content = root;

        Closing += (_, _) => _c.ApplySettings(S, save: true);
        BuildTabs();
    }

    /// <summary>Called when settings change elsewhere (tray, hotkeys, dragging the overlay).</summary>
    public void SyncFromSettings()
    {
        var index = _tabs.SelectedIndex;
        BuildTabs();
        _tabs.SelectedIndex = index;
    }

    private void Apply() => _c.ApplySettings(S, save: false);

    private void Revert()
    {
        _c.ApplySettings(_original.Clone(), save: true);
        SyncFromSettings();
    }

    private void ResetLook()
    {
        var d = new AppSettings();
        S.Scale = d.Scale; S.ValueFontSize = d.ValueFontSize; S.LabelFontSize = d.LabelFontSize; S.UnitFontSize = d.UnitFontSize;
        S.ValueFontWeight = d.ValueFontWeight; S.LabelFontWeight = d.LabelFontWeight; S.FontFamily = d.FontFamily;
        S.PaddingX = d.PaddingX; S.PaddingY = d.PaddingY; S.GroupSpacing = d.GroupSpacing; S.ValueSpacing = d.ValueSpacing;
        S.LabelSpacing = d.LabelSpacing; S.CornerRadius = d.CornerRadius; S.BackgroundOpacity = d.BackgroundOpacity;
        S.BackgroundColor = d.BackgroundColor; S.ValueColor = d.ValueColor; S.LabelColor = d.LabelColor;
        S.WarnColor = d.WarnColor; S.CriticalColor = d.CriticalColor; S.OverlayOpacity = d.OverlayOpacity;
        S.ShowLabels = d.ShowLabels; S.ShowUnits = d.ShowUnits; S.ShowSeparators = d.ShowSeparators; S.TextShadow = d.TextShadow;
        S.Direction = d.Direction;
        Apply();
        SyncFromSettings();
    }

    private void BuildTabs()
    {
        _tabs.Items.Clear();
        _tabs.Items.Add(Tab("Look", BuildLook()));
        _tabs.Items.Add(Tab("Position", BuildPosition()));
        _tabs.Items.Add(Tab("Sensors", BuildSensors()));
        _tabs.Items.Add(Tab("Behaviour", BuildBehaviour()));
    }

    private static TabItem Tab(string header, UIElement content) => new()
    {
        Header = header,
        Padding = new Thickness(12, 4, 12, 4),
        Content = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = content,
            Padding = new Thickness(16, 12, 16, 16),
            Background = Brushes.White,
        },
    };

    // ---------- tabs ----------

    private UIElement BuildLook()
    {
        var p = new StackPanel();
        Heading(p, "Size");
        AddSlider(p, "Overall scale", 0.4, 4, 0.05, () => S.Scale, v => S.Scale = v, "0.00×");
        AddSlider(p, "Number size", 6, 40, 0.5, () => S.ValueFontSize, v => S.ValueFontSize = v, "0.#");
        AddSlider(p, "Label size", 5, 30, 0.5, () => S.LabelFontSize, v => S.LabelFontSize = v, "0.#");
        AddSlider(p, "Unit size", 5, 30, 0.5, () => S.UnitFontSize, v => S.UnitFontSize = v, "0.#");
        AddSlider(p, "Number weight", 300, 900, 100, () => S.ValueFontWeight, v => S.ValueFontWeight = (int)v, "0");
        AddSlider(p, "Label weight", 300, 900, 100, () => S.LabelFontWeight, v => S.LabelFontWeight = (int)v, "0");

        Heading(p, "Spacing");
        AddSlider(p, "Padding left/right", 0, 30, 0.5, () => S.PaddingX, v => S.PaddingX = v, "0.#");
        AddSlider(p, "Padding top/bottom", 0, 20, 0.5, () => S.PaddingY, v => S.PaddingY = v, "0.#");
        AddSlider(p, "Between groups", 0, 40, 0.5, () => S.GroupSpacing, v => S.GroupSpacing = v, "0.#");
        AddSlider(p, "Between values", 0, 20, 0.5, () => S.ValueSpacing, v => S.ValueSpacing = v, "0.#");
        AddSlider(p, "After label", 0, 20, 0.5, () => S.LabelSpacing, v => S.LabelSpacing = v, "0.#");
        AddSlider(p, "Corner radius", 0, 20, 0.5, () => S.CornerRadius, v => S.CornerRadius = v, "0.#");

        Heading(p, "Background and text");
        AddSlider(p, "Background opacity", 0, 1, 0.01, () => S.BackgroundOpacity, v => S.BackgroundOpacity = v, "0%");
        AddSlider(p, "Whole overlay opacity", 0.1, 1, 0.01, () => S.OverlayOpacity, v => S.OverlayOpacity = v, "0%");
        AddCombo(p, "Layout", () => S.Direction, v => S.Direction = v);
        AddCheck(p, "Show labels (CPU, GPU…)", () => S.ShowLabels, v => S.ShowLabels = v);
        AddCheck(p, "Show units (%, °)", () => S.ShowUnits, v => S.ShowUnits = v);
        AddCheck(p, "Show thin dividers between groups", () => S.ShowSeparators, v => S.ShowSeparators = v);
        AddCheck(p, "Text shadow (readable with no background)", () => S.TextShadow, v => S.TextShadow = v);

        Heading(p, "Colours and font");
        AddText(p, "Font family", () => S.FontFamily, v => S.FontFamily = v);
        AddText(p, "Background", () => S.BackgroundColor, v => S.BackgroundColor = v);
        AddText(p, "Numbers", () => S.ValueColor, v => S.ValueColor = v);
        AddText(p, "Labels and units", () => S.LabelColor, v => S.LabelColor = v);
        AddText(p, "Warning", () => S.WarnColor, v => S.WarnColor = v);
        AddText(p, "Critical", () => S.CriticalColor, v => S.CriticalColor = v);
        return p;
    }

    private UIElement BuildPosition()
    {
        var p = new StackPanel();
        Heading(p, "Placement");
        AddCombo(p, "Corner", () => S.Anchor, v => S.Anchor = v);
        var screens = System.Windows.Forms.Screen.AllScreens;
        var monitorNames = screens.Select((s, i) => $"{i + 1}: {s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? " (primary)" : "")}").ToArray();
        IndexCombo(p, "Monitor", monitorNames, () => S.MonitorIndex, v => S.MonitorIndex = v);
        AddSlider(p, "Distance from side", -200, 400, 1, () => S.MarginX, v => S.MarginX = v, "0");
        AddSlider(p, "Distance from top/bottom", 0, 400, 1, () => S.MarginY, v => S.MarginY = v, "0");
        Note(p, "Or place it by hand: the button below unlocks the overlay. Drag it anywhere, scroll over it to resize, " +
                "Shift+scroll to change the background. Double-click it or press Enter to lock it again (also Ctrl+Alt+F9).");
        p.Children.Add(MakeButton("Move / resize overlay by hand", () => _c.SetEditMode(true), primary: true, left: true));
        return p;
    }

    private UIElement BuildBehaviour()
    {
        var p = new StackPanel();
        Heading(p, "When to show");
        AddCombo(p, "Mode", () => S.Mode, v => { S.Mode = v; _c.SetMode(v); });
        Note(p, "Auto: shows only while a fullscreen or borderless game is in front. Always: shows all the time. Off: hidden until you press the toggle hotkey.");
        AddCheck(p, "In Auto, hide when I alt-tab out of the game", () => S.HideWhenGameNotFocused, v => S.HideWhenGameNotFocused = v);
        AddSlider(p, "Hide delay after leaving a game (ms)", 0, 10000, 100, () => S.AutoHideDelayMs, v => S.AutoHideDelayMs = (int)v, "0");

        Heading(p, "Games");
        Note(p, "Exe names that always count as games, even in a window (one per line).");
        AddList(p, () => S.GameProcesses, v => S.GameProcesses = v, 70);
        p.Children.Add(MakeButton("Add the last app I had in front", () =>
        {
            var exe = _c.LastForegroundExe;
            if (exe == null || S.GameProcesses.Contains(exe, StringComparer.OrdinalIgnoreCase)) return;
            S.GameProcesses.Add(exe);
            S.IgnoredProcesses.RemoveAll(x => string.Equals(x, exe, StringComparison.OrdinalIgnoreCase));
            Apply();
            SyncFromSettings();
        }, left: true));
        Note(p, "Exe names that never count as games, even fullscreen (browsers, video players…).");
        AddList(p, () => S.IgnoredProcesses, v => S.IgnoredProcesses = v, 140);

        Heading(p, "Hotkeys");
        AddText(p, "Show / hide overlay", () => S.HotkeyToggleOverlay, v => S.HotkeyToggleOverlay = v);
        AddText(p, "Cycle mode", () => S.HotkeyCycleMode, v => S.HotkeyCycleMode = v);
        AddText(p, "Move / resize", () => S.HotkeyEditPosition, v => S.HotkeyEditPosition = v);

        Heading(p, "System");
        AddCheck(p, "Start with Windows", () => S.StartWithWindows, v => S.StartWithWindows = v);
        AddSlider(p, "Sensor update interval (ms)", 100, 2000, 50, () => S.PollingRateMs, v => S.PollingRateMs = (int)v, "0");
        AddText(p, "PresentMon.exe path (blank = bundled copy)", () => S.PresentMonPath, v => S.PresentMonPath = v);
        Note(p, "Sensors: " + (_c.Sensors?.Status ?? "not started") + ". FPS (PresentMon): " + (_c.PresentMon?.Status ?? "not started") + ".");
        return p;
    }

    // ---------- sensors ----------

    private sealed record SensorChoice(string Id, string Display)
    {
        public override string ToString() => Display;
    }

    private List<SensorChoice> SensorChoices()
    {
        var list = new List<SensorChoice>
        {
            new(SensorService.Fps, "FPS (game in front, 1 s average)"),
            new(SensorService.FpsLow, "FPS 1% low (last 10 s)"),
            new(SensorService.Frametime, "Frame time (ms)"),
        };
        var latest = _c.Sensors?.Latest ?? new Dictionary<string, SensorInfo>();
        foreach (var (id, description) in SensorService.AutoIds)
            list.Add(new SensorChoice(id, latest.TryGetValue(id, out var a) ? $"{a.Name} = {Fmt(a.Value)}" : description));
        foreach (var s in latest.Values.Where(x => x.Id.StartsWith('/')).OrderBy(x => x.HardwareName).ThenBy(x => x.Type).ThenBy(x => x.Name))
            list.Add(new SensorChoice(s.Id, $"{s.HardwareName} \u00b7 {s.Name} ({s.Type}) = {Fmt(s.Value)}"));
        return list;
    }

    private UIElement BuildSensors()
    {
        var p = new StackPanel();
        var choices = SensorChoices();
        if (!choices.Any(c => c.Id.StartsWith('/')))
            Note(p, "Hardware sensors haven't loaded yet. Status: " + (_c.Sensors?.Status ?? "not started"));
        else
            Note(p, "Each group is a label followed by one or more values, e.g. \"CPU 34% 62°\". Untick to hide. " +
                    "Values turn amber at the warning level and red at the critical level (0 = never).");

        for (var gi = 0; gi < S.Groups.Count; gi++)
        {
            var g = S.Groups[gi];
            var index = gi;
            var box = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xE1, 0xE4, 0xE8)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 8, 0, 0),
            };
            var inner = new StackPanel();
            box.Child = inner;

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var enabled = new CheckBox { IsChecked = g.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
            enabled.Click += (_, _) => { g.Enabled = enabled.IsChecked == true; Apply(); };
            var label = new TextBox { Text = g.Label, Width = 90, VerticalContentAlignment = VerticalAlignment.Center };
            label.TextChanged += (_, _) => { g.Label = label.Text; Apply(); };
            var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            tools.Children.Add(SmallButton("↑", () => MoveGroup(index, -1)));
            tools.Children.Add(SmallButton("↓", () => MoveGroup(index, 1)));
            tools.Children.Add(SmallButton("+ value", () => { g.Values.Add(new MetricValue()); Apply(); SyncFromSettings(); }));
            tools.Children.Add(SmallButton("Remove group", () => { S.Groups.RemoveAt(index); Apply(); SyncFromSettings(); }));
            DockPanel.SetDock(enabled, Dock.Left);
            DockPanel.SetDock(label, Dock.Left);
            head.Children.Add(enabled);
            head.Children.Add(label);
            head.Children.Add(tools);
            inner.Children.Add(head);

            var grid = new Grid();
            foreach (var w in new[] { 22.0, double.NaN, 44, 40, 52, 48, 48, 26 })
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = double.IsNaN(w) ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
            grid.RowDefinitions.Add(new RowDefinition());
            string[] headers = { "", "Sensor", "Unit", "Dec.", "Divide", "Warn", "Crit", "" };
            for (var i = 0; i < headers.Length; i++)
                Put(grid, new TextBlock { Text = headers[i], FontSize = 11, Foreground = Brushes.Gray, Margin = new Thickness(2, 0, 2, 2) }, 0, i);

            for (var vi = 0; vi < g.Values.Count; vi++)
            {
                var v = g.Values[vi];
                var vIndex = vi;
                var row = vi + 1;
                grid.RowDefinitions.Add(new RowDefinition());

                var ve = new CheckBox { IsChecked = v.Enabled, VerticalAlignment = VerticalAlignment.Center };
                ve.Click += (_, _) => { v.Enabled = ve.IsChecked == true; Apply(); };
                Put(grid, ve, row, 0);

                var combo = new ComboBox { Margin = new Thickness(2), MaxDropDownHeight = 420 };
                var current = choices.FirstOrDefault(c => c.Id == v.SensorId);
                var items = new List<SensorChoice>(choices);
                if (current == null && !string.IsNullOrEmpty(v.SensorId)) { current = new SensorChoice(v.SensorId, v.SensorId + " (not found)"); items.Insert(0, current); }
                combo.ItemsSource = items;
                combo.SelectedItem = current;
                combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is SensorChoice sc) { v.SensorId = sc.Id; Apply(); } };
                Put(grid, combo, row, 1);

                Put(grid, Field(v.Unit, t => { v.Unit = t; Apply(); }), row, 2);
                Put(grid, NumField(v.Decimals, d => { v.Decimals = (int)d; Apply(); }), row, 3);
                Put(grid, NumField(v.Divisor, d => { v.Divisor = d == 0 ? 1 : d; Apply(); }), row, 4);
                Put(grid, NumField(v.Warn, d => { v.Warn = d; Apply(); }), row, 5);
                Put(grid, NumField(v.Critical, d => { v.Critical = d; Apply(); }), row, 6);
                Put(grid, SmallButton("✕", () => { g.Values.RemoveAt(vIndex); Apply(); SyncFromSettings(); }), row, 7);
            }
            inner.Children.Add(grid);
            p.Children.Add(box);
        }

        var add = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        add.Children.Add(MakeButton("+ Add group", () =>
        {
            S.Groups.Add(new MetricGroup { Label = "NEW", Values = { new MetricValue() } });
            Apply();
            SyncFromSettings();
        }, left: true));
        add.Children.Add(MakeButton("Restore default groups", () => { S.Groups = AppSettings.DefaultGroups(); Apply(); SyncFromSettings(); }, left: true));
        add.Children.Add(MakeButton("Refresh sensor values", SyncFromSettings, left: true));
        p.Children.Add(add);
        return p;
    }

    private void MoveGroup(int index, int delta)
    {
        var target = index + delta;
        if (target < 0 || target >= S.Groups.Count) return;
        (S.Groups[index], S.Groups[target]) = (S.Groups[target], S.Groups[index]);
        Apply();
        SyncFromSettings();
    }

    private static void Put(Grid g, UIElement e, int row, int col)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        g.Children.Add(e);
    }

    // ---------- small control helpers ----------

    private static void Heading(Panel p, string text) => p.Children.Add(new TextBlock
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeights.SemiBold,
        Margin = new Thickness(0, p.Children.Count == 0 ? 0 : 18, 0, 6),
    });

    private static void Note(Panel p, string text) => p.Children.Add(new TextBlock
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(0x5F, 0x67, 0x73)),
        FontSize = 12,
        Margin = new Thickness(0, 2, 0, 6),
    });

    private static Grid Row(Panel p, string label)
    {
        var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        g.Children.Add(t);
        p.Children.Add(g);
        return g;
    }

    private void AddSlider(Panel p, string label, double min, double max, double step, Func<double> get, Action<double> set, string format)
    {
        var g = Row(p, label);
        var dock = new DockPanel();
        var value = new TextBlock { Width = 60, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Brushes.DimGray };
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(get(), min, max), SmallChange = step, LargeChange = step * 5,
            TickFrequency = step, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center,
        };
        string Fmt(double v) => format.EndsWith("%") ? (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : v.ToString(format, CultureInfo.InvariantCulture);
        value.Text = Fmt(get());
        slider.ValueChanged += (_, e) => { set(e.NewValue); value.Text = Fmt(e.NewValue); Apply(); };
        DockPanel.SetDock(value, Dock.Right);
        dock.Children.Add(value);
        dock.Children.Add(slider);
        Grid.SetColumn(dock, 1);
        g.Children.Add(dock);
    }

    private void AddCheck(Panel p, string label, Func<bool> get, Action<bool> set)
    {
        var cb = new CheckBox { Content = label, IsChecked = get(), Margin = new Thickness(0, 4, 0, 4) };
        cb.Click += (_, _) => { set(cb.IsChecked == true); Apply(); };
        p.Children.Add(cb);
    }

    private void AddCombo<T>(Panel p, string label, Func<T> get, Action<T> set) where T : struct, Enum
    {
        var g = Row(p, label);
        var cb = new ComboBox { ItemsSource = Enum.GetValues<T>(), SelectedItem = get() };
        cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is T v) { set(v); Apply(); } };
        Grid.SetColumn(cb, 1);
        g.Children.Add(cb);
    }

    private void IndexCombo(Panel p, string label, string[] items, Func<int> get, Action<int> set)
    {
        var g = Row(p, label);
        var cb = new ComboBox { ItemsSource = items, SelectedIndex = Math.Clamp(get(), 0, Math.Max(0, items.Length - 1)) };
        cb.SelectionChanged += (_, _) => { if (cb.SelectedIndex >= 0) { set(cb.SelectedIndex); Apply(); } };
        Grid.SetColumn(cb, 1);
        g.Children.Add(cb);
    }

    private void AddText(Panel p, string label, Func<string> get, Action<string> set)
    {
        var g = Row(p, label);
        var tb = Field(get(), t => { set(t); Apply(); });
        Grid.SetColumn(tb, 1);
        g.Children.Add(tb);
    }

    private void AddList(Panel p, Func<List<string>> get, Action<List<string>> set, double height)
    {
        var tb = new TextBox
        {
            Text = string.Join(Environment.NewLine, get()),
            AcceptsReturn = true,
            Height = height,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
        };
        tb.LostFocus += (_, _) =>
        {
            set(tb.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            Apply();
        };
        p.Children.Add(tb);
    }

    private static TextBox Field(string text, Action<string> changed)
    {
        var tb = new TextBox { Text = text, Margin = new Thickness(2), VerticalContentAlignment = VerticalAlignment.Center };
        tb.TextChanged += (_, _) => changed(tb.Text);
        return tb;
    }

    private static TextBox NumField(double value, Action<double> changed)
    {
        var tb = new TextBox { Text = value.ToString(CultureInfo.InvariantCulture), Margin = new Thickness(2), VerticalContentAlignment = VerticalAlignment.Center };
        tb.TextChanged += (_, _) =>
        {
            if (double.TryParse(tb.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) changed(d);
        };
        return tb;
    }

    private static Button SmallButton(string text, Action click)
    {
        var b = new Button { Content = text, Padding = new Thickness(6, 1, 6, 1), Margin = new Thickness(2), MinWidth = 24 };
        b.Click += (_, _) => click();
        return b;
    }

    private static Button MakeButton(string text, Action click, bool primary = false, bool left = false)
    {
        var b = new Button
        {
            Content = text,
            Padding = new Thickness(12, 5, 12, 5),
            Margin = left ? new Thickness(0, 6, 8, 0) : new Thickness(8, 0, 0, 0),
            HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Stretch,
        };
        if (primary)
        {
            b.Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB));
            b.Foreground = Brushes.White;
            b.BorderBrush = b.Background;
        }
        b.Click += (_, _) => click();
        return b;
    }
}
