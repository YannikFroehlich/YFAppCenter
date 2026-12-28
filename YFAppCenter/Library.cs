using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using Windows.Management.Deployment;
using Windows.Storage;
using Windows.Storage.FileProperties;
using YFTimeTracker.Core.Models;
using YFTimeTracker.Core.Services;
using YFTimeTracker.Windows.Processes;
using YFTimeTracker.Windows.SystemInfo;

namespace YFAppCenter;

public sealed class LibraryEntry : INotifyPropertyChanged
{
    private ImageSource? icon;
    private Task? iconLoading;
    private bool isRunning;
    private TimeSpan? playtime;

    /// <summary>"Steam:123" für erkannte Spiele, "manual:…" für selbst hinzugefügte Einträge.</summary>
    public required string Id { get; init; }
    public required string Name { get; set; }
    /// <summary>Datei, Verknüpfung oder URI (steam://…), die beim Starten geöffnet wird.</summary>
    public required string Target { get; set; }
    public string? IconPath { get; set; }
    /// <summary>Breites Titelbild und Schriftzug aus dem Steam-Cache; für das Banner der Startseite.</summary>
    public string? HeroPath { get; set; }
    public string? LogoPath { get; set; }
    /// <summary>Querformatiges Titelbild aus dem Steam-Cache; für die Kacheln.</summary>
    public string? HeaderPath { get; set; }
    /// <summary>Installationsordner erkannter Spiele; läuft eine .exe darin, gilt das Spiel als gestartet.</summary>
    public string? InstallDirectory { get; set; }
    public bool IsGame { get; set; }
    public bool IsManual { get; init; }
    public bool Hidden { get; set; }
    public bool Favorite { get; set; }
    public string? Category { get; set; }
    public DateTime? LastLaunched { get; set; }

    // Änderungen des Nutzers an erkannten Spielen; überleben jede neue Suche.
    public string? CustomName { get; set; }
    public string? CustomTarget { get; set; }
    public string? CustomIconPath { get; set; }
    public string? CustomCoverPath { get; set; }

    [JsonIgnore]
    public bool IsRunning
    {
        get => isRunning;
        set
        {
            if (isRunning != value)
            {
                isRunning = value;
                Notify(nameof(IsRunning));
            }
        }
    }

    [JsonIgnore] public string DisplayName => CustomName ?? Name;
    [JsonIgnore] public string LaunchTarget => CustomTarget ?? Target;
    [JsonIgnore] public string? IconSource => CustomIconPath ?? IconPath;
    [JsonIgnore] public string? TileArtPath => CustomCoverPath ?? HeaderPath;

    /// <summary>Kachelbild; null, solange es im Hintergrund lädt. Danach meldet sich die Eigenschaft von selbst.</summary>
    [JsonIgnore]
    public ImageSource? TileArt
    {
        get
        {
            if (TileArtPath is not { } path)
            {
                return null;
            }

            var loading = ImageCache.LoadTileAsync(path);
            if (loading.IsCompleted)
            {
                return loading.Result;
            }

            _ = NotifyWhenLoadedAsync(loading);
            return null;
        }
    }

    private async Task NotifyWhenLoadedAsync(Task loading)
    {
        await loading;
        Notify(nameof(TileArt));
    }

    /// <summary>Meldet eine Änderung an die Oberfläche; ohne Namen gelten alle Eigenschaften als geändert.</summary>
    public void Notify(string property = "") => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));

    /// <summary>Gesamte Spielzeit laut YFTimeTracker; null ohne Tracker oder wenn das Spiel dort nicht vorkommt.</summary>
    [JsonIgnore]
    public TimeSpan? Playtime
    {
        get => playtime;
        set
        {
            if (playtime != value)
            {
                playtime = value;
                Notify(nameof(Subtitle));
            }
        }
    }

    [JsonIgnore]
    public string SourceName => IsManual ? (IsGame ? "Spiel" : "Programm") : Id.Split(':')[0] switch
    {
        "Epic" => "Epic Games",
        "Gog" => "GOG",
        "BattleNet" => "Battle.net",
        "Ubisoft" => "Ubisoft Connect",
        "EaApp" => "EA app",
        var source => source
    };

    [JsonIgnore]
    public string Subtitle => Playtime is { } time ? $"{SourceName} · {FormatPlaytime(time)}" : SourceName;

    public static string FormatPlaytime(TimeSpan time) =>
        time.TotalHours < 1 ? $"{(int)time.TotalMinutes} Min." : $"{time.TotalHours:0.#} Std.";

    /// <summary>Symbol des Programms; lädt erst, wenn die Oberfläche es zum ersten Mal zeigt.</summary>
    [JsonIgnore]
    public ImageSource? Icon
    {
        get
        {
            _ = EnsureIconAsync();
            return icon;
        }
    }

    public Task EnsureIconAsync() => iconLoading ??= LoadIconAsync();

    private async Task LoadIconAsync()
    {
        var source = IconSource;
        var loading = IconLoader.LoadAsync(source);
        var cached = loading.IsCompleted;
        var loaded = await loading;
        // Inzwischen wurde ein anderes Startziel gewählt: dessen Symbol gilt.
        if (loaded.Image is null || source != IconSource)
        {
            return;
        }

        (icon, IconColor) = (loaded.Image, loaded.Color);
        Tint = TintOf(loaded.Color);
        Notify(nameof(Tint));
        // Aus dem Zwischenspeicher steht das Symbol schon da, wenn die Abfrage zurückkehrt.
        if (!cached)
        {
            Notify(nameof(Icon));
        }
    }

    /// <summary>Nach einem neuen Startziel: Symbol beim nächsten Anzeigen neu laden.</summary>
    public void ResetIcon() => (icon, iconLoading) = (null, null);

    /// <summary>Kräftigste Farbe des Symbols; null, solange es nicht geladen ist.</summary>
    [JsonIgnore] public Color? IconColor { get; private set; }

    /// <summary>Kartenfläche in der abgedunkelten Farbe des Symbols.</summary>
    [JsonIgnore] public SolidColorBrush? Tint { get; private set; }

    private static SolidColorBrush TintOf(Color color)
    {
        var tint = new SolidColorBrush(Mix(color, Color.FromRgb(0x1D, 0x20, 0x26), 0.34));
        tint.Freeze();
        return tint;
    }

    /// <summary>Wie <see cref="Tint"/>, aus einer Farbangabe wie „#6366f1“; null, wenn sie fehlt oder nicht stimmt.</summary>
    internal static SolidColorBrush? TintOf(string? color)
    {
        try
        {
            return color is null ? null : TintOf((Color)ColorConverter.ConvertFromString(color));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static Color Mix(Color color, Color ground, double share) => Color.FromRgb(
        (byte)(color.R * share + ground.R * (1 - share)),
        (byte)(color.G * share + ground.G * (1 - share)),
        (byte)(color.B * share + ground.B * (1 - share)));

    /// <summary>Kräftigste Farbe eines Bildes. Kräftige Farben zählen mehr als Grau, Weiß und Schwarz; Durchsichtiges gar nicht.</summary>
    internal static Color DominantColor(BitmapSource image)
    {
        const double sample = 16;
        var small = new FormatConvertedBitmap(
            new TransformedBitmap(image, new ScaleTransform(sample / image.PixelWidth, sample / image.PixelHeight)),
            PixelFormats.Bgra32, null, 0);
        var pixels = new byte[small.PixelWidth * small.PixelHeight * 4];
        small.CopyPixels(pixels, small.PixelWidth * 4, 0);
        double red = 0, green = 0, blue = 0, total = 0;
        for (var index = 0; index < pixels.Length; index += 4)
        {
            int b = pixels[index], g = pixels[index + 1], r = pixels[index + 2], a = pixels[index + 3];
            var weight = a / 255.0 * (0.05 + (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))) / 255.0);
            (red, green, blue, total) = (red + r * weight, green + g * weight, blue + b * weight, total + weight);
        }

        return total > 0 ? Color.FromRgb((byte)(red / total), (byte)(green / total), (byte)(blue / total)) : Colors.Gray;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    // Name der Kachel für Bedienungshilfen wie die Sprachausgabe.
    public override string ToString() => DisplayName;
}

