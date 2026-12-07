using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GamingHub.Core;
using GamingHub.Services;

namespace GamingHub;

public sealed class ShotTile : INotifyPropertyChanged
{
    public required Shot Shot { get; init; }
    public string Caption => $"{Shot.Game} · {Shot.Time:dd.MM.yyyy HH:mm}" + (Shot.Source == "Hub" ? "" : $" · {Shot.Source}");

    private ImageSource? _thumb;
    public ImageSource? Thumb
    {
        get => _thumb;
        set { _thumb = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumb))); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>Screenshots: Taste, Speichern nach Spiel, Galerie, Einstellungen.</summary>
public partial class MainWindow
{
    private const int ShotHotkeyId = 2;
    private ShotToast? _shotToast;
    private bool _shooting;
    private bool _shotKeyOk = true;
    private List<Shot> _allShots = new();
    private readonly ObservableCollection<ShotTile> _shotTiles = new();
    private string? _shotFilter;
    private int _thumbGeneration;
    private readonly Dictionary<string, ImageSource?> _thumbCache = new();

    private void InitScreenshots()
    {
        ShotTiles.ItemsSource = _shotTiles;
    }

    /// <summary>Taste registrieren (nach dem Erzeugen des Fensters und bei Änderung).</summary>
    private void RegisterShotKey()
    {
        if (_hwnd == IntPtr.Zero) return;
        Native.UnregisterHotKey(_hwnd, ShotHotkeyId);
        var (mod, vk) = ScreenshotService.KeyOf(_settings.ScreenshotKey);
        _shotKeyOk = Native.RegisterHotKey(_hwnd, ShotHotkeyId, mod | Native.MOD_NOREPEAT, vk);
        ShotKeyHint.Text = _shotKeyOk ? "" : ShotKeyProblem;
        _warningSignature = ""; // Hinweis auf dem Dashboard aktualisieren
    }

    private string ShotKeyProblem => _settings.ScreenshotKey == "Druck"
        ? "Die Druck-Taste ist von Windows belegt (Snipping Tool). Andere Screenshot-Taste wählen oder in Windows umstellen (siehe Einstellungen › Screenshots)."
        : $"Die Screenshot-Taste „{_settings.ScreenshotKey}“ ist schon von einem anderen Programm belegt. Bitte in den Einstellungen eine andere wählen.";

    private void RetryShotKey_Click(object sender, RoutedEventArgs e)
    {
        RegisterShotKey();
        if (_shotKeyOk) ShotKeyHint.Text = $"✔ „{_settings.ScreenshotKey}“ ist bereit.";
    }

    private async void TakeScreenshot()
    {
        if (_shooting) return;
        _shooting = true;
        try
        {
            var game = _detector.Current;
            string name = _playEntry?.Name ?? game?.Name ?? "Desktop";
            var file = await ScreenshotService.TakeAsync(name, _settings);
            if (ScreenCapture.LastFallbackReason is string why)
            {
                LogNetError(new Exception("Bildschirmaufnahme über GDI statt Windows.Graphics.Capture: " + why), "Screenshot");
                ScreenCapture.ClearFallbackReason();
            }
            if (_settings.ScreenshotSound) PlayShutter();
            _shotToast ??= new ShotToast();
            _shotToast.Flash($"📸  Gespeichert: {name}");
            _thumbCache.Remove(file);
            if (ShotsPanel.Visibility == Visibility.Visible) await ReloadShotsAsync();
        }
        catch (Exception ex)
        {
            LogNetError(ex, "Screenshot");
            _shotToast ??= new ShotToast();
            _shotToast.Flash("Screenshot fehlgeschlagen: " + ex.Message, error: true);
        }
        finally { _shooting = false; }
    }

    private static void PlayShutter()
    {
        try
        {
            var media = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media", "Windows Navigation Start.wav");
            if (File.Exists(media)) new System.Media.SoundPlayer(media).Play();
            else System.Media.SystemSounds.Asterisk.Play();
        }
        catch { /* egal */ }
    }

    // ===================== Galerie =====================

