using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FrameTrack;

/// <summary>
/// A small card in the corner that says a new version is out. It stays until a button is pressed: Windows'
/// own notifications vanish after a few seconds and never appear at all while Do not disturb is on.
/// It never takes the keyboard away from what you are doing.
/// </summary>
public sealed class UpdateNotice : Window
{
    private readonly Controller _c;
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold, FontSize = 15, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _text = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) };
    private readonly Button _update = new() { Content = "Update now" };

    public UpdateNotice(Controller c, Action later)
    {
        _c = c;
        Title = "FrameTrack update";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI");
        Foreground = (Brush)FindResource("Text");

        _text.Foreground = (Brush)FindResource("TextMuted");
        _update.Style = (Style)FindResource("PrimaryButton");
        _update.Click += (_, _) => _c.InstallUpdate();
        var news = new Button { Content = "What's new", Margin = new Thickness(8, 0, 0, 0) };
        news.Click += (_, _) => { if (_c.AvailableUpdate is { } u) Controller.OpenUrl(u.PageUrl); };
        var close = new Button { Content = "Later", Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => { later(); Close(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(_update);
        buttons.Children.Add(news);
        buttons.Children.Add(close);
        var stack = new StackPanel();
        stack.Children.Add(_title);
        stack.Children.Add(_text);
        stack.Children.Add(buttons);
        Content = new Border
        {
            Background = (Brush)FindResource("Card"), BorderBrush = (Brush)FindResource("LineStrong"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 16, 18, 16), Child = stack,
        };

        SizeChanged += (_, _) => Place();
        _c.UpdateStateChanged += Refresh;
        Closed += (_, _) => _c.UpdateStateChanged -= Refresh;
        Refresh();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 16;
        Top = area.Bottom - ActualHeight - 16;
    }

    private void Refresh()
    {
        if (_c.AvailableUpdate is not { } u) { Close(); return; }
        _title.Text = $"FrameTrack {u.Version.ToString(3)} is available";
        _text.Text = _c.UpdateBusy || _c.UpdateStatus.StartsWith("Update failed")
            ? _c.UpdateStatus : $"You have {UpdateService.CurrentVersion.ToString(3)}. It takes a few seconds and keeps your settings.";
        _update.IsEnabled = !_c.UpdateBusy && u.SetupUrl != null;
    }
}
