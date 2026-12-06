namespace GamingHub.Services;

public sealed record DisplayInfo(string Device, string Name, int Width, int Height, int CurrentHz, int MaxHz)
{
    public bool BelowMax => MaxHz > CurrentHz + 1;
}

/// <summary>
/// Hz-Check: Läuft der Monitor mit weniger Hertz, als er kann? (Klassiker: 144-Hz-Monitor auf 60 Hz)
/// </summary>
public static class DisplayService
{
    public static List<DisplayInfo> Scan()
    {
        var result = new List<DisplayInfo>();
        var dd = new Native.DISPLAY_DEVICE { cb = System.Runtime.InteropServices.Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
        for (uint i = 0; Native.EnumDisplayDevices(null, i, ref dd, 0); i++)
        {
            if ((dd.StateFlags & Native.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
            {
                var cur = Native.NewDevMode();
                if (Native.EnumDisplaySettings(dd.DeviceName, Native.ENUM_CURRENT_SETTINGS, ref cur))
                {
                    int max = cur.dmDisplayFrequency;
                    var mode = Native.NewDevMode();
                    for (int m = 0; Native.EnumDisplaySettings(dd.DeviceName, m, ref mode); m++)
                    {
                        if (mode.dmPelsWidth == cur.dmPelsWidth && mode.dmPelsHeight == cur.dmPelsHeight
                            && mode.dmBitsPerPel == cur.dmBitsPerPel && mode.dmDisplayFrequency > max)
                            max = mode.dmDisplayFrequency;
                    }
                    result.Add(new DisplayInfo(dd.DeviceName, MonitorName(dd.DeviceName) ?? dd.DeviceString,
                        cur.dmPelsWidth, cur.dmPelsHeight, cur.dmDisplayFrequency, max));
                }
            }
            dd = new Native.DISPLAY_DEVICE { cb = System.Runtime.InteropServices.Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
        }
        return result;
    }

    private static string? MonitorName(string adapterDevice)
    {
        var mon = new Native.DISPLAY_DEVICE { cb = System.Runtime.InteropServices.Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
        return Native.EnumDisplayDevices(adapterDevice, 0, ref mon, 0) && !string.IsNullOrWhiteSpace(mon.DeviceString)
            ? mon.DeviceString : null;
    }

    /// <summary>Stellt die höchste Bildwiederholrate bei gleicher Auflösung ein.</summary>
    public static bool SetMaxRefresh(DisplayInfo d)
    {
        var mode = Native.NewDevMode();
        if (!Native.EnumDisplaySettings(d.Device, Native.ENUM_CURRENT_SETTINGS, ref mode)) return false;
        mode.dmDisplayFrequency = d.MaxHz;
        mode.dmFields = Native.DM_DISPLAYFREQUENCY;
        return Native.ChangeDisplaySettingsEx(d.Device, ref mode, IntPtr.Zero, Native.CDS_UPDATEREGISTRY, IntPtr.Zero)
               == Native.DISP_CHANGE_SUCCESSFUL;
    }
}