public static class Library
{
#if DEBUG
    // Entwickler-Builds bekommen eine eigene Bibliothek, sonst überschreiben sie die der installierten App.
    internal const string DataFolderName = "YFAppCenter.Debug";
#else
    internal const string DataFolderName = "YFAppCenter";
#endif

    public static readonly string DataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName);

    private static readonly string LibraryFile = Path.Combine(DataFolder, "library.json");
    private static readonly string ShortcutFolder = Path.Combine(DataFolder, "Shortcuts");
    private static readonly string CoverFolder = Path.Combine(DataFolder, "Covers");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static List<LibraryEntry> Load()
    {
        if (!File.Exists(LibraryFile))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<LibraryEntry>>(File.ReadAllText(LibraryFile)) ?? [];
        }
        catch (JsonException)
        {
            // Kaputte Datei beiseitelegen statt sie beim nächsten Speichern zu überschreiben.
            File.Move(LibraryFile, LibraryFile + $".defekt-{DateTime.Now:yyyyMMdd-HHmmss}");
            return [];
        }
    }

    public static void Save(IEnumerable<LibraryEntry> entries)
    {
        Directory.CreateDirectory(DataFolder);
        var temporary = LibraryFile + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(entries, JsonOptions));
        File.Move(temporary, LibraryFile, overwrite: true);
    }

    // Sicherung für einen neuen PC: Bibliothek, eigene Cover, Verknüpfungskopien und Spielbilder.
    // Einstellungen wie der Autostart gehören zum jeweiligen PC und bleiben draußen.
    private static readonly string[] BackupParts = ["library.json", "Shortcuts", "Covers", "Art"];
    private const string BackupOriginFile = "herkunft.txt";

    public static void Export(string zipPath) => Export(DataFolder, zipPath);

    public static void Import(string zipPath) => Import(zipPath, DataFolder);

    internal static void Export(string dataFolder, string zipPath)
    {
        File.Delete(zipPath);
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var part in BackupParts.Select(part => Path.Combine(dataFolder, part)))
        {
            var files = File.Exists(part) ? [part]
                : Directory.Exists(part) ? Directory.EnumerateFiles(part, "*", SearchOption.AllDirectories) : [];
            foreach (var file in files)
            {
                zip.CreateEntryFromFile(file, Path.GetRelativePath(dataFolder, file).Replace('\\', '/'));
            }
        }

        // Pfade in library.json zeigen in den Datenordner; beim Import wird er durch den des neuen PCs ersetzt.
        using var origin = new StreamWriter(zip.CreateEntry(BackupOriginFile).Open());
        origin.Write(dataFolder);
    }

    internal static void Import(string zipPath, string dataFolder)
    {
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            if (zip.GetEntry("library.json") is null || zip.GetEntry(BackupOriginFile) is null)
            {
                throw new InvalidDataException("Die Datei ist keine Sicherung von YF AppCenter.");
            }
        }

        // Prüft selbst, dass kein Eintrag aus dem Zielordner herausführt.
        ZipFile.ExtractToDirectory(zipPath, dataFolder, overwriteFiles: true);
        var originFile = Path.Combine(dataFolder, BackupOriginFile);
        var origin = File.ReadAllText(originFile);
        File.Delete(originFile);
        if (!string.Equals(origin, dataFolder, StringComparison.OrdinalIgnoreCase))
        {
            var libraryFile = Path.Combine(dataFolder, "library.json");
            File.WriteAllText(libraryFile, File.ReadAllText(libraryFile).Replace(Escaped(origin), Escaped(dataFolder)));
        }

        static string Escaped(string folder) => JsonEncodedText.Encode(folder + Path.DirectorySeparatorChar).ToString();
    }

    /// <summary>
    /// Ersetzt die erkannten Spiele durch das neue Suchergebnis. Eigene Einträge bleiben, Umbenennungen,
    /// Ausblenden usw. werden auf die neu erkannten Einträge übertragen, deinstallierte Spiele fallen weg.
    /// Spiele auf einem gerade fehlenden Laufwerk (USB-Platte, Netzlaufwerk) bleiben samt Einstellungen erhalten.
    /// </summary>
    public static List<LibraryEntry> Merge(IEnumerable<LibraryEntry> existing, IEnumerable<LibraryEntry> detected)
    {
        var previous = existing.ToList();
        var byId = previous.Where(entry => !entry.IsManual).ToDictionary(entry => entry.Id);
        var merged = previous.Where(entry => entry.IsManual).ToList();
        foreach (var entry in detected)
        {
            if (byId.Remove(entry.Id, out var old))
            {
                entry.CustomName = old.CustomName;
                entry.CustomTarget = old.CustomTarget;
                entry.CustomIconPath = old.CustomIconPath;
                entry.CustomCoverPath = old.CustomCoverPath;
                entry.Hidden = old.Hidden;
                entry.IsGame = old.IsGame;
                entry.Favorite = old.Favorite;
                entry.Category = old.Category;
                entry.LastLaunched = old.LastLaunched;
            }

            merged.Add(entry);
        }

        // Übrig sind nicht mehr gefundene Spiele.
        merged.AddRange(byId.Values.Where(entry => IsOnMissingDrive(entry.InstallDirectory)));
        return merged;
    }

    private static bool IsOnMissingDrive(string? directory) =>
        Path.GetPathRoot(directory) is { Length: > 0 } root && !Directory.Exists(root);

    /// <summary>
    /// Bereitet eine Datei als Startziel vor. Verknüpfungen werden kopiert, damit die Originale
    /// (z. B. auf dem Desktop) danach gelöscht werden können.
    /// </summary>
    public static (string Target, string IconPath) ImportFile(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".lnk" or ".url"))
        {
            return (path, path);
        }

        Directory.CreateDirectory(ShortcutFolder);
        var copy = Path.Combine(ShortcutFolder, $"{Guid.NewGuid():N}{extension}");
        File.Copy(path, copy);
        return (copy, ResolveShortcutTarget(copy) ?? copy);
    }

    public static LibraryEntry CreateManual(string path, bool isGame)
    {
        var (target, iconPath) = ImportFile(path);
        var name = Path.GetFileNameWithoutExtension(path);
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description)
        {
            name = description.Trim();
        }

        return new LibraryEntry
        {
            Id = $"manual:{Guid.NewGuid():N}",
            Name = name,
            Target = target,
            IconPath = iconPath,
            IsGame = isGame,
            IsManual = true
        };
    }

    /// <summary>Kopiert ein Cover-Bild in den Datenordner, damit das Original verschoben oder gelöscht werden darf.</summary>
    public static string ImportCover(string path)
    {
        Directory.CreateDirectory(CoverFolder);
        var copy = Path.Combine(CoverFolder, $"{Guid.NewGuid():N}{Path.GetExtension(path).ToLowerInvariant()}");
        File.Copy(path, copy);
        return copy;
    }

    /// <summary>Löscht die Verknüpfungs- und Cover-Kopien eines Eintrags, der aus der Bibliothek entfernt wurde.</summary>
    public static void DeleteImportedFiles(LibraryEntry entry)
    {
        DeleteImportedFile(entry.Target);
        DeleteImportedFile(entry.CustomTarget);
        DeleteImportedFile(entry.CustomCoverPath);
    }

    /// <summary>Löscht nur Kopien, die das AppCenter selbst angelegt hat.</summary>
    public static void DeleteImportedFile(string? path)
    {
        if (path is not null
            && (path.StartsWith(ShortcutFolder, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(CoverFolder, StringComparison.OrdinalIgnoreCase)))
        {
            File.Delete(path);
        }
    }

    /// <summary>Startet eine Datei, eine URI oder einen Befehl mit Argumenten ("C:\…\Programm.exe" --schalter).</summary>
    public static void Launch(string target)
    {
        var (file, arguments) = target.StartsWith('"') ? Uninstaller.SplitCommand(target) : (target, "");
        var workingDirectory = File.Exists(file) ? Path.GetDirectoryName(file) ?? "" : "";
        Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true, WorkingDirectory = workingDirectory })?.Dispose();
    }

    internal static string? ResolveShortcutTarget(string shortcutPath)
    {
        if (!shortcutPath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            string target = shell.CreateShortcut(shortcutPath).TargetPath;
            return File.Exists(target) ? target : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}

public static class RunningDetector
{
    private static readonly WindowsProcessSnapshotProvider Processes = new(NullLogger<WindowsProcessSnapshotProvider>.Instance);

    public static async Task<HashSet<string>> GetRunningIdsAsync(IReadOnlyList<LibraryEntry> entries)
    {
        // Auch der Abgleich läuft im Hintergrund: Einträge mal Prozesse sind schnell Zehntausende Vergleiche.
        return await Task.Run(async () =>
        {
            var processes = await Processes.GetRunningProcessesAsync(CancellationToken.None);
            var processKeys = processes.Select(process => process.ExecutablePathKey).ToList();
            return entries.Where(entry => IsRunning(entry, processKeys)).Select(entry => entry.Id).ToHashSet();
        });
    }

    internal static bool IsRunning(LibraryEntry entry, IReadOnlyList<string> processKeys) => processKeys.Any(BelongsTo(entry));

    /// <summary>
    /// Beendet alle Prozesse, an denen der Eintrag als laufend erkannt wird. Liefert false, wenn einer davon
    /// sich nicht beenden ließ (etwa weil er mit Administratorrechten läuft).
    /// </summary>
    public static async Task<bool> StopAsync(LibraryEntry entry)
    {
        var belongs = BelongsTo(entry);
        var processes = await Task.Run(() => Processes.GetRunningProcessesAsync(CancellationToken.None));
        return await Task.Run(() =>
        {
            var stoppedAll = true;
            foreach (var running in processes.Where(process => belongs(process.ExecutablePathKey)))
            {
                // Die Prozessliste kennt nur Pfade; gleichnamige Prozesse anderer Ordner bleiben verschont.
                foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(running.ExecutablePath)))
                {
                    using (process)
                    {
                        try
                        {
                            if (Key(process.MainModule?.FileName) == running.ExecutablePathKey)
                            {
                                process.Kill();
                                // Sonst zählt der Prozess beim gleich folgenden Abgleich noch als laufend.
                                process.WaitForExit(TimeSpan.FromSeconds(3));
                            }
                        }
                        catch (InvalidOperationException)
                        {
                            // Inzwischen von selbst beendet.
                        }
                        catch (Win32Exception)
                        {
                            // Kein Zugriff, etwa bei Prozessen mit Administratorrechten.
                            stoppedAll = false;
                        }
                    }
                }
            }

            return stoppedAll;
        });
    }

    // ponytail: eigene Einträge zählen nur bei genau derselben .exe. Programme, die über einen Starter
    // laufen (etwa Discords Update.exe), werden nicht erkannt; bei Bedarf Startziel auf die echte .exe setzen.
    private static Func<string, bool> BelongsTo(LibraryEntry entry)
    {
        var prefix = Key(entry.InstallDirectory) is { } directory ? directory + Path.DirectorySeparatorChar : null;
        var executables = new[] { entry.CustomTarget, entry.Target, entry.CustomIconPath, entry.IconPath }
            .Where(path => path?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true)
            .Select(Key)
            .OfType<string>()
            .ToHashSet();
        return key => (prefix is not null && key.StartsWith(prefix, StringComparison.Ordinal)) || executables.Contains(key);
    }

    private static string? Key(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return ExecutablePathNormalizer.CreateKey(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}

public static class Autostart
{
    public const string MinimizedArgument = "--minimized";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    // Im Entwickler-Build ein eigener Eintrag, damit er den Autostart der installierten App nicht umbiegt.
    private const string ValueName = Library.DataFolderName;

    /// <summary>
    /// Velopacks Starter im Installationsordner (eine Ebene über "current"), wie ihn auch der Installer einträgt.
    /// Ohne Installation, etwa beim Entwickeln, die laufende Datei.
    /// </summary>
    private static string Executable
    {
        get
        {
            var installRoot = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory))!;
            var stub = Path.Combine(installRoot, "YF AppCenter.exe");
            return File.Exists(stub) ? stub : Environment.ProcessPath!;
        }
    }

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is not null;
        }
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, $"\"{Executable}\" {MinimizedArgument}");
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}

