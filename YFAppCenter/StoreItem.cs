using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;

namespace YFAppCenter;

public enum StoreState
{
    Available,
    Update,
    Installed,
    Downloading,
    Installing
}

/// <summary>Ein Bereich der Store-Seite, etwa „Updates“.</summary>
public sealed record StoreSection(string Title, IReadOnlyList<StoreItem> Items)
{
    // Name für Bedienungshilfen wie die Sprachausgabe.
    public override string ToString() => Title;
}

/// <summary>Ein Bild des Programms; die Vorschau lädt erst, wenn sie zu sehen ist.</summary>
public sealed record StoreShot(RemoteImage Thumb, string Url, string Caption);

/// <summary>Ein Programm im Store: Texte, Installer und was damit gerade passiert.</summary>
public sealed class StoreItem : INotifyPropertyChanged
{
    private CancellationTokenSource? download;
    private bool installing;

    public StoreItem(Store.AppInfo info, Store.Entry entry) => SetCatalog(info, entry);

    public event PropertyChangedEventHandler? PropertyChanged;

    public Store.AppInfo Info { get; private set; } = null!;
    public Store.Entry Entry { get; private set; } = null!;
    public RemoteImage Icon { get; private set; } = null!;
    public IReadOnlyList<StoreShot> Shots { get; private set; } = [];
    public StoreShot? Cover => Shots.Count > 0 ? Shots[0] : null;
    public SolidColorBrush? Tint { get; private set; }

    /// <summary>Installierte Version, sonst null.</summary>
    public string? Installed { get; private set; }
    /// <summary>Für alle Benutzer installiert (MSI): nur das Programm selbst kann sich dann aktualisieren.</summary>
    public bool Machine { get; private set; }
    public string? Error { get; private set; }
    /// <summary>Fortschritt des Downloads von 0 bis 1.</summary>
    public double Progress { get; private set; }

    public StoreState State =>
        installing ? StoreState.Installing
        : download is not null ? StoreState.Downloading
        : Installed is null ? StoreState.Available
        : IsOutdated && !Machine ? StoreState.Update
        : StoreState.Installed;

    public bool IsBusy => State is StoreState.Downloading or StoreState.Installing;
    public bool HasError => Error is not null && !IsBusy;
    /// <summary>Installieren und Aktualisieren sind der hervorgehobene Knopf, Öffnen und Abbrechen nicht.</summary>
    public bool IsOffer => State is StoreState.Available or StoreState.Update;
    private bool IsOutdated => Store.IsNewer(Entry.Version, Installed);

    public string Status => State switch
    {
        StoreState.Downloading => $"Lädt … {(int)(Progress * 100)} %",
        StoreState.Installing => "Wird installiert …",
        _ when HasError => Error!,
        StoreState.Available => $"{SizeText} · Version {Entry.Version}",
        StoreState.Update => $"{Installed} → {Entry.Version}",
        _ when IsOutdated => $"{Installed}, aktualisiert sich selbst",
        _ => $"Installiert · {Installed}"
    };

    public string Action => State switch
    {
        StoreState.Available => "Installieren",
        StoreState.Update => "Aktualisieren",
        StoreState.Downloading => "Abbrechen",
        StoreState.Installing => "Moment …",
        _ => Info.Game ? "Spielen" : "Öffnen"
    };

    public string Description => Info.Description ?? Info.Summary;
    public string SizeText => $"{Entry.Size / 1048576.0:0} MB";
    public string DateText => Entry.Date is { } date ? $"{date.LocalDateTime:d. MMMM yyyy}" : "Unbekannt";
    public string NeedsText => Info.Needs is { } needs ? $"{needs}, 64 Bit" : "Windows 11, 64 Bit";
    public string UpdateHint => Info.Manual ? "Neue Versionen gibt es hier im Store." : $"Nach der Installation aktualisiert sich {Info.Name} selbst, oder hier im Store.";
    /// <summary>Eigene Projektseite; fehlt sie, steht dort nur der Quellcode, den es ohnehin gibt.</summary>
    public string? ProjectUrl => Info.Link?.StartsWith("https://github.com/", StringComparison.Ordinal) == false ? Info.Link : null;
    public bool HasProject => ProjectUrl is not null;
    public string SourceUrl => $"https://github.com/{Info.Repo}";

