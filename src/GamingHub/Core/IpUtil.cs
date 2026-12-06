using System.Net;

namespace GamingHub.Core;

public static class IpUtil
{
    /// <summary>True für öffentliche IPv4-Adressen (keine LAN-, Loopback- oder Sonderadressen).</summary>
    public static bool IsPublicIPv4(IPAddress ip)
    {
        if (ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        var b = ip.GetAddressBytes();
        if (b[0] == 0 || b[0] == 10 || b[0] == 127) return false;
        if (b[0] == 169 && b[1] == 254) return false;
        if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return false;
        if (b[0] == 192 && b[1] == 168) return false;
        if (b[0] == 100 && b[1] >= 64 && b[1] <= 127) return false; // CGNAT
        if (b[0] >= 224) return false; // Multicast / reserviert
        return true;
    }
}
