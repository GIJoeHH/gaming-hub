using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GamingHub.Services;

namespace GamingHub;

/// <summary>
/// Kleiner Hinweis „📸 gespeichert“ unten rechts. Nimmt dem Spiel nie den Fokus,
/// ist durchklickbar und taucht selbst auf keinem Screenshot auf.
/// </summary>
public sealed class ShotToast : Window
{
    private readonly TextBlock _text = new() { Foreground = Brushes.White, FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2.5) };

    public ShotToast()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x0B, 0x11, 0x20)),
            BorderBrush = (Brush)Application.Current.FindResource("AccentBrush"),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 9, 14, 9),
            Child = _text,
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE,
                ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            ScreenCapture.ExcludeFromCapture(hwnd);
        };
        SizeChanged += (_, _) => Place();
        _timer.Tick += (_, _) => { _timer.Stop(); Hide(); };
    }

    public void Flash(string text, bool error = false)
    {
        _text.Text = text;
        ((Border)Content).BorderBrush = error ? Brushes.OrangeRed : (Brush)Application.Current.FindResource("AccentBrush");
        if (!IsVisible) Show();
        Place();
        Topmost = false;
        Topmost = true;
        _timer.Stop();
        _timer.Interval = TimeSpan.FromSeconds(error ? 5 : 2.5);
        _timer.Start();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 16;
        Top = area.Bottom - ActualHeight - 16;
    }
}