/// <summary>Startverhalten; liegt neben der Bibliothek, gehört aber nicht zu ihren Einträgen.</summary>
public sealed class AppSettings
{
    private static readonly string SettingsFile = Path.Combine(Library.DataFolder, "settings.json");

    public bool StartFullscreen { get; set; }
    /// <summary>Reihenfolge der Listenseiten: "name", "recent" oder "playtime".</summary>
    public string Sort { get; set; } = "name";
    public bool FullscreenAtLogon { get; set; }
    /// <summary>"cover" (passend zur App auf der Startbühne) oder ein Name aus <see cref="Accents"/>.</summary>
    public string Accent { get; set; } = Accents.FromCover;
    /// <summary>Kachelgröße: 0 klein, 1 mittel, 2 groß.</summary>
    public int TileSize { get; set; } = 1;
    /// <summary>Schnellstarter per Strg+Alt+Y.</summary>
    public bool QuickLaunch { get; set; } = true;
    /// <summary>Auf neue Versionen der Programme aus dem Store hinweisen.</summary>
    public bool StoreUpdateNotices { get; set; } = true;
    /// <summary>Schon gemeldete Updates („YFRemote 2.90.0“), damit nicht jede Anmeldung dieselben meldet.</summary>
    public List<string> NotifiedStoreUpdates { get; set; } = [];
    /// <summary>Zugang zu den privaten Programmen im Store, verschlüsselt (<see cref="Store.ProtectLogin"/>).</summary>
    public string? StoreLogin { get; set; }

