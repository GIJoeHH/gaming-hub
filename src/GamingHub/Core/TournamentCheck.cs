namespace GamingHub.Core;

public enum FirmwareMode { Unknown, LegacyBios, Uefi }

/// <summary>Was Windows über die Sicherheits-Einstellungen im BIOS verrät.</summary>
/// <param name="TpmVersion">2 = TPM 2.0, 1 = TPM 1.2, 0 = kein TPM gefunden (aus oder nicht vorhanden), null = unbekannt.</param>
/// <param name="DmaProtection">IOMMU/Kernel-DMA-Schutz aktiv (nur Info), null = unbekannt.</param>
public sealed record SecurityState(
    FirmwareMode Firmware,
    bool? SecureBoot,
    int? TpmVersion,
    bool? DmaProtection,
    string BoardVendor,
    string BoardModel,
    string CpuVendor);

public enum CheckStatus { Ok, Missing, Unknown, Info }

public sealed record CheckRow(string Label, CheckStatus Status, string Detail)
{
    public string Symbol => Status switch { CheckStatus.Ok => "✔", CheckStatus.Missing => "✖", CheckStatus.Info => "ℹ", _ => "?" };
}

public sealed record TournamentResult(bool Ready, string Verdict, List<CheckRow> Rows, List<string> Steps, bool LegacyBlocker);

/// <summary>
/// Fortnite-Turniere (ab Konto-Level 350, meist mit Preisgeld) verlangen auf Windows-PCs TPM 2.0 und Secure Boot.
/// Beides stellt man im BIOS/UEFI ein – ein Programm kann das nicht selbst umschalten.
/// </summary>
public static class TournamentCheck
{
    public static TournamentResult Evaluate(SecurityState s)
    {
        var rows = new List<CheckRow>();
        var guide = BiosGuide.For(s.BoardVendor, s.CpuVendor);

        rows.Add(s.Firmware switch
        {
            FirmwareMode.Uefi => new CheckRow("Startmodus UEFI", CheckStatus.Ok, "Windows startet im UEFI-Modus"),
            FirmwareMode.LegacyBios => new CheckRow("Startmodus UEFI", CheckStatus.Missing, "Windows startet im alten BIOS-Modus (Legacy/CSM) – damit geht kein Secure Boot"),
            _ => new CheckRow("Startmodus UEFI", CheckStatus.Unknown, "konnte nicht gelesen werden"),
        });
        rows.Add(s.TpmVersion switch
        {
            2 => new CheckRow("TPM 2.0", CheckStatus.Ok, "eingeschaltet"),
            1 => new CheckRow("TPM 2.0", CheckStatus.Missing, "nur TPM 1.2 – im BIOS auf 2.0 stellen oder " + guide.TpmName + " nutzen"),
            0 => new CheckRow("TPM 2.0", CheckStatus.Missing, "aus – im BIOS „" + guide.TpmName + "“ einschalten"),
            _ => new CheckRow("TPM 2.0", CheckStatus.Unknown, "konnte nicht gelesen werden"),
        });
        rows.Add(s.SecureBoot switch
        {
            true => new CheckRow("Secure Boot", CheckStatus.Ok, "eingeschaltet"),
            false => new CheckRow("Secure Boot", CheckStatus.Missing, "aus – im BIOS einschalten"),
            _ => new CheckRow("Secure Boot", CheckStatus.Unknown, "konnte nicht gelesen werden"),
        });
        if (s.DmaProtection is bool dma)
            rows.Add(new CheckRow("IOMMU / DMA-Schutz", CheckStatus.Info,
                dma ? "erkannt" : "nicht erkannt – bisher nicht für alle Turniere nötig; falls Fortnite danach fragt: im BIOS „" + guide.IommuName + "“ einschalten"));

        bool legacy = s.Firmware == FirmwareMode.LegacyBios;
        // Secure Boot an heißt automatisch UEFI
        bool ready = s.TpmVersion == 2 && s.SecureBoot == true;
        bool unknown = !ready && rows.Any(r => r.Status == CheckStatus.Unknown) && !rows.Any(r => r.Status == CheckStatus.Missing);

        string verdict = ready ? "✔ Bereit für Fortnite-Turniere – TPM 2.0 und Secure Boot sind an."
            : legacy ? "✖ Windows startet im alten BIOS-Modus. Secure Boot geht erst nach einer Umstellung der Festplatte – bitte mit einem Erwachsenen machen (Anleitung unten)."
            : unknown ? "? Nicht alles ließ sich prüfen. Notfalls zeigt Fortnite beim Turnier-Beitritt, was fehlt."
            : "✖ Noch nicht bereit – im BIOS muss etwas eingeschaltet werden (Anleitung unten).";

        return new TournamentResult(ready, verdict, rows, ready ? new List<string>() : Steps(s, guide, legacy), legacy);
    }

