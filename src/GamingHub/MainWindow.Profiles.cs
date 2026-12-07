using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GamingHub.Core;
using GamingHub.Services;

namespace GamingHub;

/// <summary>Spielprofile, Leistungsverlauf, Wochenrückblick, Speicherplatz.</summary>
public partial class MainWindow
{
    private readonly SessionRecorder _recorder = new();
    private bool _profileOverlay;     // Overlay wurde vom Profil eingeschaltet
    private bool _profileOptimized;   // Optimize wurde vom Profil ausgeführt

    // ===================== Spielstart / -ende =====================

    private void OnLibraryGameStarted(LibraryEntry entry, GameInfo game)
    {
        _recorder.Start(entry.Id, entry.Name, DateTime.Now);

        var profile = _library.ProfileOf(entry.Id);
        if (profile == null || profile.IsEmpty) return;
        var done = new List<string>();

        if (profile.Overlay && _overlay == null)
        {
            ShowOverlay(true, persist: false);
            _profileOverlay = true;
            done.Add("Overlay an");
        }
        // 1 + 2: immer ausführen; zurückgesetzt wird beim Ende nur, wenn vorher nichts von Hand optimiert war
        bool pendingFromLaunch = _pendingOptimize?.Id == entry.Id; // „Spielen + Optimize“ macht das gleich selbst
        if (profile.AutoOptimize && !pendingFromLaunch)
        {
            bool wasActive = _optimizer.IsActive;
            var wanted = _killItems.Where(k => k.IsChecked).Select(k => k.Name)
                .Where(n => !AllLauncherProcesses.Contains(n, StringComparer.OrdinalIgnoreCase));
            var closing = Optimizer.RunningFromList(wanted, game);
            RunOptimize(game, closing);
            _profileOptimized = !wasActive;
            done.Add(closing.Count > 0 ? $"Optimize (geschlossen: {string.Join(", ", closing)})" : "Optimize");
        }
        if (done.Count > 0)
        {
            _shotToast ??= new ShotToast();
            _shotToast.Flash($"⚙  Profil {entry.Name}: {string.Join(", ", done)}");
        }
    }

    /// <param name="closing">Hub wird beendet – nur Sitzung sichern, Fenster nicht mehr anfassen.</param>
    private void OnLibraryGameEnded(bool closing = false)
    {
        var session = _recorder.Finish();
        if (session != null)
        {
            _library.AddSession(session);
            _library.Save(); // selten, also gleich sichern (z. B. falls Windows danach herunterfährt)
        }

        if (closing) return;
        if (_profileOverlay && _overlay != null) ShowOverlay(false, persist: false);
        _profileOverlay = false;
        if (_profileOptimized && _optimizer.IsActive)
        {
            OptimizeLog.Text = "Spiel beendet – automatisch zurückgesetzt.   " + string.Join("   ", _optimizer.Restore());
            RestoreButton.IsEnabled = false;
        }
        _profileOptimized = false;
    }

    // ===================== Profil-Dialog =====================

