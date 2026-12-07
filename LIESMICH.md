# Gaming Hub 1.6

Kleines Windows-11-Programm: Systemwerte, FPS, Ping und ein Optimize-Button. Schwarz/blau mit RGB.

## Einrichtung (einmalig, mit Eltern-Passwort)

1. ZIP auf den PC kopieren. Rechtsklick › **Eigenschaften** › Haken bei **„Zulassen“** › OK.
   Dann Rechtsklick › **„Alle extrahieren“**.
2. `GamingHub.exe` im entpackten Ordner starten. SmartScreen-Warnung: „Weitere Informationen“ › „Trotzdem ausführen“.
   Der Hub startet **ohne** Passwort-Abfrage.
3. Oben erscheint der Hinweis zum Hintergrunddienst › **„Einrichten (Eltern)“** › Eltern-Passwort eingeben.
   Der Hub kopiert sich nach `C:\Programme\GamingHub`, startet den Dienst „Gaming Hub Sensoren“
   und legt die Verknüpfung **„Gaming Hub“** auf den Desktop.
4. Ab jetzt nur noch über die Desktop-Verknüpfung starten – **nie wieder Passwort**.
   Der entpackte Ordner kann weg.
5. Für die CPU-Temperatur einmalig den kostenlosen Treiber **PawnIO** installieren (Button im Hub, braucht ebenfalls das Eltern-Passwort).

**Download (immer die neueste Version):** https://github.com/GIJoeHH/gaming-hub/releases/latest/download/GamingHub.zip

**Updates:** Der Hub prüft selbst, ob es eine neue Version gibt, und zeigt dann oben **„Update installieren“** – einmal Eltern-Passwort, der Hub startet neu. (Von Version 1.1.x aus einmalig von Hand: neue ZIP laden, starten, Einstellungen › System › „Dienst (neu) einrichten“.)

**Entfernen:** Einstellungen › System › „Dienst entfernen“.

## Was kann der Hub?

