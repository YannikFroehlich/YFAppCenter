using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace YFAppCenter;

/// <summary>
/// Store für die eigenen Windows-Programme. Die Seite ist apps.yfserver.de (Repo yf-apps, dort web/app.js), der Katalog
/// repo.yfserver.de/repo/windows.json (yf-apps/windows.tsv). Installiert wird nur, was im Katalog steht, aus den
/// GitHub-Releases des Projekts kommt und dessen SHA-256 stimmt; die Programme aktualisieren sich danach selbst (Velopack).
/// </summary>
internal static partial class Store
{
#if DEBUG
    // Zum Testen einer lokalen Store-Seite vor dem Deploy, etwa YFAPPCENTER_STORE_URL=http://localhost:4324/
    public static readonly string PageUrl = Environment.GetEnvironmentVariable("YFAPPCENTER_STORE_URL") ?? "https://apps.yfserver.de/";
#else
    public const string PageUrl = "https://apps.yfserver.de/";
#endif
#if DEBUG
    private static readonly string CatalogUrl = Environment.GetEnvironmentVariable("YFAPPCENTER_CATALOG_URL") ?? "https://repo.yfserver.de/repo/windows.json";
    private static readonly string PrivateCatalogUrl = Environment.GetEnvironmentVariable("YFAPPCENTER_PRIVATE_CATALOG_URL") ?? "https://repo.yfserver.de/private/repo/windows.json";
#else
    private const string CatalogUrl = "https://repo.yfserver.de/repo/windows.json";
    private const string PrivateCatalogUrl = "https://repo.yfserver.de/private/repo/windows.json";
#endif
    private const string Owner = "YannikFroehlich";
    public const string OwnRepo = Owner + "/YFAppCenter";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";

    /// <summary>Ein Programm aus windows.json. <see cref="Key"/> ist sein Schlüssel unter „Uninstall“ (bei Velopack die packId).</summary>
    public sealed record Entry(string Repo, string Version, string Name, string Url, string Sha256, string Key);

