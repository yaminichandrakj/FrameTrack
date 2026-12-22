using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FrameTrack;

/// <summary>The colour and font pickers of the settings window.</summary>
public sealed partial class SettingsWindow
{
    // ---------- test snapshots: render pickers to PNG off-screen, without touching the desktop ----------

    /// <summary>Set by --snapshot: panels must not take keyboard focus.</summary>
    public static bool SnapshotMode { get; set; }

    public void RenderSnapshots(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        var v = S.Groups.SelectMany(g => g.Values).FirstOrDefault(x => x.SensorId == "auto:cpu-load") ?? new MetricValue { SensorId = "auto:cpu-load" };
        var copy = new MetricValue { SensorId = v.SensorId, Name = v.Name };
        Snap(dir, "sensor", PickerPanel(copy, 560, () => { }));
        Snap(dir, "sensor-search-temp", PickerPanel(copy, 560, () => { }, "temp"));
        Snap(dir, "sensor-search-hot", PickerPanel(copy, 560, () => { }, "hot"));
        Snap(dir, "colour", ColourPanel(ParseColour(S.GoodColor), _ => { }));
        Snap(dir, "font", FontPanel(_ => { }, _ => { }));
        if (_updateHost.Content is Border banner)
        {
            _updateHost.Content = null;
            banner.Width = 720;
            var bw = new Border { Background = Res("Bg"), Padding = new Thickness(16), Child = banner };
            System.Windows.Documents.TextElement.SetForeground(bw, Res("Text"));
            Snap(dir, "update-banner", bw);
        }
        _c.SeedForSnapshot();
        _tab = "Settings";
        ShowTab("Settings");
        foreach (var (card, i) in _page.Children.OfType<Border>().Take(2).ToList().Select((x, i) => (x, i)))
        {
            _page.Children.Remove(card);
            card.Width = 720;
            var sw = new Border { Background = Res("Bg"), Padding = new Thickness(16), Child = card };
            System.Windows.Documents.TextElement.SetForeground(sw, Res("Text"));
            Snap(dir, i == 0 ? "when-card" : "games-card", sw);
        }
        _tab = "About";
        ShowTab("About");
        var updatesCard = _page.Children.OfType<Border>().ElementAt(1);
        _page.Children.Remove(updatesCard);
        updatesCard.Width = 720;
        var uw = new Border { Background = Res("Bg"), Padding = new Thickness(16), Child = updatesCard };
        System.Windows.Documents.TextElement.SetForeground(uw, Res("Text"));
        Snap(dir, "updates-card", uw);
        _tab = "Style";
        ShowTab("Style");
        var page = _page;
        _scroller.Content = null;
        page.Width = 720;
        // Render the colours card on its own (the whole tab is taller than a screen).
        var cards = page.Children.OfType<Border>().ToList();
        var last = cards[^1];
        page.Children.Remove(last);
        last.Width = 720;
        var wrap = new Border { Background = Res("Bg"), Padding = new Thickness(16), Child = last };
        System.Windows.Documents.TextElement.SetForeground(wrap, Res("Text"));
        Snap(dir, "colours-card", wrap);
    }

    private void Snap(string dir, string name, UIElement element)
    {
        var host = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Res("Bg"), ShowInTaskbar = false, ShowActivated = false,
            Left = -30000, Top = -30000, SizeToContent = SizeToContent.WidthAndHeight, Content = element, Topmost = false, Focusable = false,
        };
        host.Show();
        host.UpdateLayout();
        Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        host.UpdateLayout();
        var fe = (FrameworkElement)element;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(fe.ActualWidth * 1.5), (int)Math.Ceiling(fe.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        rtb.Render(fe);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
        using (var f = System.IO.File.Create(System.IO.Path.Combine(dir, name + ".png"))) enc.Save(f);
        host.Content = null;
        host.Close();
    }

    // ---------- shared: a field that opens a popup ----------

    private (Border field, Popup popup) PopupField(UIElement content, double minWidth)
    {
        var chevron = new Path
        {
            Data = Geometry.Parse("M0,0 L4.5,4.5 L9,0"), Stroke = Res("TextMuted"), StrokeThickness = 1.6,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        var dock = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Right);
        dock.Children.Add(chevron);
        dock.Children.Add(content);
        var field = new Border
        {
            Background = Res("Field"), BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6, 5, 12, 5), Child = dock, Cursor = Cursors.Hand, MinWidth = minWidth, MinHeight = 34,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        field.MouseEnter += (_, _) => field.BorderBrush = Res("LineBold");
        field.MouseLeave += (_, _) => field.BorderBrush = Res("LineStrong");
        var popup = new Popup { PlacementTarget = field, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade, VerticalOffset = 4 };
        return (field, popup);
    }