    private static List<string> Steps(SecurityState s, BiosGuide g, bool legacy)
    {
        const string BitLocker = "Falls BitLocker/Geräteverschlüsselung an ist: vorher den Wiederherstellungsschlüssel notieren (aka.ms/myrecoverykey, mit dem Microsoft-Konto anmelden) oder BitLocker anhalten (Systemsteuerung › BitLocker › „Schutz anhalten“). Nach der Umstellung fragt Windows sonst sicher nach dem Schlüssel.";
        var steps = new List<string>();
        if (legacy)
        {
            steps.Add("Wichtig: Jetzt NICHT einfach „CSM“ ausschalten oder auf UEFI stellen – dann startet Windows nicht mehr.");
            steps.Add(BitLocker);
            steps.Add("Zuerst muss die Windows-Festplatte von MBR auf GPT umgestellt werden (Windows-Werkzeug „mbr2gpt“, als Administrator: erst „mbr2gpt /validate /allowFullOS“, dann „mbr2gpt /convert /allowFullOS“). Vorher wichtige Daten sichern.");
            steps.Add($"Danach im BIOS ({g.Name}): {g.Csm} – und weiter mit den Schritten für TPM und Secure Boot.");
            steps.Add("Unsicher? Dann lieber jemanden fragen, der sich mit PCs auskennt.");
            return steps;
        }

        steps.Add(BitLocker);
        steps.Add($"Ins BIOS kommen: Button „Neustart ins BIOS“ (Eltern-Passwort) – oder beim Einschalten mehrmals {g.Key} drücken.{(g.AdvancedHint is { } a ? " " + a : "")}");
        if (s.TpmVersion is 0 or 1) steps.Add($"TPM einschalten: {g.Tpm}");
        else if (s.TpmVersion == null) steps.Add("TPM-Status selbst prüfen: Windows-Taste + R → „tpm.msc“ → dort muss „Spezifikationsversion 2.0“ stehen. Steht dort „Kein kompatibles TPM“, im BIOS einschalten: " + g.Tpm);
        if (s.SecureBoot != true)
        {
            if (s.Firmware == FirmwareMode.Uefi)
                steps.Add($"CSM ausschalten (Windows läuft schon im UEFI-Modus, das ist also sicher): {g.Csm}");
            else
                steps.Add($"Erst prüfen: Windows-Taste + R → „msinfo32“ → bei „BIOS-Modus“ muss „UEFI“ stehen. Nur dann CSM ausschalten ({g.Csm}). Steht dort „Legacy“: CSM NICHT ausschalten, sonst startet Windows nicht mehr.");
            steps.Add($"Secure Boot einschalten: {g.SecureBoot}");
        }
        steps.Add("Mit F10 speichern und neu starten. Danach hier „Erneut prüfen“ drücken.");
        steps.Add("Meckert Fortnite trotzdem („Secure Boot“ oder „TPM Attestation failed“): BIOS-Update vom Mainboard-Hersteller einspielen und darauf achten, dass Secure Boot nicht im „Audit“- oder „Setup“-Modus steht.");
        return steps;
    }
}

/// <summary>Typische Menüwege je Mainboard-Hersteller. Die genauen Namen ändern sich je nach BIOS-Version.</summary>
public sealed record BiosGuide(string Name, string Key, string? AdvancedHint, string TpmName, string Tpm, string Csm, string SecureBoot, string IommuName)
{
    public static string NormalizeVendor(string raw)
    {
        var v = (raw ?? "").ToUpperInvariant();
        if (v.Contains("ASUS")) return "ASUS";
        if (v.Contains("MICRO-STAR") || v.Contains("MSI")) return "MSI";
        if (v.Contains("GIGABYTE")) return "Gigabyte";
        if (v.Contains("ASROCK")) return "ASRock";
        if (v.Contains("HEWLETT") || v == "HP" || v.StartsWith("HP ")) return "HP";
        if (v.Contains("LENOVO")) return "Lenovo";
        if (v.Contains("DELL")) return "Dell";
        if (v.Contains("ACER")) return "Acer";
        return "";
    }