    public static string DataFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "YFAppCenter", "WebView2");

    /// <summary>Nur die Store-Seite selbst darf in der WebView laufen und Installationen anstoßen.</summary>
    public static bool IsStorePage(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u) && new Uri(PageUrl) is var page
        && u.Scheme == page.Scheme && u.IdnHost == page.IdnHost && u.Port == page.Port;

    public static async Task<Dictionary<string, Entry>> LoadCatalogAsync(HttpClient http, string? basicAuthToken = null, CancellationToken cancel = default)
    {
        var catalog = Parse(await http.GetStringAsync(CatalogUrl, cancel));
        if (!string.IsNullOrWhiteSpace(basicAuthToken))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, PrivateCatalogUrl);
                req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", basicAuthToken);
                using var res = await http.SendAsync(req, cancel);
                if (res.IsSuccessStatusCode)
                {
                    foreach (var (repo, entry) in Parse(await res.Content.ReadAsStringAsync(cancel)))
                    {
                        catalog["private:" + repo] = entry;
                    }
                }
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException or FormatException)
            {
                Debug.WriteLine(e);
            }
        }

        return catalog;
    }

    /// <summary>Liest windows.json und lässt jeden Eintrag weg, der nicht sicher installierbar ist (siehe <see cref="IsSafe"/>).</summary>
    public static Dictionary<string, Entry> Parse(string json)
    {
        var result = new Dictionary<string, Entry>();
        using var doc = JsonDocument.Parse(json);
        foreach (var app in doc.RootElement.EnumerateObject())
        {
            if (app.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string Text(string name) => app.Value.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var entry = new Entry(app.Name, Text("version"), Text("name"), Text("url"), Text("sha256").ToLowerInvariant(), Text("key"));
            if (IsSafe(entry))
            {
                result[entry.Repo] = entry;
            }
        }

        return result;
    }

    /// <summary>
    /// Eine .exe aus einem Release eines eigenen Repos, mit Prüfsumme und harmlosem Registry-Namen. So kann auch ein
    /// manipulierter Katalog nur eigene Installer starten, und nur unverändert.
    /// </summary>
    internal static bool IsSafe(Entry e) =>
        RepoName().IsMatch(e.Repo) && e.Repo.StartsWith(Owner + "/", StringComparison.Ordinal)
        && FileName().IsMatch(e.Name) && e.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        && TagOf(e.Url) is not ("" or "." or "..") && e.Url == $"https://github.com/{e.Repo}/releases/download/{Uri.EscapeDataString(TagOf(e.Url))}/{e.Name}"
        && Sha256().IsMatch(e.Sha256)
        && KeyName().IsMatch(e.Key);

    private static string TagOf(string url)
    {
        var parts = url.Split('/');
        return parts.Length == 9 ? Uri.UnescapeDataString(parts[7]) : "";
    }

    /// <summary>
    /// Installierte Version, sonst null. Gesucht wird die Installation nur für diesen Benutzer (HKCU, Velopack-Setup)
    /// und die für alle Benutzer (HKLM „MSI:&lt;key&gt;“, Velopack-MSI). Die Version kommt aus current\sq.version: Velopack
    /// aktualisiert sie bei jedem Update, DisplayVersion des MSI-Eintrags bleibt auf der zuerst installierten stehen.
    /// </summary>
    public static string? InstalledVersion(string key)
    {
        using var k = OpenUninstall(key, out _);
        if (k?.GetValue("UninstallString") is not string { Length: > 0 })
        {
            return null;
        }

        return (k.GetValue("InstallLocation") is string { Length: > 0 } location ? ReadVelopackVersion(location) : null)
            ?? k.GetValue("DisplayVersion") as string;
    }

    /// <summary>
    /// Installierte Programme aus dem Katalog, für die es eine neuere Version gibt. Ohne das YFAppCenter selbst
    /// (<see cref="AppUpdater"/>) und ohne Installationen für alle Benutzer, die der Store nicht aktualisieren kann.
    /// </summary>
    public static List<Entry> FindUpdates(IEnumerable<Entry> catalog) =>
        FindUpdates(catalog.Where(entry => !IsMachineInstall(entry.Key)), InstalledVersion);

    internal static List<Entry> FindUpdates(IEnumerable<Entry> catalog, Func<string, string?> installedVersion) =>
        [.. catalog.Where(entry => entry.Repo != OwnRepo && IsNewer(entry.Version, installedVersion(entry.Key)))];

    private static bool IsNewer(string version, string? installed) =>
        Velopack.SemanticVersion.TryParse(version, out var a) && Velopack.SemanticVersion.TryParse(installed ?? "", out var b) && a > b;

    /// <summary>Für alle Benutzer installiert (MSI): solche Programme aktualisieren sich selbst, ein Setup daneben legte eine zweite Kopie an.</summary>
    public static bool IsMachineInstall(string key)
    {
        using var k = OpenUninstall(key, out var machine);
        return k is not null && machine;
    }

    /// <summary>Startdatei eines installierten Programms: DisplayIcon zeigt bei Velopack auf die EXE (Setup: in „current“, MSI: der Starter).</summary>
    public static string? MainExe(string key)
    {
        using var k = OpenUninstall(key, out _);
        var path = (k?.GetValue("DisplayIcon") as string)?.Split(',')[0].Trim('"');
        return path is not null && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
    }

    /// <summary>Installationsordner eines installierten Programms aus dem Uninstall-Eintrag, sonst null.</summary>
    public static string? InstallLocation(string key)
    {
        using var k = OpenUninstall(key, out _);
        return k?.GetValue("InstallLocation") is string { Length: > 0 } dir && Directory.Exists(dir) ? dir : null;
    }

    /// <summary>
    /// Beendet alle laufenden Prozesse im Installationsordner des Programms, bevor ein Update-Setup läuft –
    /// sonst sperrt Windows die Dateien in „current“ und der Installer schlägt mit „in Benutzung“ fehl.
    /// </summary>
    public static async Task CloseRunningAsync(string key, CancellationToken cancel = default)
    {
        if (InstallLocation(key) is { } location)
        {
            await Task.Run(() => CloseProcessesInDirectory(location), cancel);
        }
    }

    internal static bool IsPathInDirectory(string? filePath, string directory)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        try
        {
            var full = Path.GetFullPath(filePath);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    /// <summary>
    /// Schließt erst sauber über das Hauptfenster (speichert Zustand) und beendet dann hart (Tray-Apps). Mehrere Runden,
    /// weil beim Beenden noch etwas nachstarten kann, etwa der eigene Updater des Programms. Bleibt etwas übrig
    /// (als Administrator gestartet), sagt die Meldung, was zu tun ist, statt den Installer scheitern zu lassen.
    /// </summary>
    internal static void CloseProcessesInDirectory(string directory)
    {
        for (var round = 0; round < 3; round++)
        {
            var running = ProcessesInDirectory(directory);
            if (running.Count == 0)
            {
                return;
            }

            var deadline = Stopwatch.StartNew();
            running.ForEach(p => Try(() => p.CloseMainWindow()));
            running.ForEach(p => Try(() => p.WaitForExit((int)Math.Max(0, 2500 - deadline.ElapsedMilliseconds))));
            running.ForEach(p => Try(() =>
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
            }));
            running.ForEach(p => p.Dispose());
            // Kurz warten, bis Windows alle Datei-Handles im Installationsordner freigegeben hat.
            Thread.Sleep(350);
        }

        var left = ProcessesInDirectory(directory);
        if (left.Count > 0)
        {
            var name = left[0].ProcessName;
            left.ForEach(p => p.Dispose());
            throw new InvalidOperationException($"{name} läuft noch und lässt sich nicht beenden, bitte selbst schließen");
        }

        // Schon beendet oder kein Zugriff: entscheidend ist nur, was danach noch läuft.
        static void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException)
            {
            }
        }
    }

    internal static List<Process> ProcessesInDirectory(string directory)
    {
        var found = new List<Process>();
        foreach (var p in Process.GetProcesses())
        {
            if (p.Id != Environment.ProcessId && IsPathInDirectory(ExecutablePath(p.Id), directory))
            {
                found.Add(p);
            }
            else
            {
                p.Dispose();
            }
        }

        return found;
    }

    /// <summary>Anders als Process.MainModule auch für Prozesse, die als Administrator laufen.</summary>
    private static string? ExecutablePath(int processId)
    {
        const uint queryLimitedInformation = 0x1000;
        using var handle = OpenProcess(queryLimitedInformation, false, processId);
        var path = new char[32768];
        var length = path.Length;
        return !handle.IsInvalid && QueryFullProcessImageName(handle, 0, path, ref length) ? new string(path, 0, length) : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] path, ref int length);

    private static RegistryKey? OpenUninstall(string key, out bool machine)
    {
        var user = Registry.CurrentUser.OpenSubKey(UninstallKey + key);
        machine = user is null;
        return user ?? Registry.LocalMachine.OpenSubKey(UninstallKey + "MSI:" + key);
    }

    /// <summary>Version aus &lt;Installationsordner&gt;\current\sq.version (NuGet-Manifest von Velopack), sonst null.</summary>
    internal static string? ReadVelopackVersion(string installDir)
    {
        try
        {
            var doc = System.Xml.Linq.XDocument.Load(Path.Combine(installDir, "current", "sq.version"));
            return doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "version")?.Value is { Length: > 0 } v ? v : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Lädt den Installer in einen eigenen Temp-Ordner und prüft die Prüfsumme; bei Abweichung wird die Datei gelöscht.
    /// Bricht die Verbindung ab oder kommt <paramref name="stall"/> lang nichts mehr, beginnt der Download neu, höchstens dreimal.
    /// </summary>
    public static async Task<string> DownloadAsync(HttpClient http, Entry entry, IProgress<double> progress, CancellationToken cancel = default, TimeSpan? stall = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await DownloadOnceAsync(http, entry, progress, stall ?? TimeSpan.FromSeconds(30), cancel);
            }
            catch (Exception e) when (attempt < 3 && !cancel.IsCancellationRequested
                                          && e is HttpRequestException or HttpIOException or OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), cancel);
            }
        }
    }

    private static async Task<string> DownloadOnceAsync(HttpClient http, Entry entry, IProgress<double> progress, TimeSpan stall, CancellationToken cancel)
    {
        var folder = Path.Combine(Path.GetTempPath(), "YFAppCenter-Store");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, entry.Name);
        using (var response = await http.GetAsync(entry.Url, HttpCompletionOption.ResponseHeadersRead, cancel))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 0;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var target = File.Create(path);
            var buffer = new byte[81920];
            long done = 0;
            // HttpClient.Timeout gilt nur bis zu den Kopfzeilen: ohne eigene Frist hinge ein stehender Download für immer.
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            while (true)
            {
                stalled.CancelAfter(stall);
                var read = await source.ReadAsync(buffer, stalled.Token);
                if (read == 0)
                {
                    break;
                }

                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                done += read;
                if (total > 0)
                {
                    progress.Report((double)done / total);
                }
            }
        }

        if (!HashMatches(path, entry.Sha256))
        {
            File.Delete(path);
            throw new InvalidDataException("Prüfsumme stimmt nicht");
        }

        return path;
    }

    internal static bool HashMatches(string path, string sha256)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file)) == sha256;
    }

    /// <summary>Velopack-Setup ohne Fenster; über eine ältere Installation gestartet, ersetzt es sie durch die neue Version.</summary>
    public static async Task RunInstallerAsync(string path, CancellationToken cancel = default)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path, "--silent") { UseShellExecute = false })
                ?? throw new InvalidOperationException("Installer startet nicht");
            await process.WaitForExitAsync(cancel);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Installer meldet Fehler {process.ExitCode}");
            }
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Noch gesperrt (Virenscanner): die Installation ist trotzdem fertig, der nächste Download überschreibt die Datei.
                Debug.WriteLine(e);
            }
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-][A-Za-z0-9_.-]*/[A-Za-z0-9_-][A-Za-z0-9_.-]*$")]
    private static partial Regex RepoName();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.+-]*$")]
    private static partial Regex FileName();

    [GeneratedRegex(@"^[0-9a-f]{64}$")]
    private static partial Regex Sha256();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_.-]*$")]
    private static partial Regex KeyName();
}
