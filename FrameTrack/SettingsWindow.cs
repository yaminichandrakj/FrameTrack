using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace FrameTrack;

/// <summary>
/// Settings in the style of CleanMeter: pill tabs, cards, a live preview, and the overlay mode always in the header.
/// Every change applies live; closing the window saves.
/// </summary>
public sealed partial class SettingsWindow : Window
{
    private readonly Controller _c;
    private readonly AppSettings _original;
    private readonly OverlayView _preview = new();
    private readonly StackPanel _page = new();
    private readonly ScrollViewer _scroller;
    private readonly ContentControl _modeHost = new();
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _recordStatus = new();
    private readonly ContentControl _updateHost = new();
    private readonly TextBlock _updateStatus = new() { TextWrapping = TextWrapping.Wrap };
    private string _tab = "Stats";
    private int _groupCounter;
    private readonly HashSet<MetricValue> _expanded = new();

    /// <summary>Tab to open first (used by --ui-preview --tab=Style).</summary>
    public static string StartTab { get; set; } = "Stats";

    private AppSettings S => _c.Settings;

    public SettingsWindow(Controller controller)
    {
        _c = controller;
        _original = controller.Settings.Clone();
        _tab = StartTab;
        Title = "FrameTrack";
        Width = 780;
        Height = 860;
        MinWidth = 640;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        Background = Res("Bg");
        Foreground = Res("Text");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        SourceInitialized += (_, _) => DarkTitleBar();

        _scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = _page,
            Padding = new Thickness(24, 4, 24, 24),
        };

        var root = new DockPanel();
        var header = BuildHeader();
        var footer = BuildFooter();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(_scroller);
        Content = root;

        _c.DataUpdated += OnData;
        _c.UpdateStateChanged += OnUpdateState;
        Closed += (_, _) => { _c.DataUpdated -= OnData; _c.UpdateStateChanged -= OnUpdateState; };
        Closing += (_, _) => _c.ApplySettings(S, save: true);

