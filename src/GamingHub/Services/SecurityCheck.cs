using System.Management;
using System.Runtime.InteropServices;
using GamingHub.Core;
using Microsoft.Win32;

namespace GamingHub.Services;

/// <summary>Liest TPM, Secure Boot und Startmodus – alles ohne Admin-Rechte.</summary>
public static class SecurityCheck
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFirmwareType(out int firmwareType); // 1 = BIOS, 2 = UEFI

    [StructLayout(LayoutKind.Sequential)]
    private struct TPM_DEVICE_INFO
    {
        public uint structVersion;
        public uint tpmVersion;        // 1 = TPM 1.2, 2 = TPM 2.0
        public uint tpmInterfaceType;
        public uint tpmImpRevision;
    }

    [DllImport("tbs.dll")]
    private static extern uint Tbsi_GetDeviceInfo(uint size, out TPM_DEVICE_INFO info);

    private const uint TBS_SUCCESS = 0;
    private const uint TBS_E_TPM_NOT_FOUND = 0x8028400F;

    public static SecurityState Read()
    {
        string vendor = "", model = "";
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Manufacturer, Product FROM Win32_BaseBoard");
            using var results = searcher.Get();
            foreach (ManagementObject mo in results)
                using (mo)
                {
                    vendor = (mo["Manufacturer"] as string ?? "").Trim();
                    model = (mo["Product"] as string ?? "").Trim();
                    break;
                }
        }
        catch { /* WMI nicht erreichbar */ }

        var cpu = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "";
        string cpuVendor = cpu.EndsWith("AuthenticAMD", StringComparison.OrdinalIgnoreCase) ? "AMD"
            : cpu.EndsWith("GenuineIntel", StringComparison.OrdinalIgnoreCase) ? "Intel"
            : cpu.Contains("AMD", StringComparison.OrdinalIgnoreCase) && !cpu.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "AMD"
            : cpu.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel" : "";

        return new SecurityState(Firmware(), SecureBoot(), Tpm(), Dma(), vendor, model, cpuVendor);
    }

    private static FirmwareMode Firmware()
    {
        try
        {
            if (GetFirmwareType(out int t)) return t == 2 ? FirmwareMode.Uefi : t == 1 ? FirmwareMode.LegacyBios : FirmwareMode.Unknown;
        }
        catch { /* alte Windows-Version */ }
        return FirmwareMode.Unknown;
    }

    private static bool? SecureBoot()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State");
            if (key == null) return Firmware() == FirmwareMode.LegacyBios ? false : null;
            return key.GetValue("UEFISecureBootEnabled") is int v ? v == 1 : null;
        }
        catch { return null; }
    }

    private static int? Tpm()
    {
        try
        {
            uint r = Tbsi_GetDeviceInfo((uint)Marshal.SizeOf<TPM_DEVICE_INFO>(), out var info);
            if (r == TBS_SUCCESS) return info.tpmVersion is 1 or 2 ? (int)info.tpmVersion : null;
            if (r == TBS_E_TPM_NOT_FOUND) return 0;
            return null;
        }
        catch { return null; }
    }

    /// <summary>Kernel-DMA-Schutz / IOMMU laut Device Guard (3 = DMA-Schutz verfügbar).</summary>
    private static bool? Dma()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\DeviceGuard", "SELECT AvailableSecurityProperties FROM Win32_DeviceGuard");
            using var results = searcher.Get();
            foreach (ManagementObject mo in results)
                using (mo)
                    return mo["AvailableSecurityProperties"] is uint[] props ? props.Contains(3u) : null;
        }
        catch { /* nicht verfügbar */ }
        return null;
    }
}
