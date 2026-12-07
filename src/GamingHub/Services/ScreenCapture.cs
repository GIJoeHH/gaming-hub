using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace GamingHub.Services;

/// <summary>
/// Bildschirmfoto des Monitors, auf dem das Spiel läuft.
/// Weg 1: Windows.Graphics.Capture (wie OBS/Xbox Game Bar) – klappt auch bei DirectX-Spielen im randlosen Vollbild.
/// Weg 2 (falls 1 scheitert): klassisches GDI-Kopieren des Bildschirms.
/// </summary>
public static class ScreenCapture
{
    // ---------------- Windows.Graphics.Capture ----------------

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow([In] IntPtr window, [In] ref Guid iid);
        IntPtr CreateForMonitor([In] IntPtr monitor, [In] ref Guid iid);
    }

    private static readonly Guid GraphicsCaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid DxgiDeviceIid = new("54EC77FA-1377-44E6-8C32-88FD5F44C84C");

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels,
        uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private static IDirect3DDevice? _device;
    private static readonly object DeviceLock = new();
    private static bool _borderlessRequested;

    private static IDirect3DDevice Device()
    {
        lock (DeviceLock)
        {
            if (_device != null) return _device;
            const int D3D_DRIVER_TYPE_HARDWARE = 1;
            const uint D3D11_CREATE_DEVICE_BGRA_SUPPORT = 0x20;
            int hr = D3D11CreateDevice(IntPtr.Zero, D3D_DRIVER_TYPE_HARDWARE, IntPtr.Zero, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                IntPtr.Zero, 0, 7, out var d3d, out _, out var ctx);
            Marshal.ThrowExceptionForHR(hr);
            IntPtr dxgi = IntPtr.Zero, inspectable = IntPtr.Zero;
            try
            {
                var iid = DxgiDeviceIid;
                Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, ref iid, out dxgi));
                Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out inspectable));
                _device = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
                return _device;
            }
            finally
            {
                if (inspectable != IntPtr.Zero) Marshal.Release(inspectable);
                if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
                if (ctx != IntPtr.Zero) Marshal.Release(ctx);
                if (d3d != IntPtr.Zero) Marshal.Release(d3d);
            }
        }
    }

    private static GraphicsCaptureItem ItemForMonitor(IntPtr monitor)
    {
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interop = factory.AsInterface<IGraphicsCaptureItemInterop>();
        var iid = GraphicsCaptureItemIid;
        var ptr = interop.CreateForMonitor(monitor, ref iid);
        try { return GraphicsCaptureItem.FromAbi(ptr); }
        finally { Marshal.Release(ptr); }
    }

    private static async Task<BitmapSource> CaptureWgcAsync(IntPtr monitor)
    {
        if (!_borderlessRequested)
        {
            _borderlessRequested = true;
            // Windows 11: ohne gelben Rahmen aufnehmen (für normale Desktop-Programme ohne Rückfrage erlaubt)
            try { await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless); } catch { /* älteres Windows */ }
        }

        var item = ItemForMonitor(monitor);
        using var pool = Direct3D11CaptureFramePool.CreateFreeThreaded(Device(), DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, item.Size);
        using var session = pool.CreateCaptureSession(item);
        try { session.IsCursorCaptureEnabled = false; } catch { /* älteres Windows */ }
        try { session.IsBorderRequired = false; } catch { /* älteres Windows */ }

        var tcs = new TaskCompletionSource<Direct3D11CaptureFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        Windows.Foundation.TypedEventHandler<Direct3D11CaptureFramePool, object> onFrame = (p, _) =>
        {
            try
            {
                var f = p.TryGetNextFrame();
                if (f != null && !tcs.TrySetResult(f)) f.Dispose();
            }
            catch { /* Pool schon geschlossen */ }
        };
        pool.FrameArrived += onFrame;
        Direct3D11CaptureFrame frameResult;
        try
        {
            session.StartCapture();
            frameResult = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch
        {
            // Zu spät eintreffendes Bild trotzdem freigeben
            _ = tcs.Task.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose(); }, TaskScheduler.Default);
            throw;
        }
        finally { pool.FrameArrived -= onFrame; }

        using var frame = frameResult;
        using var sb = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
        using var bgra = sb.BitmapPixelFormat == BitmapPixelFormat.Bgra8 ? null : SoftwareBitmap.Convert(sb, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        var src = bgra ?? sb;
        int w = src.PixelWidth, h = src.PixelHeight;
        var buffer = new Windows.Storage.Streams.Buffer((uint)(w * h * 4));
        src.CopyToBuffer(buffer);
        var pixels = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(buffer);
        if (h <= 0 || pixels.Length < w * h * 4) throw new InvalidOperationException($"Bilddaten unvollständig ({pixels.Length} statt {w * h * 4} Byte)");
        int stride = pixels.Length / h; // falls Windows Zeilen auffüllt
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        bmp.Freeze();
        return bmp;
    }

    // ---------------- GDI (Notlösung) ----------------

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);

    private static BitmapSource CaptureGdi(Native.RECT r)
    {
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        IntPtr screen = GetDC(IntPtr.Zero), mem = IntPtr.Zero, bmp = IntPtr.Zero;
        try
        {
            mem = CreateCompatibleDC(screen);
            bmp = CreateCompatibleBitmap(screen, w, h);
            var old = SelectObject(mem, bmp);
            const uint SRCCOPY = 0x00CC0020, CAPTUREBLT = 0x40000000;
            BitBlt(mem, 0, 0, w, h, screen, r.Left, r.Top, SRCCOPY | CAPTUREBLT);
            SelectObject(mem, old);
            var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally
        {
            if (bmp != IntPtr.Zero) DeleteObject(bmp);
            if (mem != IntPtr.Zero) DeleteDC(mem);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // ---------------- Öffentlich ----------------

    /// <summary>Nimmt den Monitor auf, auf dem das Vordergrund-Fenster (das Spiel) liegt.</summary>
    public static async Task<BitmapSource> CaptureForegroundMonitorAsync()
    {
        var hwnd = Native.GetForegroundWindow();
        var mon = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        Native.GetMonitorInfo(mon, ref mi);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                return await Task.Run(() => CaptureWgcAsync(mon));
            }
            catch (Exception ex)
            {
                LastFallbackReason = ex.GetType().Name + ": " + ex.Message;
                // Grafiktreiber neu gestartet / GPU gewechselt -> Gerät neu anlegen und einmal neu versuchen
                lock (DeviceLock)
                {
                    try { (_device as IDisposable)?.Dispose(); } catch { /* egal */ }
                    _device = null;
                }
            }
        }
        return await Task.Run(() => CaptureGdi(mi.rcMonitor));
    }

    /// <summary>Warum zuletzt auf GDI ausgewichen wurde (für Fehlersuche).</summary>
    public static string? LastFallbackReason { get; private set; }
    public static void ClearFallbackReason() => LastFallbackReason = null;

    /// <summary>Speichert als PNG oder JPG (Qualität 92).</summary>
    public static void Save(BitmapSource bmp, string file, bool jpg)
    {
        System.Windows.Media.Imaging.BitmapEncoder enc = jpg ? new JpegBitmapEncoder { QualityLevel = 92 } : new PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        using (var fs = File.Create(tmp)) enc.Save(fs);
        File.Move(tmp, file, true);
    }

    /// <summary>Fenster aus Bildschirmaufnahmen ausblenden (Overlay, Hinweise) – Windows 10 2004+.</summary>
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
    public static void ExcludeFromCapture(IntPtr hwnd)
    {
        const uint WDA_EXCLUDEFROMCAPTURE = 0x11;
        try { SetWindowDisplayAffinity(hwnd, WDA_EXCLUDEFROMCAPTURE); } catch { /* egal */ }
    }
}
