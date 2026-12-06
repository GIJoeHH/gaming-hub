using System.Globalization;

namespace GamingHub.Core;

/// <summary>
/// Liest die CSV-Ausgabe von PresentMon (v1- und v2-Spaltennamen).
/// </summary>
public sealed class PresentMonParser
{
    private int _frameCol = -1;
    private int _chainCol = -1;
    public bool HasHeader => _frameCol >= 0;

    private static readonly string[] FrameColumns = { "FrameTime", "MsBetweenPresents", "msBetweenPresents" };

    /// <summary>Gibt true zurück, wenn die Zeile ein Frame war.</summary>
    public bool TryParse(string? line, out string swapChain, out double frameMs)
    {
        swapChain = "";
        frameMs = 0;
        if (string.IsNullOrWhiteSpace(line)) return false;

        var cols = line.Split(',');
        if (!HasHeader || cols.Contains("Application"))
        {
            TryReadHeader(cols);
            return false;
        }

        if (cols.Length <= _frameCol) return false;
        if (!double.TryParse(cols[_frameCol], NumberStyles.Float, CultureInfo.InvariantCulture, out frameMs))
            return false;
        swapChain = _chainCol >= 0 && cols.Length > _chainCol ? cols[_chainCol] : "main";
        return frameMs > 0;
    }

    private void TryReadHeader(string[] cols)
    {
        foreach (var name in FrameColumns)
        {
            int i = Array.IndexOf(cols, name);
            if (i >= 0) { _frameCol = i; break; }
        }
        _chainCol = Array.IndexOf(cols, "SwapChainAddress");
    }
}