    private async void ShowShots_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _shotFilter = null;
            await OpenShotsAsync();
        }
        catch (Exception ex) { LogNetError(ex, "Screenshots"); }
    }

    private async Task OpenShotsAsync()
    {
        InfoPanel.Visibility = Visibility.Collapsed;
        ShotsPanel.Visibility = Visibility.Visible;
        ShotsEmpty.Text = "Lade Screenshots …";
        await ReloadShotsAsync();
    }

    private void HideShots_Click(object sender, RoutedEventArgs e)
    {
        ShotsPanel.Visibility = Visibility.Collapsed;
        _thumbGeneration++;
        _shotTiles.Clear();
        _thumbCache.Clear(); // Speicher freigeben
    }

    private async Task ReloadShotsAsync()
    {
        var steamNames = _library.All()
            .Where(x => x.SteamAppId != null)
            .GroupBy(x => x.SteamAppId!)
            .ToDictionary(g => g.Key, g => g.First().Name);
        var settings = _settings;
        var steamPath = _library.SteamPath;
        try
        {
            _allShots = await Task.Run(() => ScreenshotService.Collect(settings, steamNames, steamPath));
        }
        catch (Exception ex)
        {
            LogNetError(ex, "Screenshots");
            _allShots = new();
        }
        BuildShotFilters();
        ShowShotTiles();
    }

    private void BuildShotFilters()
    {
        ShotFilterPanel.Children.Clear();
        var games = _allShots.GroupBy(s => s.Game, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (Game: g.Key, Count: g.Count(), Newest: g.Max(x => x.Time)))
            .OrderByDescending(g => g.Newest)
            .ToList();
        if (_shotFilter != null && !games.Any(g => g.Game.Equals(_shotFilter, StringComparison.CurrentCultureIgnoreCase)))
            games.Insert(0, (_shotFilter, 0, DateTime.MinValue));

        AddFilterChip($"Alle ({_allShots.Count})", null);
        foreach (var g in games) AddFilterChip($"{g.Game} ({g.Count})", g.Game);
    }

    private void AddFilterChip(string text, string? game)
    {
        var chip = new RadioButton
        {
            Content = text,
            Style = (Style)FindResource("Chip"),
            GroupName = "ShotFilter",
            IsChecked = string.Equals(game, _shotFilter, StringComparison.CurrentCultureIgnoreCase),
        };
        chip.Checked += (_, _) =>
        {
            _shotFilter = game;
            ShowShotTiles();
        };
        ShotFilterPanel.Children.Add(chip);
    }

    private void ShowShotTiles()
    {
        var list = _shotFilter == null
            ? _allShots
            : _allShots.Where(s => s.Game.Equals(_shotFilter, StringComparison.CurrentCultureIgnoreCase)).ToList();
        _shotTiles.Clear();
        foreach (var s in list.Take(400))
            _shotTiles.Add(new ShotTile { Shot = s, Thumb = _thumbCache.GetValueOrDefault(s.File) });

        ShotsTitle.Text = _shotFilter == null ? "SCREENSHOTS" : $"SCREENSHOTS · {_shotFilter.ToUpperInvariant()}";
        ShotsEmpty.Text = list.Count > 0 ? ""
            : $"Noch keine Screenshots{(_shotFilter != null ? " von " + _shotFilter : "")}.\nIm Spiel einfach „{_settings.ScreenshotKey}“ drücken.";
        ShotsEmpty.Visibility = list.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        LoadThumbsAsync();
    }

    private async void LoadThumbsAsync()
    {
        int gen = ++_thumbGeneration;
        try
        {
            foreach (var t in _shotTiles.ToList())
            {
                if (gen != _thumbGeneration) return;
                if (t.Thumb != null) continue;
                if (!_thumbCache.TryGetValue(t.Shot.File, out var img))
                {
                    var file = t.Shot.File;
                    img = await Task.Run(() => GameLibrary.LoadImage(file, 320));
                    if (_thumbCache.Count > 450) _thumbCache.Clear();
                    _thumbCache[file] = img;
                }
                t.Thumb = img;
            }
        }
        catch (Exception ex) { LogNetError(ex, "Screenshots"); }
    }

    private void ShotTile_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ShotTile t) OpenUrlOrFile(t.Shot.File);
    }

    private void ShotTile_RightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ShotTile t) return;
        var menu = new ContextMenu();
        void Add(string header, Action a)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => a();
            menu.Items.Add(item);
        }
        Add("🖼  Öffnen", () => OpenUrlOrFile(t.Shot.File));
        Add("📁  Im Ordner zeigen", () => ShowInFolder(t.Shot.File));
        Add("📋  Kopieren (zum Einfügen in Discord & Co.)", () => CopyImage(t.Shot.File));
        menu.Items.Add(new Separator());
        Add("🗑  In den Papierkorb", () => DeleteShot(t));
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static void OpenUrlOrFile(string file)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose(); }
        catch { /* kein Bildbetrachter */ }
    }

    private static void ShowInFolder(string file)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = false })?.Dispose(); }
        catch { /* egal */ }
    }

    private void CopyImage(string file)
    {
        var img = GameLibrary.LoadImage(file, 0);
        if (img is System.Windows.Media.Imaging.BitmapSource bmp)
        {
            try
            {
                Clipboard.SetImage(bmp);
                ShowToast("Bild kopiert – jetzt z. B. in Discord mit Strg + V einfügen.");
            }
            catch { ShowToast("Kopieren hat nicht geklappt – bitte nochmal versuchen."); }
        }
    }

    private void DeleteShot(ShotTile t)
    {
        if (MessageBox.Show(this, $"Diesen Screenshot in den Papierkorb verschieben?\n\n{Path.GetFileName(t.Shot.File)}",
                "Screenshot löschen", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(t.Shot.File,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            _allShots.Remove(t.Shot);
            _shotTiles.Remove(t);
            _thumbCache.Remove(t.Shot.File);
            BuildShotFilters();
        }
        catch (OperationCanceledException) { /* abgebrochen */ }
        catch (Exception ex) { ShowToast("Löschen fehlgeschlagen: " + ex.Message); }
    }

    /// <summary>Galerie gefiltert auf ein Spiel öffnen (Rechtsklick auf eine Spiel-Kachel).</summary>
    private async void ShowShotsFor(LibraryEntry entry)
    {
        try { await ShowShotsForAsync(entry); }
        catch (Exception ex) { LogNetError(ex, "Screenshots"); }
    }

    private async Task ShowShotsForAsync(LibraryEntry entry)
    {
        _shotFilter = entry.Name;
        await OpenShotsAsync();
        // Steam-/Game-Bar-Namen weichen manchmal leicht ab – dann den ähnlichsten Namen nehmen
        if (!_allShots.Any(s => s.Game.Equals(entry.Name, StringComparison.CurrentCultureIgnoreCase)))
        {
            var safe = ScreenshotNaming.SafeFolderName(entry.Name);
            var alt = _allShots.Select(s => s.Game).FirstOrDefault(g => g.Equals(safe, StringComparison.CurrentCultureIgnoreCase));
            if (alt != null)
            {
                _shotFilter = alt;
                BuildShotFilters();
                ShowShotTiles();
            }
        }
    }

    // ===================== Einstellungen =====================

    private void LoadShotSettingsIntoUi()
    {
        var key = ScreenshotService.KeyChoices.Contains(_settings.ScreenshotKey) ? _settings.ScreenshotKey : "Strg+F12";
        _settings.ScreenshotKey = key;
        foreach (var rb in new[] { ShotKeyPrint, ShotKeyF12, ShotKeyCtrlF12, ShotKeyAltF12 })
            rb.IsChecked = (string)rb.Tag == key;
        (_settings.ScreenshotJpg ? ShotJpg : ShotPng).IsChecked = true;
        ShotSoundCheck.IsChecked = _settings.ScreenshotSound;
        ShotOtherCheck.IsChecked = _settings.ScreenshotOtherSources;
        ShotFolderText.Text = ScreenshotService.FolderOf(_settings);
    }

    private void ShotKey_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || sender is not RadioButton rb) return;
        _settings.ScreenshotKey = (string)rb.Tag;
        _settings.Save();
        RegisterShotKey();
    }

    private void ShotFormat_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.ScreenshotJpg = ShotJpg.IsChecked == true;
        _settings.Save();
    }

    private void ShotOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.ScreenshotSound = ShotSoundCheck.IsChecked == true;
        _settings.ScreenshotOtherSources = ShotOtherCheck.IsChecked == true;
        _settings.Save();
    }

    private void ChangeShotFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Ordner für Screenshots",
            InitialDirectory = Directory.Exists(ScreenshotService.FolderOf(_settings)) ? ScreenshotService.FolderOf(_settings) : null,
        };
        if (dlg.ShowDialog(this) != true) return;
        _settings.ScreenshotFolder = dlg.FolderName;
        _settings.Save();
        ShotFolderText.Text = ScreenshotService.FolderOf(_settings);
    }

    private void OpenShotFolder_Click(object sender, RoutedEventArgs e)
    {
        var dir = ScreenshotService.FolderOf(_settings);
        if (_shotFilter != null && ShotsPanel.Visibility == Visibility.Visible)
        {
            var sub = Path.Combine(dir, ScreenshotNaming.SafeFolderName(_shotFilter));
            if (Directory.Exists(sub)) dir = sub;
        }
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = false })?.Dispose();
        }
        catch { /* egal */ }
    }
}