    public bool OpensFullscreen(bool atLogon) => StartFullscreen || (atLogon && FullscreenAtLogon);

    /// <summary>Bei der Anmeldung wartet die App im Infobereich, außer sie soll dann sofort im Vollbild aufgehen.</summary>
    public bool StaysInTray(bool atLogon) => atLogon && !FullscreenAtLogon;

    public static AppSettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile)) ?? new();
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Library.DataFolder);
        File.WriteAllText(SettingsFile, JsonSerializer.Serialize(this));
    }
}

public static class GameScanner
{
    private const string SteamworksRedistributablesAppId = "228980";

    private static readonly string[] HelperExecutableNames =
    [
        "unins", "crash", "setup", "redist", "dxsetup", "dotnet", "prereq", "install", "helper",
        "report", "cleanup", "easyanticheat", "beservice", "battleye", "touchup", "cefprocess"
    ];

    public static async Task<List<LibraryEntry>> ScanAsync()
    {
        var provider = new WindowsGameInstallationProvider(NullLogger<WindowsGameInstallationProvider>.Instance);
        var result = await Task.Run(() => provider.DiscoverAsync(CancellationToken.None));
        return await Task.Run(() =>
        {
            var epicAppNames = ReadEpicAppNames();
            var uninstallIcons = ReadUninstallIcons();
            var battleNet = FindBattleNet();
            using var steamKey = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steamRoot = steamKey?.GetValue("SteamPath") as string;
            var entries = new List<LibraryEntry>();
            // Steam meldet manche Spiele doppelt (common + content\app_<Id>); der erste Ordner ist der richtige.
            foreach (var game in result.Games.GroupBy(game => (game.Source, game.ExternalGameId)).Select(group => group.First()))
            {
                if (game.Source == GameSource.Steam && game.ExternalGameId == SteamworksRedistributablesAppId)
                {
                    continue;
                }

                // Das Icon aus dem Deinstallationseintrag ist das offizielle (bei Steam eine eigene .ico).
                var registryIcon = uninstallIcons.GetValueOrDefault(Path.TrimEndingDirectorySeparator(game.InstallDirectory));
                var registryExecutable = registryIcon?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true ? registryIcon : null;
                var executable = game.LaunchExecutablePaths.FirstOrDefault(File.Exists)
                    // Bei EA zeigt das Icon auf das eigentliche Spiel; Battle.net-Spiele brauchen dagegen den Launcher im Hauptordner.
                    ?? (game.Source == GameSource.EaApp ? registryExecutable : null)
                    ?? FindMainExecutable(game.InstallDirectory, game.Name);
                var (xboxTarget, xboxLogo) = game.Source == GameSource.Xbox ? XboxApp(game.ExternalGameId) : (null, null);
                var target = game.Source switch
                {
                    GameSource.Steam => $"steam://rungameid/{game.ExternalGameId}",
                    GameSource.Ubisoft => $"uplay://launch/{game.ExternalGameId}/0",
                    GameSource.Epic when epicAppNames.TryGetValue(game.ExternalGameId, out var appName) =>
                        $"com.epicgames.launcher://apps/{Uri.EscapeDataString(appName)}?action=launch&silent=true",
                    GameSource.Xbox => xboxTarget ?? executable,
                    // Die Spiel-ID ist die uid aus dem Blizzard-Deinstallationseintrag; Battle.net startet damit direkt.
                    GameSource.BattleNet when battleNet is not null => BattleNetLaunch(battleNet, game.ExternalGameId),
                    // GOG, EA und Co.: Spiel direkt starten; nötige Launcher (EA app, Riot Client) starten die Spiele selbst.
                    _ => executable
                };
                if (target is not null)
                {
                    var steamArt = game.Source == GameSource.Steam && steamRoot is not null
                        ? Path.Combine(steamRoot, "appcache", "librarycache")
                        : null;
                    var entry = new LibraryEntry
                    {
                        Id = $"{game.Source}:{game.ExternalGameId}",
                        Name = game.Name,
                        Target = target,
                        IconPath = xboxLogo ?? registryIcon ?? executable,
                        HeroPath = steamArt is null ? null : FindSteamImage(steamArt, game.ExternalGameId, "library_hero.jpg"),
                        LogoPath = steamArt is null ? null : FindSteamImage(steamArt, game.ExternalGameId, "logo.png"),
                        // Neuere Steam-Versionen nennen das Titelbild library_header.jpg.
                        HeaderPath = steamArt is null ? null : FindSteamImage(steamArt, game.ExternalGameId, "header.jpg")
                            ?? FindSteamImage(steamArt, game.ExternalGameId, "library_header.jpg"),
                        InstallDirectory = game.InstallDirectory,
                        IsGame = true
                    };
                    StoreArt.ApplyCached(entry);
                    entries.Add(entry);
                }
            }

            return entries;
        });
    }

