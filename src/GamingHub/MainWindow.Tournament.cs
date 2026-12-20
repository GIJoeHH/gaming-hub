using System.Windows;
using GamingHub.Core;
using GamingHub.Services;

namespace GamingHub;

/// <summary>Fortnite-Turnier-Check: TPM 2.0, Secure Boot, UEFI.</summary>
public partial class MainWindow
{
    private SecurityState? _security;
    private TournamentResult? _tournament;
    private bool _tourChecking;
    private bool _tourMissing;
    private bool? _hasFortnite;

    private async void CheckTournamentAsync()
    {
        if (_tourChecking) return;
        _tourChecking = true;
        try
        {
            TourVerdict.Text = "Wird geprüft …";
            _security = await Task.Run(SecurityCheck.Read);
            _tournament = TournamentCheck.Evaluate(_security);
            ShowTournament();
            _tourMissing = _tournament.Rows.Any(r => r.Status == CheckStatus.Missing);
            _warningSignature = "";
        }
        catch (Exception ex)
        {
            TourVerdict.Text = "Prüfung fehlgeschlagen: " + ex.Message;
            LogNetError(ex, "Turnier-Check");
        }
        finally { _tourChecking = false; }
    }

    private void ShowTournament()
    {
        if (_tournament == null || _security == null) return;
        TourVerdict.Text = _tournament.Verdict;
        TourVerdict.Foreground = (System.Windows.Media.Brush)FindResource(_tournament.Ready ? "OkBrush" : "WarnBrush");
        var board = string.Join(" ", new[] { _security.BoardVendor, _security.BoardModel }.Where(x => x.Length > 0));
        TourRows.Text = string.Join("\n", _tournament.Rows.Select(r => $"{r.Symbol}  {r.Label}: {r.Detail}"))
                        + (board.Length > 0 ? $"\nMainboard: {board}" : "");
        TourSteps.Text = string.Join("\n", _tournament.Steps.Select((s, i) => $"{i + 1}. {s}"));
        TourSteps.Visibility = _tournament.Steps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TourBiosButton.Visibility = _tournament.Ready || _tournament.LegacyBlocker ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Fortnite installiert, aber noch nicht turnierbereit?</summary>
    private bool FortniteNeedsSetup =>
        _tourMissing && _libraryScanned
        && (_hasFortnite ??= _library.All().Any(x => x.Name.Contains("Fortnite", StringComparison.OrdinalIgnoreCase)));

    private void TourRecheck_Click(object sender, RoutedEventArgs e) => CheckTournamentAsync();

    private void TourHelp_Click(object sender, RoutedEventArgs e) =>
        OpenUrl("https://www.epicgames.com/help/fortnite-battle-royale-c-202300000001636/competitive-c-202300000001722/why-do-i-need-to-enable-tpm-and-secure-boot-on-a-windows-pc-a202300000014544");

    private void TourCopy_Click(object sender, RoutedEventArgs e)
    {
        if (_tournament == null) return;
        var text = "Gaming Hub – Fortnite-Turnier-Check\n" + _tournament.Verdict + "\n" + TourRows.Text;
        try { Clipboard.SetText(text); OptimizeLog.Text = "📋 Ergebnis kopiert."; }
        catch { /* Zwischenablage belegt */ }
    }

    private async void TourBios_Click(object sender, RoutedEventArgs e)
    {
        var guide = BiosGuide.For(_security?.BoardVendor ?? "", _security?.CpuVendor ?? "");
        if (MessageBox.Show(this,
                "Der PC startet in 5 Sekunden neu und öffnet direkt die BIOS-Einstellungen.\n\n" +
                "• Vorher alles speichern und Spiele schließen.\n" +
                "• Am besten die Schritte aus dem Hub vorher abfotografieren (Handy).\n" +
                "• Im BIOS nichts anderes verstellen. Wer unsicher ist: ohne Speichern verlassen (Esc → „Discard/Exit without saving“).\n\n" +
                "Windows fragt gleich nach dem Eltern-Passwort. Weiter?",
                "Neustart ins BIOS", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

        var shutdown = Path.Combine(Environment.SystemDirectory, "shutdown.exe");
        int code = await RunElevated(shutdown, "/r /fw /t 5");
        if (code == -1) return; // abgebrochen
        if (code != 0)
            MessageBox.Show(this,
                $"Windows konnte nicht direkt ins BIOS starten (Code {code}).\n\nDann so: PC neu starten und beim Einschalten mehrmals {guide.Key} drücken.",
                "Neustart ins BIOS", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
