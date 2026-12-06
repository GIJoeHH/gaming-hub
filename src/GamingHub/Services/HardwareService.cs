using LibreHardwareMonitor.Hardware;
using Microsoft.Win32;

namespace GamingHub.Services;

public sealed record HardwareSnapshot(
    string CpuName, double? CpuLoad, double? CpuTemp, double? CpuClockMhz,
    string GpuName, double? GpuLoad, double? GpuTemp, double? GpuHotspot,
    double? VramUsedMb, double? VramTotalMb, double? GpuPowerW, double? GpuFanRpm,
    double RamUsedGb, double RamTotalGb, double RamLoad, string? CpuDiag = null)
{
    public static readonly HardwareSnapshot Empty = new("CPU", null, null, null, "GPU", null, null, null, null, null, null, null, 0, 0, 0);
}

/// <summary>
/// Liest CPU/GPU-Sensoren über LibreHardwareMonitor in einem Hintergrund-Thread.
/// </summary>
public sealed class HardwareService : IDisposable
{
    private Computer _computer = NewComputer();
    private int _readsSinceOpen;
    private int _reopens;

    private static Computer NewComputer() => new() { IsCpuEnabled = true, IsGpuEnabled = true };
    private readonly CancellationTokenSource _cts = new();
    private volatile HardwareSnapshot _snapshot = HardwareSnapshot.Empty;

    public HardwareSnapshot Current => _snapshot;
    public string? Error { get; private set; }

    /// <summary>Optional: nur messen, wenn jemand zuschaut (im Dienst wichtig, spart Leistung).</summary>
    public Func<bool>? ShouldRead { get; set; }

    /// <summary>Werte aus dem Dienst bevorzugen, Lücken mit eigenen Messwerten füllen.</summary>
    public static HardwareSnapshot Merge(HardwareSnapshot? service, HardwareSnapshot local)
    {
        if (service == null) return local;
        bool svcGpu = service.GpuLoad != null || service.GpuTemp != null;
        return new HardwareSnapshot(
            service.CpuName != "CPU" ? service.CpuName : local.CpuName,
            service.CpuLoad ?? local.CpuLoad, service.CpuTemp ?? local.CpuTemp, service.CpuClockMhz ?? local.CpuClockMhz,
            svcGpu ? service.GpuName : local.GpuName,
            service.GpuLoad ?? local.GpuLoad, service.GpuTemp ?? local.GpuTemp, service.GpuHotspot ?? local.GpuHotspot,
            service.VramUsedMb ?? local.VramUsedMb, service.VramTotalMb ?? local.VramTotalMb,
            service.GpuPowerW ?? local.GpuPowerW, service.GpuFanRpm ?? local.GpuFanRpm,
            local.RamUsedGb, local.RamTotalGb, local.RamLoad, service.CpuDiag ?? local.CpuDiag);
    }