    /// <summary>Übernimmt einen neu geladenen Katalog; ein laufender Download bleibt davon unberührt.</summary>
    public void SetCatalog(Store.AppInfo info, Store.Entry entry)
    {
        // Bilder nur neu anlegen, wenn sich etwas geändert hat, sonst flackern sie bei jedem Laden.
        if (Info is null || !Info.SameAs(info))
        {
            Icon = new RemoteImage(info.Icon, 128);
            Shots = [.. (info.Shots ?? []).Where(shot => shot.Length == 3).Select(shot => new StoreShot(new RemoteImage(shot[1], 720), shot[0], shot[2]))];
            Tint = LibraryEntry.TintOf(info.Color);
        }

        (Info, Entry) = (info, entry);
        Notify();
    }

    public void SetInstalled(string? version, bool machine)
    {
        if ((version, machine) != (Installed, Machine))
        {
            (Installed, Machine) = (version, machine);
            Notify();
        }
    }

    /// <summary>Beginnt einen Download; <see cref="Cancel"/> bricht ihn über das gelieferte Token ab.</summary>
    public CancellationToken Begin()
    {
        download = new CancellationTokenSource();
        (Progress, Error) = (0, null);
        Notify();
        return download.Token;
    }

    public void Report(double fraction)
    {
        // Nur bei ganzen Prozent, sonst zeichnet jedes Datenpaket die Karte neu.
        if ((int)(fraction * 100) != (int)(Progress * 100))
        {
            Progress = fraction;
            Notify();
        }
    }

    /// <summary>Ab hier läuft der Installer und lässt sich nicht mehr abbrechen.</summary>
    public void BeginInstall()
    {
        (installing, Progress) = (true, 1);
        Notify();
    }

    public void End(string? error)
    {
        download?.Dispose();
        (download, installing, Progress, Error) = (null, false, 0, error);
        Notify();
    }

    public void Cancel()
    {
        if (!installing)
        {
            download?.Cancel();
        }
    }

    // Name der Karte für Bedienungshilfen wie die Sprachausgabe.
    public override string ToString() => $"{Info.Name}, {Status}";

    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));
}

/// <summary>Bild von apps.yfserver.de oder yfserver.de. Es lädt beim ersten Anzeigen und liegt danach einen Tag im Datenordner.</summary>
public sealed class RemoteImage(string? url, int decodeWidth) : INotifyPropertyChanged
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20), DefaultRequestHeaders = { { "User-Agent", "YFAppCenter" } } };
    private static readonly string Folder = Path.Combine(Library.DataFolder, "Store");
    private ImageSource? source;
    private Task? loading;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ImageSource? Source
    {
        get
        {
            loading ??= LoadAsync();
            return source;
        }
    }

    private async Task LoadAsync()
    {
        source = await ImageCache.LoadAsync(await FetchAsync(url), decodeWidth);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Source)));
    }

    /// <summary>Pfad der Datei im Zwischenspeicher; null, wenn es das Bild nicht gibt. Ohne Netz gilt die alte Datei weiter.</summary>
    internal static async Task<string?> FetchAsync(string? url)
    {
        if (Store.Resolve(url) is not { } uri)
        {
            return null;
        }

        // Ohne ?v=…, damit jede Adresse nur eine Datei belegt.
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(uri.GetLeftPart(UriPartial.Path))))[..32];
        var path = Path.Combine(Folder, name + Path.GetExtension(uri.AbsolutePath));
        try
        {
            if (!File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(1))
            {
                var bytes = await Http.GetByteArrayAsync(uri);
                Directory.CreateDirectory(Folder);
                // Erst vollständig schreiben, dann umbenennen: ein Abbruch hinterlässt kein halbes Bild.
                var part = $"{path}.{Guid.NewGuid():N}";
                await File.WriteAllBytesAsync(part, bytes);
                File.Move(part, path, overwrite: true);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(e);
        }

        return File.Exists(path) ? path : null;
    }
}
