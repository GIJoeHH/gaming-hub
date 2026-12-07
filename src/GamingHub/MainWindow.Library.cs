using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GamingHub.Core;
using GamingHub.Services;

namespace GamingHub;

/// <summary>Eine Kachel auf der Spiele-Seite.</summary>
public sealed class GameTile : INotifyPropertyChanged
{
    public required LibraryEntry Entry { get; init; }
    public string Name => Entry.Name;
    public string Source => Entry.Source;
    /// <summary>Kleines Schild oben links: Launcher, ⚙ bei Spielprofil.</summary>
    public string Badge { get; init; } = "";
    public required Brush TileBrush { get; init; }

    private string _playTime = "";
    public string PlayTimeText { get => _playTime; set => Set(ref _playTime, value); }

    private ImageSource? _cover;
    public ImageSource? Cover
    {
        get => _cover;
        set { Set(ref _cover, value); OnChanged(nameof(PlaceholderVisibility)); }
    }

    private ImageSource? _icon;
    public ImageSource? Icon { get => _icon; set => Set(ref _icon, value); }

    private bool _favorite;
    public bool IsFavorite
    {
        get => _favorite;
        set { Set(ref _favorite, value); OnChanged(nameof(FavoriteVisibility)); }
    }

    public Visibility PlaceholderVisibility => Cover == null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FavoriteVisibility => IsFavorite ? Visibility.Visible : Visibility.Collapsed;
    public string ToolTip => $"{Entry.Name}\nKlick: spielen · Rechtsklick: mehr";

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    private void Set<T>(ref T field, T value, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(n);
    }
}

/// <summary>Spiele-Seite: Bibliothek, Starten, Spielzeit, „Spielen + Optimize“.</summary>
public partial class MainWindow
{
    private readonly GameLibrary _library = new();
    private readonly ObservableCollection<GameTile> _tiles = new();
    private readonly Dictionary<string, ImageSource?> _coverCache = new();
    private readonly Dictionary<string, ImageSource?> _iconCache = new();
    private readonly HashSet<string> _coverDownloads = new();
    private bool _libraryScanned;
    private bool _scanning;
    private int _playPid = -1;
    private LibraryEntry? _playEntry;
    private DateTime _lastPlayCount = DateTime.Now;
    private (string Id, List<string> Kill, DateTime Until)? _pendingOptimize;
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int _imageGeneration;