    // ponytail: Heuristik – .exe, die wie Spiel/Ordner heißt, sonst flachste, dann größte, die nicht nach
    // Hilfsprogramm aussieht. Trifft bei den meisten Spielen; bei Fehlgriffen Startziel im Kontextmenü ändern.
    internal static string? FindMainExecutable(string directory, string gameName)
    {
        try
        {
            var root = new DirectoryInfo(directory);
            var names = new[] { Letters(gameName), Letters(root.Name) };
            return root
                .EnumerateFiles("*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Where(file => !HelperExecutableNames.Any(name => file.Name.Contains(name, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(file => names.Contains(Letters(Path.GetFileNameWithoutExtension(file.Name))))
                .ThenBy(file => Path.GetRelativePath(root.FullName, file.FullName).Count(c => c == Path.DirectorySeparatorChar))
                .ThenByDescending(file => file.Length)
                .FirstOrDefault()?.FullName;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        static string Letters(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    }

    /// <summary>Neuere Steam-Versionen legen Bilder unter librarycache\&lt;AppId&gt;\&lt;Hash&gt;\ ab, ältere als &lt;AppId&gt;_&lt;Name&gt;.</summary>
    private static string? FindSteamImage(string libraryCache, string appId, string fileName)
    {
        try
        {
            var flat = Path.Combine(libraryCache, $"{appId}_{fileName}");
            if (File.Exists(flat))
            {
                return flat;
            }

            var directory = Path.Combine(libraryCache, appId);
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, fileName, SearchOption.AllDirectories).FirstOrDefault()
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static string BattleNetLaunch(string battleNet, string uid) => $"\"{battleNet}\" --exec=\"launch_uid {uid}\"";

    /// <summary>Battle.net.exe aus dem Deinstallationseintrag des Launchers (uid=battle.net).</summary>
    private static string? FindBattleNet() => ReadUninstallEntries()
        .Where(entry => entry.Command?.Contains("--uid=battle.net", StringComparison.OrdinalIgnoreCase) == true)
        .Select(entry => Path.Combine(entry.Location, "Battle.net.exe"))
        .FirstOrDefault(File.Exists);

    /// <summary>Installationsordner → Icon-Datei aus den Windows-Deinstallationseinträgen.</summary>
    private static Dictionary<string, string> ReadUninstallIcons()
    {
        var icons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (location, displayIcon, _) in ReadUninstallEntries())
        {
            // Format: "C:\Pfad\Spiel.exe",0
            if (displayIcon?.Split(',')[0].Trim().Trim('"') is { Length: > 0 } icon && File.Exists(icon))
            {
                icons.TryAdd(location, icon);
            }
        }

        return icons;
    }

    /// <summary>Windows-Deinstallationseinträge mit Installationsordner, Icon und Deinstallationsbefehl.</summary>
    internal static IEnumerable<(string Location, string? Icon, string? Command)> ReadUninstallEntries()
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (var name in uninstall?.GetSubKeyNames() ?? [])
                {
                    using var entry = uninstall!.OpenSubKey(name);
                    if (entry?.GetValue("InstallLocation") is string { Length: > 0 } location)
                    {
                        yield return (Path.TrimEndingDirectorySeparator(location.Trim().Trim('"')),
                            entry.GetValue("DisplayIcon") as string, entry.GetValue("UninstallString") as string);
                    }
                }
            }
        }
    }

