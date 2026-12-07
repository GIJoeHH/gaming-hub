using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using GamingHub.Services;

namespace GamingHub;

/// <summary>Durchklickbares Mini-Overlay, immer im Vordergrund.</summary>
public partial class OverlayWindow : Window
{
    private int _corner;
    private static readonly Brush White = Brushes.White;

    public OverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
            Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE,
                ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
            ScreenCapture.ExcludeFromCapture(hwnd); // Overlay nicht auf Screenshots
        };
        SizeChanged += (_, _) => Place();
    }

    public void SetCorner(int corner)
    {
        _corner = corner;
        Place();
    }

    private void Place()
    {
        var area = SystemParameters.WorkArea;
        const double m = 12;
        Left = _corner is 1 or 3 ? area.Right - ActualWidth - m : area.Left + m;
        Top = _corner is 2 or 3 ? area.Bottom - ActualHeight - m : area.Top + m;
    }

    public void Update(string fps, string low, string ping, string cpu, string gpu, Brush? fpsColor, Brush? pingColor, Brush? cpuColor, Brush? gpuColor)
    {
        OFps.Text = fps;
        OLow.Text = low;
        OPing.Text = ping;
        OCpu.Text = cpu;
        OGpu.Text = gpu;
        OFps.Foreground = fpsColor ?? White;
        OPing.Foreground = pingColor ?? White;
        OCpu.Foreground = cpuColor ?? White;
        OGpu.Foreground = gpuColor ?? White;
        Topmost = false; // Topmost auffrischen, falls ein Spiel sich davorgeschoben hat
        Topmost = true;
    }
}