    private void InitLibrary()
    {
        GameTiles.ItemsSource = _tiles;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); GameToast.Visibility = Visibility.Collapsed; };
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); if (_libraryScanned) RebuildTiles(); };
        _library.Load();
        _ = RescanAsync();
    }

    private async Task RescanAsync()
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            await Task.Run(_library.Scan);
            _libraryScanned = true;
            _playPid = -1; // laufendes Spiel neu zuordnen (jetzt mit allen Launchern)
            RebuildTiles();
        }
        catch (Exception ex)
        {
            LogNetError(ex, "Spiele");
            _libraryScanned = true;
            GamesEmpty.Text = "Spiele konnten nicht eingelesen werden. Details in fehler.log.";
        }
        finally { _scanning = false; }
    }

    /// <summary>Jede Sekunde aus Tick(): Spielzeit zählen, „Spielen + Optimize“ auslösen, speichern.</summary>
    private void UpdateLibrary(GameInfo? game, FrameSnapshot f, HardwareSnapshot hw, PingSnapshot ping)
    {
        var now = DateTime.Now;
        // Höchstens 30 s pro Takt – nach Ruhezustand o. Ä. nicht nachträglich Zeit gutschreiben
        double elapsed = Math.Min(30, (now - _lastPlayCount).TotalSeconds);
        _lastPlayCount = now;

        if (game == null)
        {
            bool hadGame = _playEntry != null;
            _playPid = -1;
            _playEntry = null;
            if (hadGame) SafeHook(() => OnLibraryGameEnded());
        }
        else if (_libraryScanned) // vor dem ersten Einlesen nichts zuordnen, sonst landet die Zeit beim falschen Eintrag
        {
            if (game.Pid != _playPid)
            {
                var before = _playEntry;
                _playPid = game.Pid;
                _playEntry = _library.EntryForRunningGame(game, allowAdd: !_detector.IsManual, out bool added);
                if (added) RebuildTiles(); // neues Spiel aufgenommen
                var now2 = _playEntry;
                if (before != null && before.Id != now2?.Id) SafeHook(() => OnLibraryGameEnded());
                if (now2 != null && before?.Id != now2.Id) SafeHook(() => OnLibraryGameStarted(now2, game));
            }
            if (_playEntry != null)
            {
                _library.AddPlayTime(_playEntry.Id, elapsed);
                _recorder.Add(elapsed, f.Fps, f.OnePercentLow, hw.CpuTemp, hw.GpuTemp, ping.AvgMs);
            }

            if (_pendingOptimize is { } po)
            {
                if (now > po.Until) _pendingOptimize = null;
                else if (_playEntry?.Id == po.Id)
                {
                    _pendingOptimize = null;
                    RunOptimize(game, po.Kill);
                    ShowToast($"⚡ Optimize für {_playEntry.Name} ausgeführt.");
                }
            }
        }
        if (_pendingOptimize is { } p2 && now > p2.Until)
        {
            _pendingOptimize = null;
            ShowToast("Optimize wurde nicht ausgeführt – das gestartete Spiel wurde nicht erkannt. Einfach auf dem Dashboard „Optimize“ drücken.");
        }

        if (_tick % 60 == 0 && _library.Dirty) _library.Save();
        if (_tick % 30 == 0 && GamesPage.Visibility == Visibility.Visible) UpdatePlayTimes();
    }

    // ===================== Kacheln =====================

    private void RebuildTiles()
    {
        var data = _library.Data;
        var search = GameSearch.Text.Trim();
        var list = _library.All()
            .Where(e => !data.Hidden.Contains(e.Id))
            .Where(e => search.Length == 0 || e.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Where(e => FavOnly.IsChecked != true || data.Favorites.Contains(e.Id));

        list = SortName.IsChecked == true ? list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            : SortTime.IsChecked == true ? list.OrderByDescending(e => data.PlayTime.Seconds(e.Id)).ThenBy(e => e.Name)
            : list.OrderByDescending(e => data.Favorites.Contains(e.Id))
                  .ThenByDescending(e => data.PlayTime.LastPlayed(e.Id) ?? DateTime.MinValue)
                  .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase);

        _tiles.Clear();
        foreach (var e in list)
        {
            var tile = new GameTile
            {
                Entry = e,
                TileBrush = TileBrushFor(e.Name),
                IsFavorite = data.Favorites.Contains(e.Id),
                Badge = e.Source + (data.Profiles.ContainsKey(e.Id) ? "  ⚙" : ""),
            };
            if (_coverCache.TryGetValue(e.Id, out var c)) tile.Cover = c;
            if (_iconCache.TryGetValue(e.Id, out var i)) tile.Icon = i;
            _tiles.Add(tile);
        }
        UpdatePlayTimes();

        GamesEmpty.Visibility = _tiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GamesEmpty.Text = !_libraryScanned ? "Spiele werden gesucht …"
            : search.Length > 0 || FavOnly.IsChecked == true ? "Keine passenden Spiele."
            : "Keine Spiele gefunden.\nGesucht wird in Steam, Epic, GOG, Riot und Ubisoft. Andere Spiele erscheinen hier automatisch, " +
              "sobald der Hub sie einmal erkannt hat – oder über „＋ Spiel hinzufügen“.";
        LoadImagesAsync();
    }

    private void UpdatePlayTimes()
    {
        var book = _library.Data.PlayTime;
        foreach (var t in _tiles)
        {
            double s = book.Seconds(t.Entry.Id);
            var last = book.LastPlayed(t.Entry.Id);
            t.PlayTimeText = s <= 0 ? "Noch nicht gespielt" : $"{PlayTimeBook.Format(s)} · {Ago(last)}";
        }

        var now = DateTime.Now;
        StatToday.Text = PlayTimeBook.Format(book.DaySeconds(now));
        StatWeek.Text = PlayTimeBook.Format(book.WeekSeconds(now));
        var names = _library.All().ToDictionary(e => e.Id, e => e.Name, StringComparer.OrdinalIgnoreCase);
        int sinceMonday = ((int)now.DayOfWeek + 6) % 7;
        var keys = Enumerable.Range(0, sinceMonday + 1).Select(d => now.Date.AddDays(-d).ToString("yyyy-MM-dd")).ToList();
        var top = book.Games
            .Select(g => (g.Key, Sec: keys.Sum(k => g.Value.Days.GetValueOrDefault(k))))
            .Where(g => g.Sec >= 60)
            .OrderByDescending(g => g.Sec)
            .FirstOrDefault();
        StatTop.Text = top.Key != null ? $"{names.GetValueOrDefault(top.Key, "?")} ({PlayTimeBook.Format(top.Sec)})" : "–";
        StatCount.Text = _tiles.Count.ToString();
    }

    private static string Ago(DateTime? t)
    {
        if (t is not DateTime d) return "";
        var days = (DateTime.Now.Date - d.Date).Days;
        return days switch
        {
            0 => "heute",
            1 => "gestern",
            < 7 => $"vor {days} Tagen",
            _ => d.ToString("dd.MM.yyyy"),
        };
    }

    private static Brush TileBrushFor(string name)
    {
        int hash = 0;
        foreach (var ch in name) hash = hash * 31 + ch;
        double hue = Math.Abs(hash % 360);
        var (r1, g1, b1) = AccentMath.FromHsv(hue, 0.65, 0.42);
        var (r2, g2, b2) = AccentMath.FromHsv((hue + 40) % 360, 0.7, 0.16);
        var brush = new LinearGradientBrush(Color.FromRgb((byte)r1, (byte)g1, (byte)b1), Color.FromRgb((byte)r2, (byte)g2, (byte)b2), 60);
        brush.Freeze();
        return brush;
    }

    /// <summary>Cover und Symbole nachladen, ohne die Oberfläche zu blockieren.</summary>
    private async void LoadImagesAsync()
    {
        int gen = ++_imageGeneration; // ältere Durchläufe brechen ab
        try
        {
            foreach (var tile in _tiles.ToList())
            {
                if (gen != _imageGeneration) return;
                var e = tile.Entry;
                if (!_coverCache.ContainsKey(e.Id))
                {
                    var file = _library.CoverFile(e);
                    _coverCache[e.Id] = file != null ? await Task.Run(() => GameLibrary.LoadImage(file, 300)) : null;
                }
                tile.Cover = _coverCache[e.Id];

                if (tile.Cover == null && !_iconCache.ContainsKey(e.Id))
                {
                    _iconCache[e.Id] = GameLibrary.LoadIcon(e.IconPath ?? (File.Exists(e.Launch) ? e.Launch : null));
                    await Dispatcher.Yield(DispatcherPriority.Background);
                }
                if (_iconCache.TryGetValue(e.Id, out var icon)) tile.Icon = icon;
            }

            // Fehlende Steam-Cover aus dem Internet holen (einmalig, danach liegen sie im Cache)
            foreach (var tile in _tiles.Where(t => t.Cover == null && t.Entry.SteamAppId != null).ToList())
            {
                if (gen != _imageGeneration) return;
                if (!_coverDownloads.Add(tile.Entry.Id)) continue;
                var file = await _library.DownloadSteamCoverAsync(tile.Entry);
                if (file == null) continue;
                var img = await Task.Run(() => GameLibrary.LoadImage(file, 300));
                _coverCache[tile.Entry.Id] = img;
                foreach (var t in _tiles.Where(t => t.Entry.Id == tile.Entry.Id)) t.Cover = img;
            }
        }
        catch (Exception ex) { LogNetError(ex, "Spiele"); }
    }

    // ===================== Bedienung =====================

    private void GameTile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is GameTile t) StartGame(t.Entry, optimize: false);
    }

    private void GameTile_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GameTile t) return;
        var menu = new ContextMenu();
        void Add(string header, Action action, bool bold = false)
        {
            var item = new MenuItem { Header = header, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add("▶  Spielen", () => StartGame(t.Entry, false), true);
        Add("⚡  Spielen + Optimize", () => StartGame(t.Entry, true));
        menu.Items.Add(new Separator());
        Add(t.IsFavorite ? "☆  Kein Favorit mehr" : "★  Als Favorit", () =>
        {
            _library.ToggleFavorite(t.Entry.Id);
            _library.Save();
            RebuildTiles();
        });
        Add("⚙  Profil (automatisch beim Start) …", () => EditProfile(t.Entry));
        Add("📈  Leistung & Sitzungen", () => ShowPerformance(t.Entry));
        Add("📸  Screenshots", () => ShowShotsFor(t.Entry));
        Add("📁  Spielordner öffnen", () => GameLibrary.OpenFolder(t.Entry));
        Add("🚫  Ausblenden", () =>
        {
            _library.Hide(t.Entry.Id);
            _library.Save();
            RebuildTiles();
            ShowToast($"„{t.Entry.Name}“ ausgeblendet. Zurückholen: Rechtsklick auf ein Spiel › „Ausgeblendete zeigen“.");
        });
        if (_library.Data.Hidden.Count > 0)
            Add($"👁  Ausgeblendete zeigen ({_library.Data.Hidden.Count})", () =>
            {
                _library.UnhideAll();
                _library.Save();
                RebuildTiles();
            });
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void StartGame(LibraryEntry entry, bool optimize)
    {
        List<string>? kill = null;
        if (optimize)
        {
            kill = ConfirmOptimize(_detector.Current, AllLauncherProcesses);
            if (kill == null) return; // abgebrochen
        }

        if (_library.ProfileOf(entry.Id)?.MaxHz == true)
        {
            foreach (var d in _displays.Where(d => d.BelowMax)) DisplayService.SetMaxRefresh(d);
            _displays = SafeScanDisplays();
        }
        var error = GameLibrary.Launch(entry);
        if (error != null)
        {
            ShowToast($"„{entry.Name}“ konnte nicht gestartet werden: {error}");
            return;
        }
        if (optimize) _pendingOptimize = (entry.Id, kill!, DateTime.Now.AddMinutes(5));
        ShowToast(optimize
            ? $"Starte {entry.Name} … Optimize läuft, sobald das Spiel erkannt wird."
            : $"Starte {entry.Name} …");
    }

    /// <summary>
    /// Launcher nie schließen, wenn aus der Bibliothek gestartet wird – sonst startet das Spiel nicht oder fliegt raus
    /// (manche Steam-Spiele brauchen zusätzlich Ubisoft, EA oder Rockstar).
    /// </summary>
    private static readonly string[] AllLauncherProcesses =
    {
        "steam", "steamwebhelper", "steamservice", "EpicGamesLauncher", "EpicWebHelper",
        "RiotClientServices", "RiotClientUx", "RiotClientUxRender", "Riot Client",
        "upc", "UbisoftConnect", "UplayWebCore", "UbisoftGameLauncher", "UbisoftGameLauncher64",
        "GalaxyClient", "GalaxyClient Helper", "XboxPcApp", "GamingServices",
        "EADesktop", "EABackgroundService", "Battle.net", "Launcher", "LauncherPatcher", "SocialClubHelper",
    };

    private void ShowToast(string text)
    {
        GameToastText.Text = text;
        GameToast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void GameSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        GameSearchHint.Visibility = GameSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_loading) return;
        _searchTimer.Stop();
        _searchTimer.Start(); // erst nach kurzer Tipp-Pause neu aufbauen
    }

    private void GameSort_Changed(object sender, RoutedEventArgs e)
    {
        if (!_loading && _libraryScanned) RebuildTiles();
    }

    private async void RescanGames_Click(object sender, RoutedEventArgs e)
    {
        if (_scanning) { ShowToast("Suche läuft schon …"); return; }
        ShowToast("Suche Spiele …");
        _coverCache.Clear();
        _iconCache.Clear();
        await RescanAsync();
        var notes = _library.ScanNotes;
        ShowToast($"{_tiles.Count} Spiele gefunden." + (notes.Count > 0 ? " Probleme: " + string.Join("; ", notes) : ""));
    }

    private void AddGame_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Spiel auswählen (.exe)",
            Filter = "Programme (*.exe)|*.exe",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        var entry = _library.AddManual(dlg.FileName);
        _library.Save();
        RebuildTiles();
        ShowToast($"„{entry.Name}“ hinzugefügt.");
    }

    private void SafeHook(Action a)
    {
        try { a(); }
        catch (Exception ex) { LogNetError(ex, "Spielprofil"); }
    }

    private void SaveLibrary()
    {
        if (_playEntry != null) OnLibraryGameEnded(closing: true); // laufende Sitzung sichern
        _library.Save();
    }
}