    /// <summary>YFTimeTracker kennt nur die CatalogItemId, die Epic-Start-URI braucht den AppName.</summary>
    private static Dictionary<string, string> ReadEpicAppNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var manifests = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(manifests))
        {
            return names;
        }

        foreach (var file in Directory.EnumerateFiles(manifests, "*.item"))
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(file));
                if (json.RootElement.TryGetProperty("AppName", out var appName) && appName.GetString() is { Length: > 0 } name)
                {
                    names[name] = name;
                    if (json.RootElement.TryGetProperty("CatalogItemId", out var catalogId) && catalogId.GetString() is { Length: > 0 } id)
                    {
                        names[id] = name;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException)
            {
            }
        }

        return names;
    }

    /// <summary>Start-Ziel der Xbox-App und deren Logo (die .exe-Dateien von Xbox-Spielen haben meist kein Icon).</summary>
    private static (string? Target, string? Logo) XboxApp(string packageFamilyName)
    {
        try
        {
            var package = new PackageManager().FindPackagesForUser(string.Empty, packageFamilyName).FirstOrDefault();
            var app = package?.GetAppListEntries().FirstOrDefault();
            if (app is null)
            {
                return (null, null);
            }

            var logo = Path.Combine(Library.DataFolder, "Icons", $"{packageFamilyName}.png");
            if (!File.Exists(logo))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logo)!);
                using var source = app.DisplayInfo.GetLogo(new Windows.Foundation.Size(256, 256)).OpenReadAsync().AsTask().GetAwaiter().GetResult();
                using var output = File.Create(logo);
                source.AsStreamForRead().CopyTo(output);
            }

            return ($@"shell:AppsFolder\{app.AppUserModelId}", logo);
        }
        catch (Exception)
        {
            return (null, null);
        }
    }
}

/// <summary>Liest die Spielzeit aus der Datenbank von YFTimeTracker, falls der installiert ist. Schreibt nie hinein.</summary>
public static class PlaytimeReader
{
    public static readonly string DatabasePath = new WindowsAppPathProvider().DatabasePath;

    /// <summary>
    /// "Steam:123" → Spielzeit, gezählt wie in YFTimeTracker: Basis-Spielzeit plus Sitzungen, laufende bis jetzt.
    /// Beide Programme erkennen Spiele mit demselben Code, daher passen die Kennungen zusammen.
    /// </summary>
    /// <param name="since">Nur Spielzeit ab diesem Zeitpunkt zählen (etwa diese Woche), ohne Basis-Spielzeit.</param>
    public static Dictionary<string, TimeSpan> Read(string databasePath, DateTimeOffset now, DateTimeOffset? since = null)
    {
        var playtime = new Dictionary<string, TimeSpan>();
        if (!File.Exists(databasePath))
        {
            return playtime;
        }

        // Ohne Pooling bleibt die Datei nicht offen, während der Tracker hineinschreibt.
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        // Zeitpunkte stehen dort als UTC-Ticks; Sitzungen ohne gespeicherte Dauer laufen noch oder wurden nicht sauber beendet.
        // Für einen Zeitraum wird jede Sitzung auf [since, now] zugeschnitten.
        var (baseline, seconds) = since is null
            ? ("COALESCE(g.BaselinePlaytimeMinutes, 0) * 60",
                "COALESCE(s.DurationSeconds, MAX(0, (COALESCE(s.EndedAtUtc, $now) - s.StartedAtUtc) / 10000000))")
            : ("0",
                "MAX(0, (MIN(COALESCE(s.EndedAtUtc, s.StartedAtUtc + s.DurationSeconds * 10000000, $now), $now) - MAX(s.StartedAtUtc, $since)) / 10000000)");
        command.CommandText = $"""
            SELECT g.Source, g.ExternalGameId, {baseline} + COALESCE((
                SELECT SUM({seconds})
                FROM GameSessions s WHERE s.GameId = g.Id), 0)
            FROM Games g
            WHERE g.ExternalGameId IS NOT NULL
            """;
        command.Parameters.AddWithValue("$now", now.UtcTicks);
        command.Parameters.AddWithValue("$since", since?.UtcTicks ?? 0);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.GetInt64(2) >= 60)
            {
                playtime[$"{(GameSource)reader.GetInt32(0)}:{reader.GetString(1)}"] = TimeSpan.FromSeconds(reader.GetInt64(2));
            }
        }

        return playtime;
    }

    /// <summary>Spielzeit eines Spiels je Tag, der älteste zuerst, der letzte Wert ist heute.</summary>
    // ponytail: fragt je Tag alle Spiele ab und nimmt die Differenz; bei sehr großer Datenbank eine eigene Abfrage schreiben.
    public static TimeSpan[] ReadDays(string databasePath, string id, DateTimeOffset now, int days)
    {
        var since = Enumerable.Range(0, days)
            .Select(day => now.Date.AddDays(day - days + 1))
            .Select(date => Read(databasePath, now, new DateTimeOffset(date, now.Offset)).GetValueOrDefault(id))
            .Append(TimeSpan.Zero)
            .ToArray();
        return since.Zip(since.Skip(1), (from, next) => from - next).ToArray();
    }
}