    private Border PopupCard(UIElement child, double width)
    {
        var card = new Border
        {
        Width = width, Background = Res("Card"), BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(12), Padding = new Thickness(12), Child = child, Margin = new Thickness(0, 0, 12, 12),
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5, Color = Colors.Black },
        };
        // Popups don't inherit the window's text colour.
        System.Windows.Documents.TextElement.SetForeground(card, Res("Text"));
        return card;
    }

    // ---------- colour picker ----------

    private static readonly string[] Palette =
    {
        "#FFFFFF", "#F5F5F6", "#C9CDD3", "#94969C", "#61646C", "#333741", "#161B26", "#0B0D10", "#000000",
        "#F04438", "#F97066", "#FB6514", "#FDB022", "#F5B841", "#17B26A", "#47CD89", "#15B79E", "#2E90FA",
        "#53B1FD", "#4C9FFF", "#6172F3", "#7A5AF8", "#9E77ED", "#EE46BC", "#F670C7", "#EAAA08", "#A3E635",
    };

    private static Color ParseColour(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return Colors.White; }
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static (double h, double s, double v) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
        double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }

    private static Color FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        var (r, g, b) = h < 60 ? (c, x, 0.0) : h < 120 ? (x, c, 0.0) : h < 180 ? (0.0, c, x) : h < 240 ? (0.0, x, c) : h < 300 ? (x, 0.0, c) : (c, 0.0, x);
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    private UIElement ColourRow(string label, Func<string> get, Action<string> set)
    {
        var swatch = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(5), BorderBrush = Res("LineBold"), BorderThickness = new Thickness(1), Background = new SolidColorBrush(ParseColour(get())) };
        var hexText = new TextBlock { Text = Hex(ParseColour(get())), Foreground = Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0), FontFamily = new FontFamily("Cascadia Mono, Consolas") };
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(swatch);
        content.Children.Add(hexText);
        var (field, popup) = PopupField(content, 150);

        void Changed(Color c)
        {
            set(Hex(c));
            swatch.Background = new SolidColorBrush(c);
            hexText.Text = Hex(c);
            Apply();
        }

        field.MouseLeftButtonUp += (_, _) =>
        {
            popup.Child = ColourPanel(ParseColour(get()), Changed);
            popup.IsOpen = true;
        };
        return Row(label, field);
    }

    private UIElement ColourPanel(Color start, Action<Color> changed)
    {
        const double W = 252, H = 150;
        var (hue, sat, val) = ToHsv(start);
        var stack = new StackPanel();

        // Quick picks.
        var palette = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        // Saturation / brightness square.
        var hueFill = new Rectangle { Fill = new SolidColorBrush(FromHsv(hue, 1, 1)) };
        var square = new Grid { Width = W, Height = H, ClipToBounds = true, Cursor = Cursors.Cross };
        square.Children.Add(hueFill);
        square.Children.Add(new Rectangle { Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) });
        square.Children.Add(new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
        var marker = new Ellipse { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        marker.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.8 };
        square.Children.Add(marker);
        var squareFrame = new Border { CornerRadius = new CornerRadius(8), Child = square, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left };
        square.Clip = new RectangleGeometry(new Rect(0, 0, W, H), 8, 8);

        // Hue strip.
        var rainbow = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (var i = 0; i <= 6; i++) rainbow.GradientStops.Add(new GradientStop(FromHsv(i * 60, 1, 1), i / 6.0));
        var hueBar = new Grid { Width = W, Height = 14, Margin = new Thickness(0, 12, 0, 0), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Left };
        hueBar.Children.Add(new Border { CornerRadius = new CornerRadius(7), Background = rainbow });
        var hueThumb = new Ellipse { Width = 16, Height = 16, Stroke = Brushes.White, StrokeThickness = 2.5, Fill = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, -1, 0, -1), IsHitTestVisible = false };
        hueThumb.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 3, ShadowDepth = 0, Opacity = 0.8 };
        hueBar.Children.Add(hueThumb);

        // Result + hex (for anyone who has a code).
        var result = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(8), BorderBrush = Res("LineBold"), BorderThickness = new Thickness(1) };
        var hexBox = new TextBox { Width = 100, Margin = new Thickness(10, 0, 0, 0), FontFamily = new FontFamily("Cascadia Mono, Consolas") };
        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        bottom.Children.Add(result);
        bottom.Children.Add(hexBox);
        bottom.Children.Add(new TextBlock { Text = "or type a code", Foreground = Res("TextSubtle"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) });

        var updatingHex = false;
        void Show(bool fromHex = false)
        {
            var c = FromHsv(hue, sat, val);
            hueFill.Fill = new SolidColorBrush(FromHsv(hue, 1, 1));
            marker.Margin = new Thickness(sat * W - 7, (1 - val) * H - 7, 0, 0);
            hueThumb.Margin = new Thickness(hue / 360 * (W - 16), -1, 0, -1);
            result.Background = new SolidColorBrush(c);
            if (!fromHex) { updatingHex = true; hexBox.Text = Hex(c); updatingHex = false; }
        }
        void Commit(bool fromHex = false) { Show(fromHex); changed(FromHsv(hue, sat, val)); }

        foreach (var hex in Palette)
        {
            var c = ParseColour(hex);
            var chip = new Border
            {
                Width = 22, Height = 22, CornerRadius = new CornerRadius(6), Background = new SolidColorBrush(c), Margin = new Thickness(0, 0, 6, 6),
                BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, ToolTip = hex,
            };
            chip.MouseEnter += (_, _) => chip.BorderBrush = Brushes.White;
            chip.MouseLeave += (_, _) => chip.BorderBrush = Res("LineStrong");
            chip.MouseLeftButtonUp += (_, _) => { (hue, sat, val) = ToHsv(c); Commit(); };
            palette.Children.Add(chip);
        }

        void SquareAt(Point p) { sat = Math.Clamp(p.X / W, 0, 1); val = 1 - Math.Clamp(p.Y / H, 0, 1); Commit(); }
        square.MouseLeftButtonDown += (_, e) => { square.CaptureMouse(); SquareAt(e.GetPosition(square)); };
        square.MouseMove += (_, e) => { if (square.IsMouseCaptured) SquareAt(e.GetPosition(square)); };
        square.MouseLeftButtonUp += (_, _) => square.ReleaseMouseCapture();

        void HueAt(Point p) { hue = Math.Clamp(p.X / W, 0, 0.9999) * 360; if (sat == 0 && val > 0) sat = 1; Commit(); }
        hueBar.MouseLeftButtonDown += (_, e) => { hueBar.CaptureMouse(); HueAt(e.GetPosition(hueBar)); };
        hueBar.MouseMove += (_, e) => { if (hueBar.IsMouseCaptured) HueAt(e.GetPosition(hueBar)); };
        hueBar.MouseLeftButtonUp += (_, _) => hueBar.ReleaseMouseCapture();

        hexBox.TextChanged += (_, _) =>
        {
            if (updatingHex) return;
            var t = hexBox.Text.Trim();
            if (!t.StartsWith('#')) t = "#" + t;
            if (t.Length != 7) return;
            try { (hue, sat, val) = ToHsv((Color)ColorConverter.ConvertFromString(t)); Commit(fromHex: true); } catch { }
        };

        stack.Children.Add(palette);
        stack.Children.Add(squareFrame);
        stack.Children.Add(hueBar);
        stack.Children.Add(bottom);
        Show();
        return PopupCard(stack, W + 26);
    }

    // ---------- font picker: search, and hovering a font previews it on the overlay ----------

    private static readonly string[] GoodOverlayFonts =
    {
        "Segoe UI Variable Display", "Segoe UI", "Bahnschrift", "Cascadia Mono", "Cascadia Code", "Consolas", "Arial", "Verdana", "Tahoma", "Calibri",
    };

    private static List<string>? _allFonts;

    private static List<string> AllFonts()
    {
        if (_allFonts != null) return _allFonts;
        var installed = Fonts.SystemFontFamilies.Select(f => f.Source).Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        var top = GoodOverlayFonts.Where(f => installed.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
        return _allFonts = top.Concat(installed.Where(f => !top.Contains(f, StringComparer.OrdinalIgnoreCase))).ToList();
    }

    private UIElement FontRow()
    {
        var nameText = new TextBlock { Text = S.FontFamily, FontFamily = new FontFamily(S.FontFamily), FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        var (field, popup) = PopupField(nameText, 260);
        field.MouseLeftButtonUp += (_, _) =>
        {
            var original = S.FontFamily;
            var committed = false;
            popup.Child = FontPanel(name => { S.FontFamily = name; Apply(); }, name =>
            {
                committed = true;
                S.FontFamily = name;
                nameText.Text = name;
                nameText.FontFamily = new FontFamily(name);
                popup.IsOpen = false;
                Apply();
            });
            popup.Closed += Revert;
            popup.IsOpen = true;

            void Revert(object? sender, EventArgs e)
            {
                popup.Closed -= Revert;
                if (committed || S.FontFamily == original) return;
                S.FontFamily = original;
                Apply();
            }
        };
        return Row("Font", field);
    }

    private UIElement FontPanel(Action<string> preview, Action<string> choose)
    {
        var fonts = AllFonts();
        var search = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
        var hint = new TextBlock { Text = $"Search {fonts.Count} fonts\u2026", Foreground = Res("TextSubtle"), IsHitTestVisible = false, Margin = new Thickness(11, 0, 0, 8), VerticalAlignment = VerticalAlignment.Center };
        var searchBox = new Grid();
        searchBox.Children.Add(search);
        searchBox.Children.Add(hint);

        // Each row shows the font name and a sample of overlay text drawn in that font.
        var template = (DataTemplate)XamlReader.Parse(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<StackPanel Margin='4,3'>" +
            "<TextBlock Text='{Binding}' FontSize='11.5' Foreground='#94969C'/>" +
            "<TextBlock Text='FPS 144   CPU 34%  62\u00b0   GPU 97%' FontFamily='{Binding}' FontSize='18' Foreground='#F5F5F6' TextTrimming='CharacterEllipsis'/>" +
            "</StackPanel></DataTemplate>");

        var itemStyle = new Style(typeof(ListBoxItem), (Style)FindResource("PickerItem"));
        itemStyle.Setters.Add(new EventSetter(MouseEnterEvent, new MouseEventHandler((s, _) => { if (s is ListBoxItem i && i.Content is string n) preview(n); })));
        itemStyle.Setters.Add(new EventSetter(MouseLeftButtonUpEvent, new MouseButtonEventHandler((s, _) => { if (s is ListBoxItem i && i.Content is string n) choose(n); })));
        var list = new ListBox
        {
            ItemTemplate = template, Height = 380, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = Res("Text"), ItemContainerStyle = itemStyle,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(list, true);
        VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);

        void Filter()
        {
            var words = search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            hint.Visibility = words.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            list.ItemsSource = words.Length == 0 ? fonts : fonts.Where(f => words.All(w => f.Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        }
        search.TextChanged += (_, _) => Filter();
        Filter();
        list.SelectedItem = fonts.FirstOrDefault(f => string.Equals(f, S.FontFamily, StringComparison.OrdinalIgnoreCase));
        if (list.SelectedItem != null) list.ScrollIntoView(list.SelectedItem);

        // Keyboard: arrows preview, Enter picks.
        list.SelectionChanged += (_, _) => { if (list.IsKeyboardFocusWithin && list.SelectedItem is string n) preview(n); };
        void Keys(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down && sender == search && list.Items.Count > 0) { list.SelectedIndex = 0; (list.ItemContainerGenerator.ContainerFromIndex(0) as UIElement)?.Focus(); e.Handled = true; }
            if (e.Key == Key.Enter && (list.SelectedItem as string ?? (list.Items.Count > 0 ? list.Items[0] as string : null)) is { } n) { choose(n); e.Handled = true; }
        }
        search.PreviewKeyDown += Keys;
        list.PreviewKeyDown += Keys;

        var stack = new DockPanel();
        DockPanel.SetDock(searchBox, Dock.Top);
        stack.Children.Add(searchBox);
        stack.Children.Add(new TextBlock { Text = "Point at a font to try it on the overlay; click to keep it.", Foreground = Res("TextSubtle"), FontSize = 12, Margin = new Thickness(2, 0, 0, 6) });
        DockPanel.SetDock(stack.Children[1], Dock.Top);
        stack.Children.Add(list);
        var card = PopupCard(stack, 400);
        if (!SnapshotMode) card.Loaded += (_, _) => search.Focus();
        return card;
    }
}
