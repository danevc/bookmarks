using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Bookmarks;

// Маленькая плашка справа внизу. Не забирает фокус.
public static class Toast
{
    static Window? _w;
    static DispatcherTimer? _t;

    static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    public static void Show(string title, string? sub = null)
    {
        _t?.Stop();
        _w?.Close();

        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = title, Foreground = Res("Text"), FontSize = 14, FontWeight = FontWeights.SemiBold });
        if (sub != null)
            stack.Children.Add(new TextBlock { Text = sub, Foreground = Res("Muted"), FontSize = 12, Margin = new Thickness(0, 3, 0, 0) });

        var card = new Border
        {
            Background = Res("Panel"), BorderBrush = Res("Line"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 16, 12), Child = stack,
            Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 2, Opacity = 0.45 }
        };

        var w = new Window
        {
            WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
            ShowInTaskbar = false, Topmost = true, ShowActivated = false, ResizeMode = ResizeMode.NoResize, Opacity = 0,
            SizeToContent = SizeToContent.WidthAndHeight, FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            Content = new Border { Padding = new Thickness(14), Child = card }
        };
        w.SourceInitialized += (_, _) => Native.NoActivate(new WindowInteropHelper(w).Handle);
        w.Loaded += (_, _) =>
        {
            var wa = SystemParameters.WorkArea;
            w.Left = wa.Right - w.ActualWidth - 6;
            w.Top = wa.Bottom - w.ActualHeight - 6;
            w.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        };
        _w = w;
        w.Show();

        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
            fade.Completed += (_, _) =>
            {
                try { if (w.IsLoaded) w.Close(); } catch (InvalidOperationException) { }
                if (_w == w) _w = null;
            };
            w.BeginAnimation(UIElement.OpacityProperty, fade);
        };
        t.Start();
        _t = t;
    }
}