    /// <summary>PawnIO ist der Treiber, den LibreHardwareMonitor für CPU-Temperaturen braucht.</summary>
    public static bool IsPawnIoInstalled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\PawnIO");
            return key != null;
        }
        catch { return false; }
    }

    public void Start()
    {
        Task.Run(async () =>
        {
            try { _computer.Open(); }
            catch (Exception ex) { Error = ex.Message; }

            while (!_cts.IsCancellationRequested)
            {
                try
                {
                    if (ShouldRead?.Invoke() ?? true)
                    {
                        _snapshot = Read();
                        ReopenIfCpuTempMissing();
                    }
                }
                catch (Exception ex) { Error = ex.Message; }
                try { await Task.Delay(1000, _cts.Token); } catch (TaskCanceledException) { break; }
            }
        });
    }

    /// <summary>
    /// Wurde PawnIO erst nach dem Start installiert (oder war der Treiber beim Hochfahren noch nicht bereit),
    /// liefert die CPU keine Temperatur. Dann alle 30 s die Sensoren neu öffnen – höchstens 10-mal.
    /// </summary>
    private void ReopenIfCpuTempMissing()
    {
        _readsSinceOpen++;
        if (_snapshot.CpuTemp != null || _readsSinceOpen < 30 || _reopens >= 10 || !IsPawnIoInstalled()) return;
        _reopens++;
        _readsSinceOpen = 0;
        try { _computer.Close(); } catch { /* egal */ }
        _computer = NewComputer();
        _computer.Open();
    }

    private HardwareSnapshot Read()
    {
        IHardware? cpu = null, gpu = null;
        foreach (var hw in _computer.Hardware)
        {
            hw.Update();
            foreach (var sub in hw.SubHardware) sub.Update();
            if (hw.HardwareType == HardwareType.Cpu && cpu == null) cpu = hw;
            if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd)
                gpu ??= hw;
        }
        // Intel-Grafik nur, wenn keine NVIDIA/AMD-Karte da ist
        gpu ??= _computer.Hardware.FirstOrDefault(h => h.HardwareType == HardwareType.GpuIntel);

        var cpuSensors = cpu == null ? new List<ISensor>() : AllSensors(cpu);
        var gpuSensors = gpu == null ? new List<ISensor>() : AllSensors(gpu);

        double? cpuLoad = Find(cpuSensors, SensorType.Load, "CPU Total");
        // Ersten Sensor mit plausiblem Wert nehmen (ein vorhandener, aber leerer „CPU Package“ soll nicht blockieren)
        double? cpuTemp = FindValid(cpuSensors, "CPU Package", "Core (Tctl/Tdie)", "Core (Tdie)", "Core (Tctl)", "Core Average", "Core Max", "CCD1 (Tdie)")
                          ?? Valid(Max(cpuSensors, SensorType.Temperature));
        double? cpuClock = cpuSensors.Where(s => s.SensorType == SensorType.Clock && s.Name.StartsWith("Core #") && s.Value > 0)
                                     .Select(s => (double?)s.Value).DefaultIfEmpty(null).Average();

        double? gpuLoad = Find(gpuSensors, SensorType.Load, "GPU Core", "D3D 3D");
        double? gpuTemp = Find(gpuSensors, SensorType.Temperature, "GPU Core", "GPU Package");
        double? gpuHot = Find(gpuSensors, SensorType.Temperature, "GPU Hot Spot", "GPU Memory Junction");
        double? vramUsed = Find(gpuSensors, SensorType.SmallData, "GPU Memory Used", "D3D Dedicated Memory Used");
        double? vramTotal = Find(gpuSensors, SensorType.SmallData, "GPU Memory Total");
        double? power = Find(gpuSensors, SensorType.Power, "GPU Package", "GPU Power", "GPU Core");
        double? fan = gpuSensors.Where(s => s.SensorType == SensorType.Fan && s.Value > 0).Select(s => (double?)s.Value).FirstOrDefault();

        var mem = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        Native.GlobalMemoryStatusEx(ref mem);
        double totalGb = mem.ullTotalPhys / 1073741824.0;
        double usedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / 1073741824.0;

        return new HardwareSnapshot(
            Clean(cpu?.Name) ?? "CPU", cpuLoad, Valid(cpuTemp), cpuClock,
            Clean(gpu?.Name) ?? "Keine Grafikkarte erkannt", gpuLoad, Valid(gpuTemp), Valid(gpuHot),
            vramUsed, vramTotal, power, fan,
            usedGb, totalGb, mem.dwMemoryLoad, CpuDiagnosis(cpu, cpuSensors));
    }

    /// <summary>Kurzbeschreibung für Einstellungen › System: welche CPU-Temperatursensoren gibt es?</summary>
    private string CpuDiagnosis(IHardware? cpu, List<ISensor> sensors)
    {
        if (cpu == null) return "keine CPU erkannt";
        var temps = sensors.Where(s => s.SensorType == SensorType.Temperature).ToList();
        if (temps.Count == 0)
            return $"keine Temperatursensoren ({(IsPawnIoInstalled() ? "PawnIO installiert, aber nicht geladen" : "PawnIO fehlt")}, Neuversuche: {_reopens})";
        return string.Join(", ", temps.Take(4).Select(s => $"{s.Name} {(s.Value.HasValue ? s.Value.Value.ToString("0") : "–")}"));
    }

    private static double? FindValid(List<ISensor> sensors, params string[] names)
    {
        foreach (var n in names)
        {
            var v = Valid(sensors.FirstOrDefault(x => x.SensorType == SensorType.Temperature && x.Name == n)?.Value);
            if (v != null) return v;
        }
        return null;
    }

    private static List<ISensor> AllSensors(IHardware hw) =>
        hw.Sensors.Concat(hw.SubHardware.SelectMany(s => s.Sensors)).ToList();

    private static double? Find(List<ISensor> sensors, SensorType type, params string[] names)
    {
        foreach (var n in names)
        {
            var s = sensors.FirstOrDefault(x => x.SensorType == type && x.Name == n && x.Value.HasValue);
            if (s != null) return s.Value;
        }
        return null;
    }

    private static double? Max(List<ISensor> sensors, SensorType type) =>
        sensors.Where(s => s.SensorType == type && s.Value > 0 && !s.Name.Contains("Distance"))
               .Select(s => (double?)s.Value).Max();

    /// <summary>0 °C oder unrealistische Werte = Sensor nicht lesbar.</summary>
    private static double? Valid(double? temp) => temp is > 5 and < 130 ? temp : null;

    private static string? Clean(string? name) =>
        name?.Replace("(R)", "").Replace("(TM)", "").Replace("NVIDIA GeForce ", "").Replace("  ", " ").Trim();

    public void Dispose()
    {
        _cts.Cancel();
        try { _computer.Close(); } catch { /* egal beim Beenden */ }
    }
}