        _preview.Build(S);
        if (_c.Sensors?.Latest is { } latest) _preview.Update(latest);
        ShowTab(_tab);
        // Building a tab moves focus into it, which would scroll the page down; keep each tab opening at the top.
        _page.RequestBringIntoView += (_, e) => { if (DateTime.UtcNow < _suppressBringIntoViewUntil) e.Handled = true; };
        Loaded += (_, _) => Dispatcher.BeginInvoke(() => { Keyboard.ClearFocus(); _scroller.ScrollToTop(); }, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void OnUpdateState()
    {
        RefreshUpdateBanner();
        _updateStatus.Text = _c.UpdateStatus;
    }

    /// <summary>Opens a tab (used when the update notification is clicked).</summary>
    public void SelectTab(string name)
    {
        foreach (var rb in _tabs.Children.OfType<RadioButton>())
            if ((string)rb.Content == name) rb.IsChecked = true;
    }

    private void RefreshUpdateBanner()
    {
        if (_c.AvailableUpdate is not { } u) { _updateHost.Content = null; return; }
        var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Res("Green"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = $"FrameTrack {u.Version.ToString(3)} is available", FontWeight = FontWeights.SemiBold });
        text.Children.Add(new TextBlock
        {
            Text = _c.UpdateBusy || _c.UpdateStatus.StartsWith("Update failed") || _c.UpdateStatus.StartsWith("Downloaded")
                ? _c.UpdateStatus : $"You have {UpdateService.CurrentVersion.ToString(3)}. Updating keeps your settings.",
            Foreground = Res("TextMuted"), FontSize = 12, TextWrapping = TextWrapping.Wrap,
        });
        var install = Btn("Download and install", _c.InstallUpdate, "PrimaryButton");
        install.IsEnabled = !_c.UpdateBusy && u.SetupUrl != null;
        var page = Btn("What's new on GitHub", () => Controller.OpenUrl(u.PageUrl));
        page.Margin = new Thickness(8, 0, 0, 0);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(install);
        buttons.Children.Add(page);
        var dock = new DockPanel();
        DockPanel.SetDock(dot, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(dot);
        dock.Children.Add(buttons);
        dock.Children.Add(text);
        _updateHost.Content = new Border
        {
            Background = Res("Card"), BorderBrush = Res("Green"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 10, 12, 10), Margin = new Thickness(0, 0, 0, 14), Child = dock,
        };
    }

    private void OnData(IReadOnlyDictionary<string, SensorInfo> data)
    {
        _preview.Update(data);
        _recordStatus.Text = RecordText();
        // The Stats tab was built before hardware sensors were ready: rebuild it once they are.
        if (_tab == "Stats" && !_statsHadSensors && data.Keys.Any(k => k.StartsWith('/')) && !IsKeyboardFocusWithin)
            Rebuild();
    }

    private bool _statsHadSensors;

    /// <summary>Called when settings change elsewhere (tray, hotkeys, dragging the overlay).</summary>
    public void SyncFromSettings()
    {
        _modeHost.Content = ModeSwitch();
        _preview.Build(S);
        var offset = _scroller.VerticalOffset;
        ShowTab(_tab);
        _scroller.ScrollToVerticalOffset(offset);
    }

    private void Apply()
    {
        _c.ApplySettings(S, save: false);
        _preview.Build(S);
    }

    private void Rebuild()
    {
        Apply();
        var offset = _scroller.VerticalOffset;
        ShowTab(_tab);
        _scroller.UpdateLayout();
        _scroller.ScrollToVerticalOffset(offset);
    }

    // ---------- chrome ----------

    private UIElement BuildHeader()
    {
        var header = new StackPanel { Margin = new Thickness(24, 18, 24, 12) };

        var top = new DockPanel { LastChildFill = false };
        var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        brand.Children.Add(Logo());
        brand.Children.Add(new TextBlock { Text = "FrameTrack", FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(brand, Dock.Left);
        top.Children.Add(brand);

        var modeRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        modeRow.Children.Add(new TextBlock { Text = "Show overlay", Foreground = Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
        _modeHost.Content = ModeSwitch();
        modeRow.Children.Add(_modeHost);
        DockPanel.SetDock(modeRow, Dock.Right);
        top.Children.Add(modeRow);
        header.Children.Add(top);

        // Live preview on a game-like backdrop.
        var backdrop = new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Color.FromRgb(0x5B, 0x16, 0x14), 0),
            new GradientStop(Color.FromRgb(0xC2, 0x3B, 0x2C), 0.55),
            new GradientStop(Color.FromRgb(0xF0, 0x7A, 0x52), 1),
        }, new Point(0, 0), new Point(1, 1));
        var previewArea = new Grid { Height = 130 };
        previewArea.Children.Add(new TextBlock
        {
            Text = "LIVE PREVIEW", FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
            Margin = new Thickness(14, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        });
        previewArea.Children.Add(new Viewbox
        {
            Child = _preview,
            StretchDirection = StretchDirection.DownOnly,
            Margin = new Thickness(16, 28, 16, 14),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        header.Children.Add(new Border
        {
            Background = backdrop,
            CornerRadius = new CornerRadius(14),
            Margin = new Thickness(0, 16, 0, 16),
            Child = previewArea,
            ClipToBounds = true,
        });

        _updateHost.Margin = new Thickness(0, 0, 0, 0);
        header.Children.Add(_updateHost);
        RefreshUpdateBanner();

        foreach (var name in new[] { "Stats", "Style", "Settings", "About" })
        {
            var rb = new RadioButton { Content = name, GroupName = "tabs", Style = (Style)FindResource("Pill"), IsChecked = name == _tab };
            rb.Checked += (_, _) => { ShowTab(name); Dispatcher.BeginInvoke(() => _scroller.ScrollToTop(), System.Windows.Threading.DispatcherPriority.ContextIdle); };
            _tabs.Children.Add(rb);
        }
        header.Children.Add(_tabs);
        return header;
    }

    private UIElement BuildFooter()
    {
        var bar = new Border { BorderBrush = Res("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 12, 24, 14) };
        var dock = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Btn("Revert changes", Revert));
        var done = Btn("Done", Close, "PrimaryButton");
        done.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(done);
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(buttons);
        dock.Children.Add(new TextBlock { Text = "Changes apply instantly and save automatically.", Foreground = Res("TextSubtle"), VerticalAlignment = VerticalAlignment.Center });
        bar.Child = dock;
        return bar;
    }

    private UIElement ModeSwitch() => Segmented("mode", new[]
    {
        (OverlayMode.Auto, "In games"), (OverlayMode.Always, "Always"), (OverlayMode.Off, "Off"),
    }, () => S.Mode, v => _c.SetMode(v), apply: false);

    private void Revert()
    {
        _c.ApplySettings(_original.Clone(), save: true);
        SyncFromSettings();
    }

    private DateTime _suppressBringIntoViewUntil;

    private void ShowTab(string name)
    {
        _tab = name;
        _suppressBringIntoViewUntil = DateTime.UtcNow.AddMilliseconds(800);
        _page.Children.Clear();
        switch (name)
        {
            case "Stats": BuildStats(); break;
            case "Style": BuildStyle(); break;
            case "Settings": BuildSettings(); break;
            default: BuildAbout(); break;
        }
    }

    // ---------- Stats ----------

    private IReadOnlyDictionary<string, SensorInfo> Latest => _c.Sensors?.Latest ?? new Dictionary<string, SensorInfo>();

    private void BuildStats()
    {
        _statsHadSensors = Latest.Keys.Any(k => k.StartsWith('/'));
        if (!_statsHadSensors)
            _page.Children.Add(Note("Hardware sensors are still loading (" + (_c.Sensors?.Status ?? "not started") + "). Switch tabs to refresh the list."));

        for (var gi = 0; gi < S.Groups.Count; gi++)
            _page.Children.Add(GroupCard(S.Groups[gi], gi));

        var actions = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        actions.Children.Add(Btn("+ Add stat group", () =>
        {
            S.Groups.Add(new MetricGroup { Label = "NEW", Values = { new MetricValue { Name = "Value" } } });
            Rebuild();
        }));
        var restore = Btn("Restore default stats", () => { S.Groups = AppSettings.DefaultGroups(); Rebuild(); });
        restore.Margin = new Thickness(8, 0, 0, 0);
        actions.Children.Add(restore);
        _page.Children.Add(actions);
    }

    private UIElement GroupCard(MetricGroup g, int index)
    {
        var body = new StackPanel();

        // Header: enable + label + reorder/remove.
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var enabled = new CheckBox { IsChecked = g.Enabled, VerticalAlignment = VerticalAlignment.Center };
        enabled.Click += (_, _) => { g.Enabled = enabled.IsChecked == true; Apply(); };
        var label = new TextBox { Text = g.Label, Width = 110, Margin = new Thickness(12, 0, 0, 0), FontWeight = FontWeights.SemiBold };
        label.TextChanged += (_, _) => { g.Label = label.Text; Apply(); };
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        tools.Children.Add(Ghost("↑", "Move up", () => MoveGroup(index, -1)));
        tools.Children.Add(Ghost("↓", "Move down", () => MoveGroup(index, 1)));
        tools.Children.Add(Ghost("Remove", "Remove this group", () => { S.Groups.RemoveAt(index); Rebuild(); }));
        DockPanel.SetDock(enabled, Dock.Left);
        DockPanel.SetDock(label, Dock.Left);
        DockPanel.SetDock(tools, Dock.Right);
        head.Children.Add(enabled);
        head.Children.Add(label);
        head.Children.Add(tools);
        head.Children.Add(new TextBlock
        {
            Text = "label shown on the overlay", Foreground = Res("TextSubtle"), FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
        });
        body.Children.Add(head);

        // FPS extras, like CleanMeter's "Monitored app".
        if (g.Values.Any(v => v.SensorId is SensorService.Fps or SensorService.Frametime or SensorService.FpsLow))
        {
            var apps = new List<string> { "Auto (the game in front)" };
            apps.AddRange(_c.PresentMon?.CurrentApps() ?? new List<string>());
            if (!string.IsNullOrWhiteSpace(S.FpsApp) && !apps.Contains(S.FpsApp, StringComparer.OrdinalIgnoreCase)) apps.Add(S.FpsApp);
            var combo = new ComboBox { ItemsSource = apps, Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
            combo.SelectedIndex = string.IsNullOrWhiteSpace(S.FpsApp) ? 0 : apps.FindIndex(a => string.Equals(a, S.FpsApp, StringComparison.OrdinalIgnoreCase));
            combo.SelectionChanged += (_, _) => { S.FpsApp = combo.SelectedIndex <= 0 ? "" : (string)combo.SelectedItem; Apply(); };
            var row = Row("Monitored app", combo);
            row.Margin = new Thickness(30, 0, 0, 4);
            body.Children.Add(row);
            var graph = Check("Frame time graph", () => S.ShowFrametimeGraph, v => S.ShowFrametimeGraph = v);
            graph.Margin = new Thickness(30, 4, 0, 10);
            body.Children.Add(graph);
        }

        for (var vi = 0; vi < g.Values.Count; vi++)
            body.Children.Add(ValueRow(g, g.Values[vi], vi));

        var addValue = Ghost("+ Add value", "Add another value to this group", () => { g.Values.Add(new MetricValue { Name = "Value" }); Rebuild(); });
        addValue.HorizontalAlignment = HorizontalAlignment.Left;
        addValue.Margin = new Thickness(22, 4, 0, 0);
        body.Children.Add(addValue);

        return Card(null, body);
    }

    private UIElement ValueRow(MetricGroup g, MetricValue v, int index)
    {
        var block = new StackPanel { Margin = new Thickness(30, 4, 0, 4) };

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var on = new CheckBox { IsChecked = v.Enabled, VerticalAlignment = VerticalAlignment.Center };
        on.Click += (_, _) => { v.Enabled = on.IsChecked == true; Apply(); };
        var name = new TextBlock { Text = string.IsNullOrWhiteSpace(v.Name) ? "Value" : v.Name, Margin = new Thickness(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var combo = SensorPicker(v);
        var expanded = _expanded.Contains(v);
        var details = new WrapPanel { Margin = new Thickness(30, 10, 0, 0), Visibility = expanded ? Visibility.Visible : Visibility.Collapsed };
        var toggle = Ghost(expanded ? "Done" : "Edit", "Unit, thresholds, indicator and format", () => { });
        toggle.Margin = new Thickness(6, 0, 0, 0);
        toggle.Click += (_, _) =>
        {
            var show = details.Visibility != Visibility.Visible;
            details.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = show ? "Done" : "Edit";
            if (show) _expanded.Add(v); else _expanded.Remove(v);
        };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(combo, 2);
        Grid.SetColumn(toggle, 3);
        top.Children.Add(on);
        top.Children.Add(name);
        top.Children.Add(combo);
        top.Children.Add(toggle);
        block.Children.Add(top);

        // Details, with CleanMeter-style threshold boxes and coloured dots.
        details.Children.Add(Mini("Name", v.Name, 110, t => { v.Name = t; name.Text = t; }));
        details.Children.Add(Mini("Unit", v.Unit, 48, t => { v.Unit = t; Apply(); }));
        details.Children.Add(Mini("Decimals", v.Decimals.ToString(CultureInfo.InvariantCulture), 40, t => { if (int.TryParse(t, out var d)) { v.Decimals = Math.Clamp(d, 0, 3); Apply(); } }));
        details.Children.Add(Mini("Divide by", Num(v.Divisor), 56, t => { if (TryNum(t, out var d)) { v.Divisor = d == 0 ? 1 : d; Apply(); } }));
        details.Children.Add(Mini("Indicator max", Num(v.IndicatorMax), 56, t => { if (TryNum(t, out var d)) { v.IndicatorMax = Math.Max(0, d); Apply(); } }, "Value at which the ring or bar is full. 0 = no indicator for this value."));
        details.Children.Add(Mini("Warning", Num(v.Warn), 56, t => { if (TryNum(t, out var d)) { v.Warn = d; Apply(); } }, "Amber at or above this. 0 = off.", "Yellow"));
        details.Children.Add(Mini("Critical", Num(v.Critical), 56, t => { if (TryNum(t, out var d)) { v.Critical = d; Apply(); } }, "Red at or above this. 0 = off.", "Red"));
        var format = new ComboBox { ItemsSource = new[] { "Number", "Data rate (KB/s, MB/s)" }, SelectedIndex = v.Format == ValueFormat.DataRate ? 1 : 0, Width = 180 };
        format.SelectionChanged += (_, _) => { v.Format = format.SelectedIndex == 1 ? ValueFormat.DataRate : ValueFormat.Number; Apply(); };
        details.Children.Add(Labelled("Format", format));
        var remove = Ghost("Remove value", "Remove this value", () => { g.Values.RemoveAt(index); Rebuild(); });
        remove.VerticalAlignment = VerticalAlignment.Bottom;
        details.Children.Add(remove);
        block.Children.Add(details);
        return block;
    }

    // ---------- sensor picker: plain names, explanations, grouped; raw sensors behind search ----------

    private FrameworkElement SensorPicker(MetricValue v)
    {
        var latest = Latest;
        latest.TryGetValue(v.SensorId, out var info);
        var entry = SensorCatalog.Describe(v.SensorId, info);

        var title = new TextBlock { Text = entry.Recommended || info == null ? entry.Title : $"{entry.Title} \u00b7 {SensorCatalog.TypeWord(info)}", TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var where = new TextBlock
        {
            Text = entry.Recommended ? entry.Category : info?.HardwareName ?? "",
            Foreground = Res("TextSubtle"), FontSize = 12, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var value = new TextBlock { Text = SensorCatalog.FormatValue(info), Foreground = Res("TextMuted"), Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var chevron = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M0,0 L4.5,4.5 L9,0"), Stroke = Res("TextMuted"), StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center,
        };
        var dock = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Right);
        DockPanel.SetDock(value, Dock.Right);
        dock.Children.Add(chevron);
        dock.Children.Add(value);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        left.Children.Add(title);
        left.Children.Add(where);
        dock.Children.Add(left);

        var field = new Border
        {
            Background = Res("Field"), BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 7, 12, 7), Child = dock, Cursor = Cursors.Hand, ToolTip = entry.Description, MinHeight = 32,
        };
        field.MouseEnter += (_, _) => field.BorderBrush = Res("LineBold");
        field.MouseLeave += (_, _) => field.BorderBrush = Res("LineStrong");

        var popup = new Popup { PlacementTarget = field, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, VerticalOffset = 4 };
        field.MouseLeftButtonUp += (_, _) =>
        {
            popup.Child = PickerPanel(v, Math.Max(field.ActualWidth, 560), () => popup.IsOpen = false);
            popup.IsOpen = true;
        };
        return field;
    }

    private UIElement PickerPanel(MetricValue v, double width, Action close, string initialSearch = "")
    {
        var latest = Latest;
        var search = new TextBox { Margin = new Thickness(4, 4, 4, 8) };
        var hint = new TextBlock { Text = "Search every sensor: temperature, fan, clock, power\u2026", Foreground = Res("TextSubtle"), IsHitTestVisible = false, Margin = new Thickness(15, 0, 0, 4), VerticalAlignment = VerticalAlignment.Center };
        var searchBox = new Grid();
        searchBox.Children.Add(search);
        searchBox.Children.Add(hint);
        var list = new StackPanel();
        var scroller = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 440 };
        var showAll = false;

        var raw = latest.Values.Where(x => x.Id.StartsWith('/')).Select(x => (entry: SensorCatalog.Describe(x.Id, x), info: (SensorInfo?)x)).ToList();
        var recommended = SensorCatalog.Recommended.Select(e => (entry: e, info: latest.TryGetValue(e.Id, out var i) ? i : null)).ToList();

        void Choose(SensorEntry e)
        {
            v.SensorId = e.Id;
            v.Unit = e.Unit;
            v.Decimals = e.Decimals;
            v.Divisor = e.Divisor;
            v.Format = e.Format;
            v.IndicatorMax = e.IndicatorMax;
            if (string.IsNullOrWhiteSpace(v.Name) || v.Name == "Value") v.Name = e.ShortName;
            close();
            Rebuild();
        }

        UIElement Header(string text, bool first) => new TextBlock
        {
            Text = text.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Res("TextMuted"),
            Margin = new Thickness(10, first ? 4 : 14, 0, 4),
        };

        UIElement Item(SensorEntry e, SensorInfo? info, bool showHardware)
        {
            var selected = string.Equals(e.Id, v.SensorId, StringComparison.OrdinalIgnoreCase);
            var text = new StackPanel();
            var head = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            head.Inlines.Add(new System.Windows.Documents.Run(e.Title));
            if (!e.Recommended && info != null)
                head.Inlines.Add(new System.Windows.Documents.Run("  " + SensorCatalog.TypeWord(info)) { Foreground = Res("TextMuted"), FontWeight = FontWeights.Normal });
            text.Children.Add(head);
            text.Children.Add(new TextBlock { Text = e.Description, Foreground = Res("TextMuted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            if (e.Recommended && info != null && e.Id.StartsWith("auto:"))
                text.Children.Add(new TextBlock { Text = $"Reads \u201c{info.Name.Split('\u2192').Last().Trim()}\u201d on {info.HardwareName}", Foreground = Res("TextSubtle"), FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            else if (showHardware && info != null)
                text.Children.Add(new TextBlock { Text = info.HardwareName, Foreground = Res("TextSubtle"), FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) });

            var val = new TextBlock { Text = SensorCatalog.FormatValue(info), Foreground = Res("Text"), Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top, FontWeight = FontWeights.SemiBold };
            var row = new DockPanel();
            DockPanel.SetDock(val, Dock.Right);
            row.Children.Add(val);
            row.Children.Add(text);
            var idle = selected ? Res("LineStrong") : Brushes.Transparent;
            var b = new Border { Child = row, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(8), Background = idle, Cursor = Cursors.Hand };
            b.MouseEnter += (_, _) => b.Background = Res("FieldHover");
            b.MouseLeave += (_, _) => b.Background = idle;
            b.MouseLeftButtonUp += (_, _) => Choose(e);
            return b;
        }

        void Fill()
        {
            list.Children.Clear();
            var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            hint.Visibility = words.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

            if (words.Length > 0)
            {
                bool Match((SensorEntry entry, SensorInfo? info) x)
                {
                    var hay = $"{x.entry.Title} {x.entry.Description} {x.entry.Category} {x.info?.HardwareName} {x.info?.Type} {(x.info != null ? SensorCatalog.TypeWord(x.info) : "")}";
                    return words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase));
                }
                var hits = recommended.Where(Match).Concat(raw.Where(Match)).Take(150).ToList();
                if (hits.Count == 0) list.Children.Add(new TextBlock { Text = "Nothing matches.", Foreground = Res("TextMuted"), Margin = new Thickness(10, 8, 0, 8) });
                var first = true;
                foreach (var cat in SensorCatalog.CategoryOrder)
                {
                    var inCat = hits.Where(h => h.entry.Category == cat).ToList();
                    if (inCat.Count == 0) continue;
                    list.Children.Add(Header(cat, first));
                    first = false;
                    foreach (var h in inCat) list.Children.Add(Item(h.entry, h.info, true));
                }
                return;
            }

            list.Children.Add(new TextBlock
            {
                Text = "Recommended: these find the right sensor on any PC.", Foreground = Res("TextSubtle"), FontSize = 12, Margin = new Thickness(10, 0, 0, 2),
            });
            var firstHeader = true;
            foreach (var cat in SensorCatalog.CategoryOrder)
            {
                var inCat = recommended.Where(r => r.entry.Category == cat).ToList();
                if (inCat.Count == 0) continue;
                list.Children.Add(Header(cat, firstHeader));
                firstHeader = false;
                foreach (var r in inCat) list.Children.Add(Item(r.entry, r.info, false));
            }

            var toggle = Ghost(showAll ? "Hide the full sensor list" : $"Show every hardware sensor ({raw.Count}, advanced)", "Every reading LibreHardwareMonitor finds on this PC", () => { showAll = !showAll; Fill(); });
            toggle.HorizontalAlignment = HorizontalAlignment.Left;
            toggle.Margin = new Thickness(2, 14, 0, 4);
            list.Children.Add(toggle);
            if (!showAll) return;

            foreach (var cat in SensorCatalog.CategoryOrder)
            {
                foreach (var hw in raw.Where(r => r.entry.Category == cat).GroupBy(r => r.info!.HardwareName))
                {
                    list.Children.Add(Header($"{cat} \u00b7 {hw.Key}", false));
                    foreach (var r in hw.OrderBy(r => SensorCatalog.TypeWord(r.info!)).ThenBy(r => r.entry.Title))
                        list.Children.Add(Item(r.entry, r.info, false));
                }
            }
        }

        search.TextChanged += (_, _) => { Fill(); scroller.ScrollToTop(); };
        Fill();

        var stack = new DockPanel();
        DockPanel.SetDock(searchBox, Dock.Top);
        stack.Children.Add(searchBox);
        stack.Children.Add(scroller);
        var panel = new Border
        {
            Width = width, Background = Res("Card"), BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(6), Child = stack,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5, Color = Colors.Black },
            Margin = new Thickness(0, 0, 12, 12),
        };
        // Popups don't inherit the window's text colour.
        System.Windows.Documents.TextElement.SetForeground(panel, Res("Text"));
        if (!SnapshotMode) panel.Loaded += (_, _) => search.Focus();
        search.Text = initialSearch;
        return panel;
    }

    private void MoveGroup(int index, int delta)
    {
        var target = index + delta;
        if (target < 0 || target >= S.Groups.Count) return;
        (S.Groups[index], S.Groups[target]) = (S.Groups[target], S.Groups[index]);
        Rebuild();
    }

    // ---------- Style ----------

    private void BuildStyle()
    {
        var look = new StackPanel();
        look.Children.Add(Row("Style", Segmented("style", new[] { (OverlayStyle.Compact, "Compact bar"), (OverlayStyle.Pills, "Pills") }, () => S.Style, v => S.Style = v)));
        look.Children.Add(Row("Orientation", Segmented("dir", new[] { (LayoutDirection.Horizontal, "Horizontal"), (LayoutDirection.Vertical, "Vertical") }, () => S.Direction, v => S.Direction = v)));
        look.Children.Add(Row("Graph", Segmented("ind", new[] { (IndicatorStyle.None, "None"), (IndicatorStyle.Ring, "Ring"), (IndicatorStyle.Bar, "Bar") }, () => S.Indicator, v => S.Indicator = v)));
        look.Children.Add(Row("Temperature", Segmented("temp", new[] { (TemperatureUnit.Celsius, "°C"), (TemperatureUnit.Fahrenheit, "°F") }, () => S.TemperatureUnit, v => S.TemperatureUnit = v)));
        var checks = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        checks.Children.Add(Check("Labels", () => S.ShowLabels, v => S.ShowLabels = v));
        checks.Children.Add(Check("Units", () => S.ShowUnits, v => S.ShowUnits = v));
        checks.Children.Add(Check("Dividers", () => S.ShowSeparators, v => S.ShowSeparators = v));
        checks.Children.Add(Check("Text shadow", () => S.TextShadow, v => S.TextShadow = v));
        checks.Children.Add(Check("Colour numbers by threshold", () => S.ColorValuesByThreshold, v => S.ColorValuesByThreshold = v));
        checks.Children.Add(Check("Frame time graph", () => S.ShowFrametimeGraph, v => S.ShowFrametimeGraph = v));
        foreach (FrameworkElement c in checks.Children) c.Margin = new Thickness(0, 6, 22, 6);
        look.Children.Add(checks);
        _page.Children.Add(Card("Look", look));

        var pos = new StackPanel();
        var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 0, 0, 0) };
        foreach (var (a, text) in new[]
        {
            (Anchor.TopLeft, "Top left"), (Anchor.TopCenter, "Top middle"), (Anchor.TopRight, "Top right"),
            (Anchor.BottomLeft, "Bottom left"), (Anchor.BottomCenter, "Bottom middle"), (Anchor.BottomRight, "Bottom right"),
        })
        {
            var anchor = a;
            var rb = new RadioButton { Content = text, GroupName = "anchor", Style = (Style)FindResource("Pill"), IsChecked = S.Anchor == anchor, Margin = new Thickness(0, 0, 8, 8) };
            rb.Checked += (_, _) => { S.Anchor = anchor; Rebuild(); };
            grid.Children.Add(rb);
        }
        pos.Children.Add(grid);
        var custom = new RadioButton
        {
            Content = "Custom \u2014 drag it anywhere", GroupName = "anchor", Style = (Style)FindResource("Pill"),
            IsChecked = S.Anchor == Anchor.Custom, Margin = new Thickness(0, 0, 8, 14),
        };
        custom.Checked += (_, _) => { _c.UseCustomPosition(); Rebuild(); };
        pos.Children.Add(custom);

        pos.Children.Add(Switch("Lock position",
            _c.IsEditing
                ? "Unlocked: drag the overlay anywhere. It snaps to screen edges and centre lines (hold Alt to place freely). Arrow keys nudge it, Shift+arrows by 10 px, scroll resizes, Shift+scroll changes the background. Press Enter or double-click it to lock."
                : "Locked: clicks go through to your game. Turn this off to drag the overlay.",
            () => !_c.IsEditing, v => { _c.SetEditMode(!v); Rebuild(); }));

        var screens = System.Windows.Forms.Screen.AllScreens;
        var monitors = screens.Select((s, i) => $"Display {i + 1}  ({s.Bounds.Width}\u00d7{s.Bounds.Height}){(s.Primary ? "  primary" : "")}").ToArray();
        var monitor = new ComboBox { ItemsSource = monitors, SelectedIndex = Math.Clamp(S.MonitorIndex, 0, Math.Max(0, monitors.Length - 1)), Width = 280, HorizontalAlignment = HorizontalAlignment.Left };
        monitor.SelectionChanged += (_, _) => { if (monitor.SelectedIndex >= 0) { S.MonitorIndex = monitor.SelectedIndex; Apply(); } };
        pos.Children.Add(Row("Monitor", monitor));

        if (S.Anchor == Anchor.Custom)
        {
            string SideX(int a) => a switch { 1 => "centre", 2 => "right edge", _ => "left edge" };
            string SideY(int a) => a switch { 1 => "middle", 2 => "bottom edge", _ => "top edge" };
            pos.Children.Add(SliderRow("Distance from " + SideX(S.CustomAlignX), S.CustomAlignX == 1 ? -1500 : 0, 1500, 1, () => S.CustomX, v => S.CustomX = v, "0' px'"));
            pos.Children.Add(SliderRow("Distance from " + SideY(S.CustomAlignY), S.CustomAlignY == 1 ? -1000 : 0, 1000, 1, () => S.CustomY, v => S.CustomY = v, "0' px'"));
        }
        else
        {
            var centred = S.Anchor is Anchor.TopCenter or Anchor.BottomCenter;
            pos.Children.Add(SliderRow(centred ? "Shift sideways" : "Gap from the side", centred ? -600 : 0, 600, 1, () => S.MarginX, v => S.MarginX = v, "0' px'"));
            pos.Children.Add(SliderRow(S.Anchor is Anchor.BottomLeft or Anchor.BottomCenter or Anchor.BottomRight ? "Gap from the bottom" : "Gap from the top", 0, 600, 1, () => S.MarginY, v => S.MarginY = v, "0' px'"));
            pos.Children.Add(Note("0 px sits flush against the screen edge; corners touching the edge are drawn square."));
        }
        _page.Children.Add(Card("Position", pos));

        var size = new StackPanel();
        size.Children.Add(SliderRow("Overall scale", 0.4, 4, 0.05, () => S.Scale, v => S.Scale = v, "0.00×"));
        size.Children.Add(SliderRow("Number size", 6, 40, 0.5, () => S.ValueFontSize, v => S.ValueFontSize = v, "0.#"));
        size.Children.Add(SliderRow("Label size", 5, 30, 0.5, () => S.LabelFontSize, v => S.LabelFontSize = v, "0.#"));
        size.Children.Add(SliderRow("Unit size", 5, 30, 0.5, () => S.UnitFontSize, v => S.UnitFontSize = v, "0.#"));
        size.Children.Add(SliderRow("Number weight", 300, 900, 100, () => S.ValueFontWeight, v => S.ValueFontWeight = (int)v, "0"));
        size.Children.Add(SliderRow("Label weight", 300, 900, 100, () => S.LabelFontWeight, v => S.LabelFontWeight = (int)v, "0"));
        _page.Children.Add(Card("Size", size));

        var spacing = new StackPanel();
        spacing.Children.Add(SliderRow("Padding left/right", 0, 30, 0.5, () => S.PaddingX, v => S.PaddingX = v, "0.#"));
        spacing.Children.Add(SliderRow("Padding top/bottom", 0, 20, 0.5, () => S.PaddingY, v => S.PaddingY = v, "0.#"));
        spacing.Children.Add(SliderRow("Between groups", 0, 40, 0.5, () => S.GroupSpacing, v => S.GroupSpacing = v, "0.#"));
        spacing.Children.Add(SliderRow("Between values", 0, 20, 0.5, () => S.ValueSpacing, v => S.ValueSpacing = v, "0.#"));
        spacing.Children.Add(SliderRow("After label", 0, 20, 0.5, () => S.LabelSpacing, v => S.LabelSpacing = v, "0.#"));
        spacing.Children.Add(SliderRow("Corner radius", 0, 20, 0.5, () => S.CornerRadius, v => S.CornerRadius = v, "0.#"));
        _page.Children.Add(Card("Spacing", spacing));

        var opacity = new StackPanel();
        opacity.Children.Add(SliderRow("Background", 0, 1, 0.01, () => S.BackgroundOpacity, v => S.BackgroundOpacity = v, "%"));
        opacity.Children.Add(SliderRow("Whole overlay", 0.1, 1, 0.01, () => S.OverlayOpacity, v => S.OverlayOpacity = v, "%"));
        _page.Children.Add(Card("Opacity", opacity));

        var colours = new StackPanel();
        colours.Children.Add(ColourRow("Background", () => S.BackgroundColor, v => S.BackgroundColor = v));
        colours.Children.Add(ColourRow("Numbers", () => S.ValueColor, v => S.ValueColor = v));
        colours.Children.Add(ColourRow("Labels and units", () => S.LabelColor, v => S.LabelColor = v));
        colours.Children.Add(ColourRow("Good (graph)", () => S.GoodColor, v => S.GoodColor = v));
        colours.Children.Add(ColourRow("Warning", () => S.WarnColor, v => S.WarnColor = v));
        colours.Children.Add(ColourRow("Critical", () => S.CriticalColor, v => S.CriticalColor = v));
        colours.Children.Add(FontRow());
        var reset = Btn("Reset look to defaults", ResetLook);
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Margin = new Thickness(0, 12, 0, 0);
        colours.Children.Add(reset);
        _page.Children.Add(Card("Colours and font", colours));
    }

    private void ResetLook()
    {
        var d = new AppSettings();
        S.Scale = d.Scale; S.ValueFontSize = d.ValueFontSize; S.LabelFontSize = d.LabelFontSize; S.UnitFontSize = d.UnitFontSize;
        S.ValueFontWeight = d.ValueFontWeight; S.LabelFontWeight = d.LabelFontWeight; S.FontFamily = d.FontFamily;
        S.PaddingX = d.PaddingX; S.PaddingY = d.PaddingY; S.GroupSpacing = d.GroupSpacing; S.ValueSpacing = d.ValueSpacing;
        S.LabelSpacing = d.LabelSpacing; S.CornerRadius = d.CornerRadius; S.BackgroundOpacity = d.BackgroundOpacity;
        S.BackgroundColor = d.BackgroundColor; S.ValueColor = d.ValueColor; S.LabelColor = d.LabelColor; S.GoodColor = d.GoodColor;
        S.WarnColor = d.WarnColor; S.CriticalColor = d.CriticalColor; S.OverlayOpacity = d.OverlayOpacity;
        S.ShowLabels = d.ShowLabels; S.ShowUnits = d.ShowUnits; S.ShowSeparators = d.ShowSeparators; S.TextShadow = d.TextShadow;
        S.Direction = d.Direction; S.Style = d.Style; S.Indicator = d.Indicator; S.ColorValuesByThreshold = d.ColorValuesByThreshold;
        Rebuild();
    }

    // ---------- Settings ----------

    private void BuildSettings()
    {
        var when = new StackPanel();
        when.Children.Add(Row("Show overlay", Segmented("mode2", new[]
        {
            (OverlayMode.Auto, "Only in games"), (OverlayMode.Always, "Always"), (OverlayMode.Off, "Off"),
        }, () => S.Mode, v => { _c.SetMode(v); }, apply: false)));
        when.Children.Add(Note("Only in games: shows while a fullscreen or borderless game is in front. Always: shows all the time, everywhere. Off: hidden until you press the show/hide hotkey."));
        when.Children.Add(Switch("Hide when I alt-tab out of the game", "In \"Only in games\" mode.", () => S.HideWhenGameNotFocused, v => S.HideWhenGameNotFocused = v));
        when.Children.Add(SliderRow("Hide delay after leaving a game", 0, 10000, 100, () => S.AutoHideDelayMs, v => S.AutoHideDelayMs = (int)v, "0' ms'"));
        when.Children.Add(Switch("Keep out of screenshots", "The overlay stays off screenshots and recordings, and hides while you pick an area with Win+Shift+S. Turn this off to capture your stats.",
            () => S.HideFromScreenshots, v => S.HideFromScreenshots = v));
        _page.Children.Add(Card("When to show", when));

        var games = new StackPanel();
        if (_c.RecentApps.Count > 0)
        {
            games.Children.Add(Note("Recently in front. If the overlay shows up over one of these when it shouldn't, choose Never."));
            foreach (var exe in _c.RecentApps) games.Children.Add(RecentAppRow(exe));
        }
        var always = Note("Apps that always count as games, even in a window (one exe per line):");
        if (_c.RecentApps.Count > 0) always.Margin = new Thickness(0, 14, 0, 6);
        games.Children.Add(always);
        games.Children.Add(ProcessList(() => S.GameProcesses, v => S.GameProcesses = v, 80));
        games.Children.Add(Note("Apps that never count as games, even fullscreen (browsers, video players...):"));
        games.Children.Add(ProcessList(() => S.IgnoredProcesses, v => S.IgnoredProcesses = v, 140));
        _page.Children.Add(Card("Games", games));

        var keys = new StackPanel();
        keys.Children.Add(TextRow("Show / hide overlay", () => S.HotkeyToggleOverlay, v => S.HotkeyToggleOverlay = v));
        keys.Children.Add(TextRow("Cycle mode", () => S.HotkeyCycleMode, v => S.HotkeyCycleMode = v));
        keys.Children.Add(TextRow("Move / resize", () => S.HotkeyEditPosition, v => S.HotkeyEditPosition = v));
        keys.Children.Add(TextRow("Start / stop recording", () => S.HotkeyRecord, v => S.HotkeyRecord = v));
        keys.Children.Add(Note("Hotkey changes take effect when you close this window."));
        _page.Children.Add(Card("Hotkeys", keys));

        var general = new StackPanel();
        general.Children.Add(Switch("Start with Windows", "Starts at sign-in, without an admin prompt.", () => S.StartWithWindows, v => S.StartWithWindows = v));
        general.Children.Add(SliderRow("Update interval", 100, 2000, 50, () => S.PollingRateMs, v => S.PollingRateMs = (int)v, "0' ms'"));
        _page.Children.Add(Card("General", general));

        var burn = new StackPanel();
        burn.Children.Add(Switch("Pixel shift", "Nudges the overlay a few pixels now and then, to protect OLED screens from burn-in.", () => S.PixelShift, v => S.PixelShift = v));
        burn.Children.Add(SliderRow("Shift distance", 1, 10, 1, () => S.PixelShiftDistance, v => S.PixelShiftDistance = (int)v, "0' px'"));
        burn.Children.Add(SliderRow("Shift every", 10, 600, 10, () => S.PixelShiftIntervalSec, v => S.PixelShiftIntervalSec = (int)v, "0' s'"));
        _page.Children.Add(Card("Burn-in protection", burn));

        var rec = new StackPanel();
        rec.Children.Add(Note("Records every shown stat to a CSV file (one row per update), for benchmarking."));
        var recRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
        recRow.Children.Add(Btn(_c.IsRecording ? "Stop recording" : "Start recording", () => { _c.ToggleRecording(); Rebuild(); }, _c.IsRecording ? "PrimaryButton" : null));
        var open = Btn("Open recordings folder", () => { System.IO.Directory.CreateDirectory(Controller.RecordingsFolder); Process.Start(new ProcessStartInfo(Controller.RecordingsFolder) { UseShellExecute = true }); });
        open.Margin = new Thickness(8, 0, 0, 0);
        recRow.Children.Add(open);
        rec.Children.Add(recRow);
        _recordStatus.Text = RecordText();
        _recordStatus.Foreground = Res("TextMuted");
        _recordStatus.Margin = new Thickness(0, 10, 0, 0);
        if (_recordStatus.Parent is Panel oldParent) oldParent.Children.Remove(_recordStatus);
        rec.Children.Add(_recordStatus);
        _page.Children.Add(Card("Recording", rec));

        var adv = new StackPanel();
        adv.Children.Add(TextRow("PresentMon.exe path", () => S.PresentMonPath, v => S.PresentMonPath = v));
        adv.Children.Add(Note("Leave blank to use the copy installed with FrameTrack."));
        adv.Children.Add(Note("Sensors: " + (_c.Sensors?.Status ?? "not started") + "    FPS: " + (_c.PresentMon?.Status ?? "not started")));
        var file = Btn("Open settings file", () => Process.Start(new ProcessStartInfo(AppSettings.FilePath) { UseShellExecute = true }));
        file.HorizontalAlignment = HorizontalAlignment.Left;
        file.Margin = new Thickness(0, 8, 0, 0);
        adv.Children.Add(file);
        _page.Children.Add(Card("Advanced", adv));
    }

    private string RecordText() =>
        _c.IsRecording ? $"Recording to {System.IO.Path.GetFileName(_c.RecordingFile)}  ·  {_c.RecordedRows} rows" : "Not recording.";

    // ---------- About ----------

    private void BuildAbout()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";
        var about = new StackPanel();
        about.Children.Add(new TextBlock { Text = "FrameTrack " + version, FontSize = 16, FontWeight = FontWeights.SemiBold });
        about.Children.Add(Note("A compact, game-aware FPS and hardware overlay."));
        about.Children.Add(Note("Sensors by LibreHardwareMonitor (MPL-2.0). Frame timing by Intel PresentMon (MIT). FrameTrack is MIT licensed."));
        var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        links.Children.Add(Btn("GitHub page", () => OpenUrl("https://github.com/yaminichandrakj/FrameTrack")));
        var rel = Btn("All releases", () => OpenUrl(UpdateService.ReleasesPage));
        rel.Margin = new Thickness(8, 0, 0, 0);
        links.Children.Add(rel);
        about.Children.Add(links);
        _page.Children.Add(Card("About", about));

        var updates = new StackPanel();
        updates.Children.Add(Switch("Check for updates automatically", "Looks at GitHub when FrameTrack starts and every hour, and shows a small card when a new version is out.",
            () => S.CheckForUpdates, v => S.CheckForUpdates = v));
        var check = Btn("Check now", () => _ = _c.CheckForUpdatesAsync(manual: true));
        check.HorizontalAlignment = HorizontalAlignment.Left;
        check.Margin = new Thickness(0, 6, 0, 0);
        updates.Children.Add(check);
        _updateStatus.Text = string.IsNullOrEmpty(_c.UpdateStatus) ? $"You have FrameTrack {UpdateService.CurrentVersion.ToString(3)}." : _c.UpdateStatus;
        _updateStatus.Foreground = Res("TextMuted");
        _updateStatus.Margin = new Thickness(0, 10, 0, 0);
        if (_updateStatus.Parent is Panel oldParent) oldParent.Children.Remove(_updateStatus);
        updates.Children.Add(_updateStatus);
        updates.Children.Add(Note("\u201cDownload and install\u201d gets the installer from GitHub, checks it against the release's checksum, then installs it and restarts FrameTrack. Your settings are kept."));
        _page.Children.Add(Card("Updates", updates));

        var keys = new StackPanel();
        foreach (var (k, what) in new[]
        {
            (S.HotkeyToggleOverlay, "Show / hide the overlay"), (S.HotkeyCycleMode, "Cycle mode: in games, always, off"),
            (S.HotkeyEditPosition, "Move / resize the overlay"), (S.HotkeyRecord, "Start / stop recording"),
        })
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var key = new Border { Background = Res("Field"), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Child = new TextBlock { Text = k, FontFamily = new FontFamily("Cascadia Mono, Consolas") }, Width = 140 };
            DockPanel.SetDock(key, Dock.Left);
            row.Children.Add(key);
            row.Children.Add(new TextBlock { Text = what, Foreground = Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) });
            keys.Children.Add(row);
        }
        _page.Children.Add(Card("Hotkeys", keys));
    }

    private static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    // ---------- building blocks ----------

    private Brush Res(string key) => (Brush)FindResource(key);

    private Border Card(string? title, UIElement content)
    {
        var stack = new StackPanel();
        if (title != null)
            stack.Children.Add(new TextBlock
            {
                Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Res("TextMuted"),
                Margin = new Thickness(0, 0, 0, 14),
            });
        stack.Children.Add(content);
        return new Border
        {
            Background = Res("Card"),
            BorderBrush = Res("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 16, 20, 16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = stack,
        };
    }

    private TextBlock Note(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Res("TextMuted"), FontSize = 12, Margin = new Thickness(0, 2, 0, 8),
    };

    private Grid Row(string label, UIElement control)
    {
        var g = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 12, 0) });
        if (control is FrameworkElement fe && fe.HorizontalAlignment == HorizontalAlignment.Stretch && control is not Slider && control is not TextBox && control is not DockPanel)
            fe.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(control, 1);
        g.Children.Add(control);
        return g;
    }

    private UIElement Segmented<T>(string group, (T value, string label)[] options, Func<T> get, Action<T> set, bool apply = true)
    {
        var name = group + "_" + (++_groupCounter);
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (value, label) in options)
        {
            var v = value;
            var rb = new RadioButton { Content = label, GroupName = name, Style = (Style)FindResource("Segment"), IsChecked = EqualityComparer<T>.Default.Equals(get(), v) };
            rb.Checked += (_, _) =>
            {
                if (EqualityComparer<T>.Default.Equals(get(), v)) return;
                set(v);
                if (apply) Apply();
            };
            panel.Children.Add(rb);
        }
        return new Border
        {
            Background = Res("Field"), BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Child = panel, HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    private UIElement SliderRow(string label, double min, double max, double step, Func<double> get, Action<double> set, string format)
    {
        var dock = new DockPanel();
        string Fmt(double v) => format == "%" ? (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : v.ToString(format, CultureInfo.InvariantCulture);
        var value = new TextBlock { Width = 64, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Foreground = Res("TextMuted"), Text = Fmt(get()) };
        var slider = new Slider
        {
            Minimum = min, Maximum = max, Value = Math.Clamp(get(), min, max), SmallChange = step, LargeChange = step * 5,
            TickFrequency = step, IsSnapToTickEnabled = true, VerticalAlignment = VerticalAlignment.Center,
        };
        slider.ValueChanged += (_, e) => { set(e.NewValue); value.Text = Fmt(e.NewValue); Apply(); };
        DockPanel.SetDock(value, Dock.Right);
        dock.Children.Add(value);
        dock.Children.Add(slider);
        return Row(label, dock);
    }

    private CheckBox Check(string label, Func<bool> get, Action<bool> set)
    {
        var cb = new CheckBox { Content = label, IsChecked = get() };
        cb.Checked += (_, _) => { if (!get()) { set(true); Apply(); } }; cb.Unchecked += (_, _) => { if (get()) { set(false); Apply(); } };
        return cb;
    }

    private UIElement Switch(string label, string? description, Func<bool> get, Action<bool> set)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = label });
        if (description != null)
            content.Children.Add(new TextBlock { Text = description, Foreground = Res("TextMuted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var cb = new CheckBox { Content = content, IsChecked = get(), Style = (Style)FindResource("Switch"), Margin = new Thickness(0, 6, 0, 6) };
        cb.Checked += (_, _) => { if (!get()) { set(true); Apply(); } }; cb.Unchecked += (_, _) => { if (get()) { set(false); Apply(); } };
        return cb;
    }

    private UIElement TextRow(string label, Func<string> get, Action<string> set)
    {
        var tb = new TextBox { Text = get() };
        tb.TextChanged += (_, _) => { set(tb.Text); Apply(); };
        return Row(label, tb);
    }

    /// <summary>One recently used app, with a choice of how FrameTrack treats it.</summary>
    private UIElement RecentAppRow(string exe)
    {
        bool Has(List<string> list) => list.Any(x => string.Equals(x.Trim(), exe, StringComparison.OrdinalIgnoreCase));
        var isGame = Has(S.GameProcesses);
        var isNever = !isGame && Has(S.IgnoredProcesses);
        var name = new TextBlock { Text = exe, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var state = isGame ? "Always a game" : isNever ? "Never a game"
            : string.Equals(exe, _c.LastGameExe, StringComparison.OrdinalIgnoreCase) ? "The overlay showed for this" : "Automatic";
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(name);
        info.Children.Add(new TextBlock { Text = state, FontSize = 12, Foreground = Res("TextMuted") });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var yes = Btn("Always", () => { _c.SetIsGame(exe, true); Rebuild(); });
        yes.IsEnabled = !isGame;
        var no = Btn("Never", () => { _c.SetIsGame(exe, false); Rebuild(); });
        no.IsEnabled = !isNever;
        no.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(yes);
        buttons.Children.Add(no);
        var dock = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(buttons);
        dock.Children.Add(info);
        return dock;
    }

    private UIElement ProcessList(Func<List<string>> get, Action<List<string>> set, double height)
    {
        var tb = new TextBox
        {
            Text = string.Join(Environment.NewLine, get()),
            AcceptsReturn = true,
            Height = height,
            VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 12,
        };
        tb.LostFocus += (_, _) =>
        {
            set(tb.Text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            Apply();
        };
        return tb;
    }

    private UIElement Mini(string label, string text, double width, Action<string> changed, string? tip = null, string? dotColour = null)
    {
        var tb = new TextBox { Text = text, Width = width, Padding = new Thickness(6, 4, 6, 4), ToolTip = tip };
        tb.TextChanged += (_, _) => changed(tb.Text);
        return Labelled(label, tb, dotColour, tip);
    }

    private UIElement Labelled(string label, FrameworkElement control, string? dotColour = null, string? tip = null)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        if (dotColour != null)
            head.Children.Add(new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = Res(dotColour), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = Res("TextMuted") });
        var stack = new StackPanel { Margin = new Thickness(0, 0, 12, 6), ToolTip = tip };
        stack.Children.Add(head);
        stack.Children.Add(control);
        return stack;
    }

    private static string Num(double d) => d.ToString(CultureInfo.InvariantCulture);
    private static bool TryNum(string t, out double d) => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out d);

    private Button Btn(string text, Action click, string? style = null)
    {
        var b = new Button { Content = text };
        if (style != null) b.Style = (Style)FindResource(style);
        b.Click += (_, _) => click();
        return b;
    }

    private Button Ghost(string text, string tip, Action click)
    {
        var b = Btn(text, click, "GhostButton");
        b.ToolTip = tip;
        return b;
    }

    private UIElement Logo()
    {
        var canvas = new Canvas { Width = 28, Height = 28 };
        canvas.Children.Add(new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(7), Background = Res("Field") });
        void Bar(double x, double y, double h, Brush b)
        {
            var r = new Border { Width = 4, Height = h, Background = b, CornerRadius = new CornerRadius(1) };
            Canvas.SetLeft(r, x);
            Canvas.SetTop(r, y);
            canvas.Children.Add(r);
        }
        Bar(6, 15, 7, Res("Text"));
        Bar(12, 7, 15, new SolidColorBrush(Color.FromRgb(0x4C, 0x9F, 0xFF)));
        Bar(18, 11, 11, Res("Text"));
        return canvas;
    }

    // ---------- dark title bar ----------

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private void DarkTitleBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var on = 1;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        var caption = 0x001D110C; // #0C111D as COLORREF (BGR)
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int)); // DWMWA_CAPTION_COLOR (Windows 11)
    }
}