public static class Uninstaller
{
    /// <summary>
    /// Startet die Deinstallation eines erkannten Spiels über seinen Launcher oder sein Deinstallationsprogramm.
    /// Liefert false, wenn es keinen Weg dafür gibt (etwa bei Epic Games, das nur selbst deinstalliert).
    /// </summary>
    public static async Task<bool> StartAsync(LibraryEntry entry)
    {
        var id = entry.Id[(entry.Id.IndexOf(':') + 1)..];
        switch (entry.Id.Split(':')[0])
        {
            case "Steam":
                Library.Launch($"steam://uninstall/{id}");
                return true;
            case "Ubisoft":
                Library.Launch($"uplay://uninstall/{id}");
                return true;
            case "Xbox":
                var manager = new PackageManager();
                if (manager.FindPackagesForUser(string.Empty, id).FirstOrDefault() is not { } package)
                {
                    return false;
                }

                await manager.RemovePackageAsync(package.Id.FullName).AsTask();
                return true;
        }

        if (entry.InstallDirectory is null)
        {
            return false;
        }

        var directory = Path.TrimEndingDirectorySeparator(entry.InstallDirectory);
        var command = await Task.Run(() => GameScanner.ReadUninstallEntries()
            .FirstOrDefault(uninstall => uninstall.Command is { Length: > 0 }
                && string.Equals(uninstall.Location, directory, StringComparison.OrdinalIgnoreCase)).Command);
        if (command is null)
        {
            return false;
        }

        var (file, arguments) = SplitCommand(command);
        Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true })?.Dispose();
        return true;
    }

    /// <summary>Teilt einen Befehl aus der Registry in Programm und Argumente; dort steht der Pfad nicht immer in Anführungszeichen.</summary>
    internal static (string File, string Arguments) SplitCommand(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            var close = command.IndexOf('"', 1);
            return close < 0 ? (command.Trim('"'), "") : (command[1..close], command[(close + 1)..].Trim());
        }

        var end = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) + ".exe".Length;
        return end < ".exe".Length ? (command, "") : (command[..end], command[end..].Trim());
    }
}

/// <summary>
/// Holt Titelbild, Banner und Schriftzug aus dem Steam-Shop, für Spiele anderer Launcher über den Namen.
/// Die Bilder liegen danach im Datenordner; ein leerer Ordner merkt sich, dass es das Spiel dort nicht gibt.
/// </summary>
public static class StoreArt
{
    private const string ImageBase = "https://shared.cloudflare.steamstatic.com/store_item_assets/steam/apps";
    private const string StoreApi = "https://store.steampowered.com/api";
    private static readonly string ArtFolder = Path.Combine(Library.DataFolder, "Art");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private static string FolderFor(string id) => Path.Combine(ArtFolder, string.Join("_", id.Split(Path.GetInvalidFileNameChars())));

    /// <summary>Übernimmt schon geladene Bilder, ohne etwas herunterzuladen. Bilder aus dem Steam-Cache haben Vorrang.</summary>
    public static void ApplyCached(LibraryEntry entry)
    {
        var folder = FolderFor(entry.Id);
        entry.HeaderPath ??= Existing(Path.Combine(folder, "header.jpg"));
        entry.HeroPath ??= Existing(Path.Combine(folder, "library_hero.jpg"));
        entry.LogoPath ??= Existing(Path.Combine(folder, "logo.png"));

        static string? Existing(string path) => File.Exists(path) ? path : null;
    }

    /// <summary>Lädt Bilder für erkannte Spiele ohne Titelbild. Liefert true, wenn neue dazugekommen sind.</summary>
    public static async Task<bool> FetchMissingAsync(IEnumerable<LibraryEntry> entries)
    {
        var changed = false;
        foreach (var entry in entries.Where(entry => entry is { IsManual: false, IsGame: true, HeaderPath: null }).ToList())
        {
            var folder = FolderFor(entry.Id);
            if (Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                var appId = entry.Id.StartsWith("Steam:", StringComparison.Ordinal) ? entry.Id["Steam:".Length..] : await FindAppIdAsync(entry.Name);
                var images = new Dictionary<string, byte[]>();
                var urls = new Dictionary<string, string?>();
                if (appId is not null)
                {
                    // Neuere Spiele haben das Titelbild unter einem Pfad mit Hash, den nur die Shop-Daten kennen.
                    urls["header.jpg"] = await HeaderUrlAsync(appId);
                    urls["library_hero.jpg"] = $"{ImageBase}/{appId}/library_hero.jpg";
                    urls["logo.png"] = $"{ImageBase}/{appId}/logo.png";
                }

                foreach (var (file, url) in urls)
                {
                    if (url is null)
                    {
                        continue;
                    }

                    using var response = await Http.GetAsync(url);
                    if (response.StatusCode != HttpStatusCode.NotFound)
                    {
                        images[file] = await response.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync();
                    }
                }

                // Erst schreiben, wenn alles geklappt hat: ohne Netz wird es beim nächsten Mal erneut versucht.
                Directory.CreateDirectory(folder);
                foreach (var (file, bytes) in images)
                {
                    await File.WriteAllBytesAsync(Path.Combine(folder, file), bytes);
                }

                ApplyCached(entry);
                changed |= images.Count > 0;
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or IOException)
            {
            }
        }

        return changed;
    }

    private static async Task<string?> FindAppIdAsync(string name)
    {
        var url = $"{StoreApi}/storesearch/?cc=US&l=english&term={Uri.EscapeDataString(name)}";
        using var json = JsonDocument.Parse(await Http.GetStringAsync(url));
        var results = json.RootElement.GetProperty("items").EnumerateArray()
            .Select(item => (Name: item.GetProperty("name").GetString() ?? "", Id: item.GetProperty("id").GetInt32()))
            .ToList();
        if (MatchAppId(name, results) is { } id)
        {
            return id.ToString();
        }

        // Zusätze wie "Cities: Skylines II - PC Edition" findet die Shop-Suche nicht; dann ohne sie suchen.
        var dash = name.LastIndexOf(" - ", StringComparison.Ordinal);
        return dash > 0 ? await FindAppIdAsync(name[..dash]) : null;
    }

