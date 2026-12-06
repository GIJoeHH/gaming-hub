namespace GamingHub.Core;

/// <summary>
/// Farbberechnungen für die Windows-Akzentfarbe (ohne WPF-Abhängigkeit, damit testbar).
/// </summary>
public static class AccentMath
{
    public static (byte r, byte g, byte b) ParseHex(string hex)
    {
        var h = hex.Trim().TrimStart('#');
        if (h.Length != 6) throw new FormatException("Farbe muss #RRGGBB sein");
        return (Convert.ToByte(h[..2], 16), Convert.ToByte(h[2..4], 16), Convert.ToByte(h[4..], 16));
    }

    public static string ToHex(byte r, byte g, byte b) => $"#{r:X2}{g:X2}{b:X2}";

    /// <summary>Windows speichert Akzentfarben als 0xAABBGGRR.</summary>
    public static int ToAbgr(byte r, byte g, byte b, byte a = 0xFF) =>
        unchecked((int)((uint)a << 24 | (uint)b << 16 | (uint)g << 8 | r));

    public static (byte r, byte g, byte b) Mix((byte r, byte g, byte b) c, (byte r, byte g, byte b) with, double amount) =>
        ((byte)Math.Round(c.r + (with.r - c.r) * amount),
         (byte)Math.Round(c.g + (with.g - c.g) * amount),
         (byte)Math.Round(c.b + (with.b - c.b) * amount));

    /// <summary>
    /// AccentPalette: 8 Farben à 4 Byte (R,G,B,A), von hell nach dunkel – so wie Windows sie ablegt.
    /// Index 3 = Grundfarbe, 4..6 = dunklere Stufen (u. a. für die Taskleiste).
    /// </summary>
    public static byte[] BuildPalette(byte r, byte g, byte b)
    {
        var c = (r, g, b);
        var white = ((byte)255, (byte)255, (byte)255);
        var black = ((byte)0, (byte)0, (byte)0);
        var shades = new[]
        {
            Mix(c, white, 0.60), Mix(c, white, 0.40), Mix(c, white, 0.20), c,
            Mix(c, black, 0.25), Mix(c, black, 0.45), Mix(c, black, 0.65), Mix(c, black, 0.80)
        };
        var bytes = new byte[32];
        for (int i = 0; i < 8; i++)
        {
            bytes[i * 4] = shades[i].Item1;
            bytes[i * 4 + 1] = shades[i].Item2;
            bytes[i * 4 + 2] = shades[i].Item3;
            bytes[i * 4 + 3] = 0;
        }
        return bytes;
    }

    /// <summary>HSV (h 0..360, s/v 0..1) nach RGB.</summary>
    public static (byte r, byte g, byte b) FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
        (double r, double g, double b) = h switch
        {
            < 60 => (c, x, 0d),
            < 120 => (x, c, 0d),
            < 180 => (0d, c, x),
            < 240 => (0d, x, c),
            < 300 => (x, 0d, c),
            _ => (c, 0d, x)
        };
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public static double Hue(byte r, byte g, byte b)
    {
        double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
        double max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf)), d = max - min;
        if (d == 0) return 0;
        double h = max == rf ? (gf - bf) / d % 6 : max == gf ? (bf - rf) / d + 2 : (rf - gf) / d + 4;
        return (h * 60 + 360) % 360;
    }
}