    private void EditProfile(LibraryEntry entry)
    {
        var p = _library.ProfileOf(entry.Id) ?? new GameProfile();
        var win = new Window
        {
            Title = "Profil: " + entry.Name,
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            Background = (Brush)FindResource("BgBrush"),
            Foreground = (Brush)FindResource("TextBrush"),
            FontFamily = (FontFamily)FindResource("UiFont"),
            ShowInTaskbar = false,
        };
        var opt = new CheckBox { Content = "⚡  Optimize automatisch ausführen – ohne Rückfrage, beim Spielende zurücksetzen", IsChecked = p.AutoOptimize };
        var ov = new CheckBox { Content = "📊  Overlay während des Spiels einblenden", IsChecked = p.Overlay };
        var hz = new CheckBox { Content = "🖥  Monitor auf die höchsten Hz stellen (beim Start über den Hub)", IsChecked = p.MaxHz };
        var save = new Button { Content = "Speichern", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "Abbrechen", Style = (Style)FindResource("GhostButton"), IsCancel = true };
        save.Click += (_, _) =>
        {
            _library.SetProfile(entry.Id, new GameProfile { AutoOptimize = opt.IsChecked == true, Overlay = ov.IsChecked == true, MaxHz = hz.IsChecked == true });
            _library.Save();
            win.DialogResult = true;
        };
        win.Content = new StackPanel
        {
            Margin = new Thickness(22),
            MaxWidth = 520,
            Children =
            {
                new TextBlock { Text = entry.Name.ToUpperInvariant(), Style = (Style)FindResource("CardTitle") },
                new TextBlock
                {
                    Text = "Das passiert automatisch, sobald der Hub dieses Spiel erkennt – egal ob es hier oder über Steam & Co. gestartet wurde.",
                    Style = (Style)FindResource("Caption"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 12),
                },
                opt, ov, hz,
                new TextBlock
                {
                    Text = "Optimize schließt ohne Nachfrage die Apps, die in den Einstellungen angehakt sind" +
                           (_killItems.Any(k => k.IsChecked) ? $" (gerade: {string.Join(", ", _killItems.Where(k => k.IsChecked).Select(k => k.Label))})" : "") +
                           ". Launcher wie Steam oder Epic bleiben immer offen. Die Hz werden vor dem Spielstart umgestellt, damit das Bild nicht schwarz wird – deshalb nur, wenn das Spiel hier im Hub gestartet wird.",
                    Style = (Style)FindResource("Caption"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 16),
                },
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { save, cancel } },
            },
        };
        if (win.ShowDialog() == true)
        {
            RebuildTiles();
            ShowToast(_library.ProfileOf(entry.Id) == null ? $"Profil für {entry.Name} entfernt." : $"Profil für {entry.Name} gespeichert.");
        }
    }

    // ===================== Infofläche (gemeinsam) =====================

    private void OpenInfo(string title)
    {
        InfoTitle.Text = title;
        InfoContent.Children.Clear();
        InfoActions.Children.Clear();
        InfoPanel.Visibility = Visibility.Visible;
        ShotsPanel.Visibility = Visibility.Collapsed;
    }

    private void HideInfo_Click(object sender, RoutedEventArgs e) => InfoPanel.Visibility = Visibility.Collapsed;

    private Border Card(params UIElement[] children)
    {
        var sp = new StackPanel();
        foreach (var c in children) sp.Children.Add(c);
        return new Border { Style = (Style)FindResource("Card"), Child = sp };
    }

    private TextBlock CardHead(string t) => new() { Text = t, Style = (Style)FindResource("CardTitle"), Margin = new Thickness(0, 0, 0, 8) };
    private TextBlock Muted(string t) => new() { Text = t, Style = (Style)FindResource("Caption"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Text(string t, double size = 13, bool bold = false) =>
        new() { Text = t, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap };

    /// <summary>Zeile: Name links, Balken, Wert rechts.</summary>
    private Grid BarRow(string name, double fraction, string value, Brush? barBrush = null, string? sub = null)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel();
        left.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        if (sub != null) left.Children.Add(new TextBlock { Text = sub, Style = (Style)FindResource("Caption"), TextTrimming = TextTrimming.CharacterEllipsis });
        g.Children.Add(left);
        var track = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = MutedBg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        var bar = new Border
        {
            Height = 8, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left,
            Background = barBrush ?? (Brush)FindResource("AccentBrush"),
        };
        track.Child = bar;
        track.SizeChanged += (_, e) => bar.Width = Math.Max(4, e.NewSize.Width * Math.Clamp(fraction, 0, 1));
        Grid.SetColumn(track, 1);
        g.Children.Add(track);
        var v = new TextBlock { Text = value, FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(v, 2);
        g.Children.Add(v);
        return g;
    }

    private static string Weekday(DateTime d) => d.ToString("ddd dd.MM.", new System.Globalization.CultureInfo("de-DE"));

    // ===================== Leistungsverlauf =====================

    private void ShowPerformance(LibraryEntry entry)
    {
        OpenInfo("LEISTUNG · " + entry.Name.ToUpperInvariant());
        var sessions = _library.SessionsSnapshot().Where(s => s.GameId == entry.Id).OrderByDescending(s => s.Start).ToList();
        if (sessions.Count == 0)
        {
            InfoContent.Children.Add(Card(CardHead("NOCH KEINE DATEN"),
                Muted("Sobald " + entry.Name + " mindestens 2 Minuten gespielt wurde (mit geöffnetem Hub), erscheinen hier FPS, Temperaturen und Ping jeder Sitzung.")));
            return;
        }

        var trend = WeeklyReview.FpsTrendPercent(sessions);
        string trendText = trend switch
        {
            null => "Für einen Trend braucht es mindestens 5 Sitzungen mit FPS-Messung.",
            <= -10 => $"⚠ Die letzten Sitzungen liefen {Math.Abs(trend.Value):0} % langsamer als vorher. Mögliche Gründe: Spiel- oder Treiber-Update, Hitze, Hintergrund-Programme.",
            >= 10 => $"✔ Die letzten Sitzungen liefen {trend.Value:0} % schneller als vorher.",
            _ => "✔ Die Leistung ist stabil.",
        };
        var withFps = sessions.Where(s => s.AvgFps.HasValue).ToList();
        InfoContent.Children.Add(Card(
            CardHead("ÜBERSICHT"),
            Text($"{sessions.Count} Sitzungen · {PlayTimeBook.Format(sessions.Sum(s => s.Minutes) * 60)} gespielt" +
                 (withFps.Count > 0 ? $" · Ø {withFps.Average(s => s.AvgFps!.Value):0} FPS" : ""), 15, true),
            Muted(trendText)));

        double maxFps = Math.Max(1, sessions.Max(s => s.AvgFps ?? 0));
        var list = Card(CardHead("SITZUNGEN (NEUESTE ZUERST)"));
        var sp = (StackPanel)list.Child;
        foreach (var s in sessions.Take(40))
        {
            var details = new List<string> { PlayTimeBook.Format(s.Minutes * 60) };
            if (s.AvgLow is double low) details.Add($"1 % Low {low:0}");
            if (s.MaxCpuTemp is double c) details.Add($"CPU max {c:0} °C");
            if (s.MaxGpuTemp is double gt) details.Add($"GPU max {gt:0} °C");
            if (s.AvgPing is double pi) details.Add($"Ping {pi:0} ms");
            var hot = (s.MaxGpuTemp ?? 0) >= _settings.GpuTempLimit || (s.MaxCpuTemp ?? 0) >= _settings.CpuTempLimit;
            sp.Children.Add(BarRow($"{Weekday(s.Start)} {s.Start:HH:mm}", (s.AvgFps ?? 0) / maxFps,
                s.AvgFps is double fps ? $"{fps,4:0} FPS" : "  – FPS", hot ? WarnBrush : null, string.Join(" · ", details)));
        }
        InfoContent.Children.Add(list);
    }

    // ===================== Wochenrückblick =====================

    private DateTime _reviewWeek;

    private void ShowWeekly_Click(object sender, RoutedEventArgs e) => ShowWeekly(WeeklyReview.LastWeekStart(DateTime.Now));

    private void ShowWeekly(DateTime weekStart)
    {
        if (NavGames.IsChecked != true) NavGames.IsChecked = true;
        _reviewWeek = weekStart;
        var sessions = _library.SessionsSnapshot();
        var w = WeeklyReview.Build(sessions, weekStart);
        bool thisWeek = weekStart == WeeklyReview.WeekStartOf(DateTime.Now);
        OpenInfo($"WOCHENRÜCKBLICK · {weekStart:dd.MM.} – {weekStart.AddDays(6):dd.MM.yyyy}" + (thisWeek ? " (läuft noch)" : ""));

        var prev = new Button { Content = "◀  Woche davor", Style = (Style)FindResource("GhostButton"), Margin = new Thickness(0, 0, 8, 0) };
        prev.Click += (_, _) => ShowWeekly(_reviewWeek.AddDays(-7));
        var next = new Button { Content = "Woche danach  ▶", Style = (Style)FindResource("GhostButton"), IsEnabled = !thisWeek };
        next.Click += (_, _) => ShowWeekly(_reviewWeek.AddDays(7));
        InfoActions.Children.Add(prev);
        InfoActions.Children.Add(next);

        if (weekStart == WeeklyReview.LastWeekStart(DateTime.Now))
        {
            _library.Data.ReviewSeenWeek = weekStart;
            _library.Dirty = true;
            _warningSignature = "";
        }

        if (w.Games.Count == 0)
        {
            InfoContent.Children.Add(Card(CardHead("KEINE SPIELSITZUNGEN"),
                Muted("In dieser Woche wurde nichts aufgezeichnet. Gezählt werden Sitzungen ab 2 Minuten, solange der Hub läuft.")));
            return;
        }

        int days = sessions.Where(s => s.Start >= weekStart && s.Start < weekStart.AddDays(7)).Select(s => s.Start.Date).Distinct().Count();
        InfoContent.Children.Add(Card(
            CardHead("GESAMT"),
            Text($"{PlayTimeBook.Format(w.TotalMinutes * 60)} an {days} {(days == 1 ? "Tag" : "Tagen")} · {w.Games.Sum(g => g.Sessions)} Sitzungen · {w.Games.Count} {(w.Games.Count == 1 ? "Spiel" : "Spiele")}", 18, true)));

        var gamesCard = Card(CardHead("SPIELE"));
        var sp = (StackPanel)gamesCard.Child;
        double max = w.Games.Max(g => g.Minutes);
        foreach (var g in w.Games)
            sp.Children.Add(BarRow(g.Name, g.Minutes / max, PlayTimeBook.Format(g.Minutes * 60), null,
                $"{g.Sessions} {(g.Sessions == 1 ? "Sitzung" : "Sitzungen")}" + (g.AvgFps is double f ? $" · Ø {f:0} FPS" : "")));
        InfoContent.Children.Add(gamesCard);

        var highlights = new List<UIElement> { CardHead("HIGHLIGHTS") };
        if (w.Longest != null)
            highlights.Add(Text($"⏱  Längste Sitzung: {PlayTimeBook.Format(w.Longest.Minutes * 60)} {w.Longest.GameName} ({Weekday(w.Longest.Start)})"));
        if (w.BestPing?.AvgPing is double bp)
            highlights.Add(Text($"📶  Bester Ping: {bp:0} ms in {w.BestPing.GameName} ({Weekday(w.BestPing.Start)})"));
        if (w.Hottest != null)
        {
            var t = Math.Max(w.Hottest.MaxGpuTemp ?? 0, w.Hottest.MaxCpuTemp ?? 0);
            var which = (w.Hottest.MaxGpuTemp ?? 0) >= (w.Hottest.MaxCpuTemp ?? 0) ? "GPU" : "CPU";
            highlights.Add(Text($"🔥  Heißester Moment: {which} {t:0} °C in {w.Hottest.GameName} ({Weekday(w.Hottest.Start)})" +
                                (t >= 85 ? " – ganz schön warm, Lüfter/Staub mal prüfen." : "")));
        }
        var best = w.Games.Where(g => g.AvgFps.HasValue).OrderByDescending(g => g.AvgFps).FirstOrDefault();
        if (best != null) highlights.Add(Text($"🚀  Flüssigstes Spiel: {best.Name} mit Ø {best.AvgFps:0} FPS"));
        InfoContent.Children.Add(Card(highlights.ToArray()));
    }

    /// <summary>Montags/dienstags Hinweis auf dem Dashboard, solange der Rückblick der Vorwoche nicht angesehen wurde.</summary>
    private bool WeeklyReviewPending()
    {
        var now = DateTime.Now;
        if (now.DayOfWeek is not (DayOfWeek.Monday or DayOfWeek.Tuesday)) return false;
        var last = WeeklyReview.LastWeekStart(now);
        if (_library.Data.ReviewSeenWeek == last) return false;
        return _library.SessionsSnapshot().Any(s => s.Start >= last && s.Start < last.AddDays(7));
    }

    // ===================== Speicherplatz =====================

    private int _storageGeneration;

    private async void ShowStorage_Click(object sender, RoutedEventArgs e)
    {
        try { await ShowStorageAsync(); }
        catch (Exception ex) { LogNetError(ex, "Speicherplatz"); }
    }

    private async Task ShowStorageAsync()
    {
        int gen = ++_storageGeneration;
        OpenInfo("SPEICHERPLATZ");

        // Laufwerke
        var drives = Card(CardHead("LAUFWERKE"));
        var dsp = (StackPanel)drives.Child;
        foreach (var d in await Task.Run(StorageCheck.Drives))
        {
            double used = 1 - (double)d.FreeBytes / d.TotalBytes;
            var brush = d.IsLow ? AlarmBrush : used > 0.8 ? WarnBrush : null;
            dsp.Children.Add(BarRow($"{d.Name}  {d.Label}", used, $"{StorageCheck.Format(d.FreeBytes)} frei",
                brush, $"{StorageCheck.Format(d.TotalBytes)} gesamt" + (d.IsLow ? " · fast voll!" : "")));
        }
        InfoContent.Children.Add(drives);

        var gamesCard = Card(CardHead("SPIELE NACH GRÖSSE"), Muted("Wird berechnet …"));
        InfoContent.Children.Add(gamesCard);

        var entries = _library.All().Where(x => !_library.Data.Hidden.Contains(x.Id)).ToList();
        var sizes = await Task.Run(() => StorageCheck.GameSizes(entries));
        if (gen != _storageGeneration || InfoPanel.Visibility != Visibility.Visible) return;

        var gsp = (StackPanel)gamesCard.Child;
        gsp.Children.Clear();
        gsp.Children.Add(CardHead("SPIELE NACH GRÖSSE"));
        var known = sizes.Where(s => s.Bytes > 0).OrderByDescending(s => s.Bytes).ToList();
        if (known.Count == 0)
        {
            gsp.Children.Add(Muted("Keine Größen ermittelbar."));
            return;
        }
        gsp.Children.Add(Muted($"Zusammen {StorageCheck.Format(known.Sum(k => k.Bytes))}. Spiele, die lange nicht gespielt wurden, sind markiert – die könnte man deinstallieren und später neu laden."));
        long max = known[0].Bytes;
        foreach (var (entry, bytes) in known.Take(40))
        {
            var last = _library.Data.PlayTime.LastPlayed(entry.Id);
            bool old = last == null || (DateTime.Now - last.Value).TotalDays > 60;
            string sub = entry.Source + " · " + (last == null ? "noch nie mit dem Hub gespielt" : $"zuletzt {Ago(last)}");
            var row = BarRow(entry.Name, (double)bytes / max, StorageCheck.Format(bytes), old ? WarnBrush : null, sub);
            row.ContextMenu = StorageMenu(entry);
            row.ToolTip = "Rechtsklick: Ordner öffnen oder deinstallieren";
            row.Background = Brushes.Transparent;
            gsp.Children.Add(row);
        }
    }

    private ContextMenu StorageMenu(LibraryEntry entry)
    {
        var menu = new ContextMenu();
        var open = new MenuItem { Header = "📁  Spielordner öffnen" };
        open.Click += (_, _) => GameLibrary.OpenFolder(entry);
        menu.Items.Add(open);
        var un = new MenuItem { Header = entry.SteamAppId != null ? "🗑  Über Steam deinstallieren …" : "🗑  Deinstallieren (Windows-Apps) …" };
        un.Click += (_, _) =>
        {
            var target = entry.SteamAppId != null ? $"steam://uninstall/{entry.SteamAppId}" : "ms-settings:appsfeatures";
            try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
            catch { /* egal */ }
        };
        menu.Items.Add(un);
        return menu;
    }
}