    public static BiosGuide For(string boardVendor, string cpuVendor)
    {
        bool amd = cpuVendor == "AMD";
        string tpmName = amd ? "AMD fTPM" : "Intel PTT";
        string iommu = amd ? "IOMMU" : "VT-d";
        return NormalizeVendor(boardVendor) switch
        {
            "ASUS" => new("ASUS", "Entf (Del)", "Mit F7 in den „Advanced Mode“ wechseln.", tpmName,
                amd ? "Advanced › AMD fTPM Configuration › „Firmware TPM“ wählen" : "Advanced › PCH-FW Configuration › „PTT“ auf Enabled",
                "Boot › CSM (Compatibility Support Module) › „Launch CSM“ auf Disabled",
                "Boot › Secure Boot › OS Type „Windows UEFI mode“, dann Key Management › „Install Default Secure Boot keys“", iommu),
            "MSI" => new("MSI", "Entf (Del)", "Mit F7 in den „Advanced Mode“ wechseln.", tpmName,
                "Settings › Security › Trusted Computing › „Security Device Support“ auf Enabled" + (amd ? ", „AMD fTPM switch“ auf AMD CPU fTPM" : ", „TPM Device Selection“ auf PTT"),
                "Settings › Advanced › Windows OS Configuration › „BIOS UEFI/CSM Mode“ auf UEFI",
                "Settings › Security › Secure Boot (ältere BIOS: Settings › Advanced › Windows OS Configuration › Secure Boot) › „Secure Boot“ auf Enabled, Mode „Standard“", iommu),
            "Gigabyte" => new("Gigabyte", "Entf (Del)", "Mit F2 in den „Advanced Mode“ wechseln.", tpmName,
                amd ? "Settings › Miscellaneous › „AMD CPU fTPM“ auf Enabled" : "Settings › Miscellaneous › „Intel Platform Trust Technology (PTT)“ auf Enabled",
                "Boot › „CSM Support“ auf Disabled",
                "Boot › Secure Boot › „Secure Boot“ auf Enabled (Modus Standard, ggf. „Restore Factory Keys“)", iommu),
            "ASRock" => new("ASRock", "F2 oder Entf (Del)", null, tpmName,
                amd ? "Advanced › CPU Configuration › „AMD fTPM switch“ auf AMD CPU fTPM" : "Security › „Intel Platform Trust Technology“ auf Enabled",
                "Boot › CSM › Disabled",
                "Security › Secure Boot › „Secure Boot“ auf Enabled, Mode „Standard“ (ggf. „Install Default Secure Boot Keys“)", iommu),
            "HP" => new("HP", "F10", null, tpmName, "Security › TPM Embedded Security › „TPM Device“ auf Available/Enabled",
                "Advanced › Boot Options › „Legacy Support“ auf Disabled", "Advanced › Secure Boot Configuration › „Secure Boot“ auf Enabled", iommu),
            "Lenovo" => new("Lenovo", "F1 oder F2 (Laptops oft Fn+F2)", null, tpmName, "Security › Security Chip › auf Enabled (TPM 2.0)",
                "Startup › „Boot Mode“/„CSM“ auf UEFI Only", "Security › Secure Boot › „Secure Boot“ auf Enabled", iommu),
            "Dell" => new("Dell", "F2", null, tpmName, "Security › TPM 2.0 Security › „TPM On“",
                "Boot Configuration › „Enable Legacy Option ROMs“ aus", "Boot Configuration › „Enable Secure Boot“ an", iommu),
            "Acer" => new("Acer", "F2", null, tpmName, "Security › „TPM“/„PTT“ auf Enabled",
                "Boot › „Boot Mode“ auf UEFI", "Boot › „Secure Boot“ auf Enabled (vorher unter Security ein Supervisor-Passwort setzen, sonst ist der Punkt gesperrt – dieses Passwort unbedingt aufschreiben!)", iommu),
            _ => new("Mainboard", "Entf (Del), F2 oder F10", null, tpmName,
                $"meist unter Security, Advanced oder Trusted Computing: „{tpmName}“ bzw. „TPM“ auf Enabled",
                "meist unter Boot: „CSM“ bzw. „Legacy“ auf Disabled / „UEFI only“",
                "meist unter Boot oder Security: „Secure Boot“ auf Enabled, Modus „Standard“, ggf. Standard-Schlüssel installieren", iommu),
        };
    }
}