    private static async Task<string?> HeaderUrlAsync(string appId)
    {
        using var json = JsonDocument.Parse(await Http.GetStringAsync($"{StoreApi}/appdetails?appids={appId}&filters=basic"));
        return json.RootElement.GetProperty(appId).TryGetProperty("data", out var data)
            && data.TryGetProperty("header_image", out var url) ? url.GetString() : null;
    }

    // ponytail: Abgleich nur über den Namen. Erst ein genauer Treffer, sonst der beste Treffer, wenn ein Name wortweise
    // mit dem anderen beginnt ("Overwatch" ↔ "Overwatch® 2"), aber nicht bei Soundtrack, DLC und Co. des Spiels.
    // Erwischt das ein falsches Spiel: eigenes Cover setzen.
    private static readonly HashSet<string> NonGameWords =
        ["soundtrack", "ost", "dlc", "demo", "playtest", "artbook", "server", "sdk", "editor", "upgrade", "pass", "pack"];

    internal static int? MatchAppId(string name, IReadOnlyList<(string Name, int Id)> results)
    {
        var words = Words(name);
        if (words.Length == 0 || results.Count == 0)
        {
            return null;
        }

        if (results.FirstOrDefault(result => Words(result.Name).SequenceEqual(words)) is { Id: > 0 } exact)
        {
            return exact.Id;
        }

        var best = Words(results[0].Name);
        var (shorter, longer) = best.Length < words.Length ? (best, words) : (words, best);
        return shorter.Length > 0 && longer.Take(shorter.Length).SequenceEqual(shorter)
            && !best.Skip(shorter.Length).Any(NonGameWords.Contains) ? results[0].Id : null;

        static string[] Words(string text) =>
            Regex.Split(text.ToLowerInvariant(), @"[^\p{L}\p{Nd}]+").Where(word => word.Length > 0).ToArray();
    }
}

public static class ImageCache
{
    /// <summary>
    /// Dekodierbreite für Kachelbilder in Pixeln; die App setzt sie passend zur Bildschirmskalierung,
    /// damit Bilder scharf sind, ohne mehr Speicher als nötig zu belegen.
    /// </summary>
    public static int TileWidth { get; set; } = 280;

    // Nur vom UI-Thread benutzt. Große Bilder (Startbühne) landen nicht hier, sie belegen je bis zu 10 MB.
    private static readonly Dictionary<string, Task<ImageSource?>> Tiles = new(StringComparer.OrdinalIgnoreCase);

    // Beim schnellen Scrollen nicht alle Kerne mit Dekodieren belegen.
    private static readonly SemaphoreSlim Decoders = new(3);

    public static Task<ImageSource?> LoadTileAsync(string path) =>
        Tiles.TryGetValue(path, out var loading) ? loading : Tiles[path] = LoadAsync(path, TileWidth);

    /// <summary>Dekodiert ein Bild im Hintergrund, verkleinert auf <paramref name="decodeWidth"/>.</summary>
    public static async Task<ImageSource?> LoadAsync(string? path, int decodeWidth)
    {
        if (path is null)
        {
            return null;
        }

        await Decoders.WaitAsync();
        try
        {
            return await Task.Run(() => Decode(path, decodeWidth));
        }
        finally
        {
            Decoders.Release();
        }
    }

    public static ImageSource? Decode(string path, int decodeWidth)
    {
        try
        {
            using var file = File.OpenRead(path);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.StreamSource = file;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
                                              or FileFormatException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}

/// <summary>Symbol samt seiner kräftigsten Farbe; beides entsteht im Hintergrund.</summary>
public readonly record struct LoadedIcon(ImageSource? Image, Color Color);

public static class IconLoader
{
    // Icons erscheinen in Kacheln mit 56 px und auf der Startbühne ohne Bild mit 112 px; 128 px bleiben in Kacheln auch bei
    // 200 % Skalierung scharf und brauchen ein Viertel von 256 px.
    private const int IconSize = 128;

    // Nur vom UI-Thread benutzt.
    private static readonly Dictionary<string, Task<LoadedIcon>> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Task<LoadedIcon> LoadAsync(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return Task.FromResult(default(LoadedIcon));
        }

        if (!Cache.TryGetValue(path, out var task))
        {
            Cache[path] = task = Task.Run(() => LoadCoreAsync(path));
        }

        return task;
    }

    private static async Task<LoadedIcon> LoadCoreAsync(string path)
    {
        // Verknüpfungen öffnet StorageFile grundsätzlich nicht; dann zählt das Symbol ihres Ziels.
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            if (Library.ResolveShortcutTarget(path) is not { } target)
            {
                return FromShell(path);
            }

            path = target;
        }

        // Bei vielen gleichzeitigen Anfragen schlägt die Shell gelegentlich fehl; ein zweiter Versuch reicht dann.
        for (var attempt = 0; attempt < 3 && File.Exists(path); attempt++)
        {
            if (await TryLoadAsync(path) is { } image)
            {
                return new(image, LibraryEntry.DominantColor(image));
            }

            await Task.Delay(500);
        }

        return FromShell(path);
    }

    /// <summary>Notlösung mit nur 32 px: das Symbol, das auch der Explorer zeigt.</summary>
    private static LoadedIcon FromShell(string path)
    {
        try
        {
            using var icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (icon is null)
            {
                return default;
            }

            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, System.Windows.Int32Rect.Empty, null);
            image.Freeze();
            return new(image, LibraryEntry.DominantColor(image));
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or Win32Exception)
        {
            return default;
        }
    }

    private static async Task<BitmapSource?> TryLoadAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var thumbnail = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, IconSize, ThumbnailOptions.ResizeThumbnail);
            if (thumbnail is null || thumbnail.Size == 0)
            {
                return null;
            }

            using var stream = thumbnail.AsStreamForRead();
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = IconSize;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