| Bereich | Funktion |
|---|---|
| **CPU / GPU / RAM** | Auslastung und Temperatur als Rundanzeigen, dazu Takt, VRAM, Stromverbrauch, Lüfter |
| **Spiel** | wird automatisch erkannt (Vollbild oder Spiele-Ordner); sonst „Spiel wählen“ |
| **FPS** | aktuelle FPS, **1 % Low** (zeigt Ruckler), Frametime-Kurve |
| **Netzwerk** | Ping, **Jitter** (Schwankung), **Paketverlust**, Bewertung „Super … Schlecht“ |
| **Spiele (Launcher)** | alle Spiele aus **Steam, Epic, GOG, Riot, Ubisoft** an einem Ort, mit Covern; vom Hub erkannte Spiele (z. B. Xbox/Store, Roblox) kommen automatisch dazu, andere per „＋ Spiel hinzufügen“. Klick = spielen, Rechtsklick: **Spielen + Optimize**, Favorit, Ordner, Ausblenden. **Spielzeit** pro Spiel, heute und diese Woche |
| **Spielprofile** | Rechtsklick auf ein Spiel › **Profil**: beim Start automatisch Optimize (ohne Rückfrage, beim Ende zurück), Overlay an, höchste Hz (beim Start über den Hub) |
| **Leistungsverlauf** | Rechtsklick › **Leistung & Sitzungen**: Ø FPS, 1 % Low, Temperaturen und Ping jeder Sitzung, Trend „läuft langsamer als früher“ |
| **Wochenrückblick** | Spiele › 📅: Spielzeit pro Spiel, Ø FPS, längste Sitzung, bester Ping, heißester Moment; montags Hinweis auf dem Dashboard |
| **Checks** | Hinweis bei veraltetem Grafiktreiber (mit Link zum Hersteller) und bei fast vollem Laufwerk; Spiele › 💾 zeigt, welche Spiele wie viel Platz belegen |
| **Screenshots** | im Spiel **Strg + F12** (umstellbar) drücken → Bild landet automatisch in `Bilder\Gaming Hub\<Spiel>\`. Galerie unter Spiele › 📸 Screenshots (zeigt auf Wunsch auch Steam- und Xbox-Game-Bar-Bilder), Kopieren für Discord, Papierkorb |
| **Netzwerk-Seite** | **„Woher kommt der Lag?“** (Router- vs. Internet-Ping), Ping-Verlauf über 2 Minuten, WLAN-Signal/Band oder LAN-Tempo, **welches Programm gerade Internet verbraucht**, **Speedtest** inkl. Ping unter Last |
| **Optimize** | schließt angehakte Hintergrund-Apps, Spiel bekommt hohe Priorität, Energieplan Höchstleistung, Windows-Spielmodus an. „Zurücksetzen“ macht Priorität und Energieplan rückgängig (passiert beim Beenden auch automatisch) |
| **Overlay** | kleine Anzeige über dem Spiel, ein/aus mit **Strg + Umschalt + O** |
| **Warnungen** | Temperatur-Alarm mit Ton, **Hz-Check** (Monitor läuft unter seinen möglichen Hz → Knopf zum Umstellen) |
| **Farbe** | 12 Farben + freier Farbton; RGB-Regenbogenrahmen; **„Auf Taskleiste anwenden“** färbt die Windows-Taskleiste |

## Gut zu wissen

- **Anti-Cheat:** Der Hub greift nicht in Spiele ein. Die FPS kommen über Windows-Ereignisse (PresentMon von Intel), genau wie bei NVIDIA/AMD-Tools.
- **Ping:** Viele Spielserver (Fortnite, Valorant, CS2) antworten nicht auf Ping-Anfragen. Dann misst der Hub einen Referenz-Server (Standard 1.1.1.1, einstellbar). Das zeigt trotzdem gut, ob die eigene Leitung gerade Probleme macht.
- **Spiele-Seite:** Gespielte Zeit zählt der Hub nur, solange er läuft und das Spiel erkennt. Fehlende Steam-Cover lädt er einmalig vom Steam-Server (übertragen wird nur die Spiel-Nummer). Die Bibliothek liegt in `%AppData%\GamingHub\library.json`. Battle.net- und EA-Spiele erscheinen, sobald der Hub sie einmal beim Spielen erkannt hat.
- **Screenshots:** Die Taste gehört dann dem Hub (bei „F12“ geht z. B. der Steam-Screenshot nicht mehr). „Druck“ klappt nur, wenn in Windows unter *Barrierefreiheit › Tastatur* die Option „Druck-Taste zum Öffnen der Bildschirmausschneidefunktion“ aus ist. Im exklusiven Vollbild können Bilder schwarz werden – dann im Spiel „Randloses Fenster“ wählen. Overlay und Hinweise des Hubs sind auf den Bildern nicht zu sehen.
- **Netzwerk-Seite:** Ist schon der Ping zum Router hoch, liegt das Problem im Heimnetz (WLAN, Kabel). Ist nur der Internet-Ping hoch, liegt es am Anbieter oder Server. Die Liste „Wer braucht gerade Internet?“ braucht den Hintergrunddienst und zählt Downloads/Updates/Browser (TCP), nicht den Spiel-Datenverkehr selbst. Die WLAN-Signalstärke zeigt Windows 11 nur, wenn unter *Datenschutz › Standort* der Zugriff für Desktop-Apps erlaubt ist. Der Speedtest nutzt speed.cloudflare.com und verbraucht je nach Leitung 100–500 MB.
- **Overlay:** sichtbar im Fenster- oder **randlosen** Vollbildmodus, nicht im exklusiven Vollbild.
- **Optimize** beendet nur, was in den Einstellungen angehakt ist. Windows-Systemprozesse, Virenschutz und Anti-Cheat sind fest geschützt. Vorher kommt eine Liste zum Bestätigen.
- **Taskleistenfarbe** braucht den dunklen Windows-Modus; der wird dabei eingeschaltet. Ändert sich die Farbe nicht sofort: einmal ab- und anmelden.
- Einstellungen liegen in `%AppData%\GamingHub\settings.json`, Fehlerprotokoll in `fehler.log` daneben. Das Protokoll des Dienstes: `C:\Programme\GamingHub\dienst.log`.
- **Der Dienst** läuft mit Systemrechten, kann aber nur Sensorwerte, FPS und den Datenverkehr der Programme liefern – er nimmt keine Befehle an und liegt in einem Ordner, den nur Eltern ändern können. Solange der Hub geschlossen ist, misst er nichts.

## Für Entwickler

- C# / WPF, .NET 8, `src/GamingHub`
- Bauen (auch auf dem Mac): `dotnet publish src/GamingHub -c Release -o publish`
- Logik-Tests (laufen überall): `dotnet run --project tests/CoreTests`
- Bibliotheken: LibreHardwareMonitorLib 0.9.6 (MPL 2.0), PresentMon 2.6.1 (MIT, Intel)
