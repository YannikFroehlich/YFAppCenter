using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace YFAppCenter;

/// <summary>
/// Bereich „Store“: apps.yfserver.de in einer WebView2. Die Seite schickt {act: "hello" | "install" | "open", repo} und
/// bekommt {installed: {repo: version}} sowie {repo, progress: 0..1 | "install" | null, error?} zurück (Vertrag in
/// yf-apps/web/app.js). Links auf andere Seiten öffnen im Standardbrowser.
/// </summary>
public partial class MainWindow
{
    private static readonly HttpClient StoreHttp = new() { DefaultRequestHeaders = { { "User-Agent", "YFAppCenter" } } };
    private WebView2? storeView;
    private Dictionary<string, Store.Entry> storeCatalog = [];
    private string? storeAuth;
    private readonly HashSet<string> storeBusy = [];

    /// <summary>Zeigt oder versteckt den Store; die WebView entsteht beim ersten Öffnen.</summary>
    private void ShowStore(bool show)
    {
        StoreHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && storeView is null)
        {
            _ = CreateStoreViewAsync();
        }
    }

    private async Task CreateStoreViewAsync()
    {
        storeView = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x15, 0x17, 0x1C) };
        StoreHost.Children.Add(storeView);
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: Store.DataFolder);
            await storeView.EnsureCoreWebView2Async(environment);
        }
        catch (Exception e) when (e is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            StoreHost.Children.Clear();
            StoreHost.Children.Add(new TextBlock
            {
                Text = "Der Store braucht die Microsoft Edge WebView2-Laufzeit; sie fehlt oder startet nicht.",
                Margin = new Thickness(40), TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        var core = storeView.CoreWebView2;
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        core.Settings.IsStatusBarEnabled = false;
#if !DEBUG
        core.Settings.AreDevToolsEnabled = false;
#endif
        core.NavigationStarting += (_, e) =>
        {
            if (!Store.IsStorePage(e.Uri))
            {
                e.Cancel = true;
                OpenInBrowser(e.Uri);
            }
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenInBrowser(e.Uri);
        };
        core.WebMessageReceived += OnStoreMessage;
        storeView.Source = new Uri(Store.PageUrl);
    }

    private static void OpenInBrowser(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp))
        {
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
        }
    }

    private async void OnStoreMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!Store.IsStorePage(e.Source))
        {
            return;
        }

        string act, repo;
        string? auth = null;
        var hasAuth = false;
        try
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            act = message.RootElement.GetProperty("act").GetString() ?? "";
            repo = message.RootElement.TryGetProperty("repo", out var r) ? r.GetString() ?? "" : "";
            if (message.RootElement.TryGetProperty("auth", out var a))
            {
                hasAuth = true;
                auth = a.ValueKind == JsonValueKind.String ? a.GetString() : null;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return;
        }

        if (hasAuth)
        {
            storeAuth = string.IsNullOrWhiteSpace(auth) ? null : auth;
        }

        try
        {
            switch (act)
            {
                case "hello":
                    storeCatalog = await Store.LoadCatalogAsync(StoreHttp, storeAuth);
                    PostInstalled();
                    break;
                case "open" when storeCatalog.TryGetValue(repo, out var entry) && Store.MainExe(entry.Key) is { } exe:
                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                    break;
                case "install":
                    await InstallFromStoreAsync(repo);
                    break;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or System.ComponentModel.Win32Exception)
        {
            // Katalog nicht erreichbar: die Seite zeigt dann ihren eigenen Fehlerzustand.
            Debug.WriteLine(ex);
        }
    }

    private async Task InstallFromStoreAsync(string repo)
    {
        // Immer den frischen Katalog: so installiert der Store die Version, die die Seite gerade anzeigt.
        try
        {
            storeCatalog = await Store.LoadCatalogAsync(StoreHttp, storeAuth);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            // Sonst passierte nach dem Klick sichtbar nichts.
            PostStore(new { repo, progress = (object?)null, error = "Store nicht erreichbar" });
            return;
        }

        if (!storeCatalog.TryGetValue(repo, out var entry) || entry.Repo == Store.OwnRepo || !storeBusy.Add(repo))
        {
            return;
        }

        string? error = null;
        if (Store.IsMachineInstall(entry.Key))
        {
            // Ein Setup legte sonst eine zweite Kopie nur für diesen Benutzer an.
            storeBusy.Remove(repo);
            PostStore(new { repo, progress = (object?)null, error = "für alle Benutzer installiert, aktualisiert sich selbst" });
            return;
        }

        try
        {
            var last = -1;
            var progress = new Progress<double>(fraction =>
            {
                // Nur bei ganzen Prozent, sonst flutet der Download die Seite mit Nachrichten.
                var percent = (int)(fraction * 100);
                if (percent != last)
                {
                    last = percent;
                    PostStore(new { repo, progress = percent / 100.0 });
                }
            });
            var path = await Store.DownloadAsync(StoreHttp, entry, progress);
            PostStore(new { repo, progress = "install" });
            await Store.CloseRunningAsync(entry.Key);
            await Store.RunInstallerAsync(path);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or InvalidOperationException
                                       or TaskCanceledException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            error = ex is HttpRequestException or HttpIOException or TaskCanceledException ? "Download fehlgeschlagen" : ex.Message;
        }
        finally
        {
            storeBusy.Remove(repo);
        }

        PostStore(new { repo, progress = (object?)null, error });
        PostInstalled();
    }

    private void PostInstalled()
    {
        PostStore(new { installed = storeCatalog
            .Select(kv => (Key: kv.Key, Version: Store.InstalledVersion(kv.Value.Key)))
            .Where(app => app.Version is not null)
            .ToDictionary(app => app.Key, app => app.Version) });
        ShowStoreUpdates();
    }

    /// <summary>Sieht beim Start und alle paar Stunden nach, ob es für installierte Programme neue Versionen gibt.</summary>
    private async Task CheckStoreUpdatesAsync()
    {
        try
        {
            storeCatalog = await Store.LoadCatalogAsync(StoreHttp, storeAuth);
            ShowStoreUpdates();
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            // Kein Internet oder Store nicht erreichbar: beim nächsten Mal erneut versuchen.
            Debug.WriteLine(e);
        }
    }

    /// <summary>Punkt am Store-Symbol (NavItem zeigt ihn, solange es einen Tooltip gibt) und Eintrag im Infobereich.</summary>
    private void ShowStoreUpdates()
    {
        var updates = settings.StoreUpdateNotices ? Store.FindUpdates(storeCatalog.Values) : [];
        var text = updates.Count == 1 ? $"Update für {updates[0].Key}" : $"{updates.Count} Updates im Store";
        StoreNav.ToolTip = updates.Count == 0 ? null : $"{text}: {string.Join(", ", updates.Select(entry => $"{entry.Key} {entry.Version}"))}";
        trayStoreItem.Text = text;
        trayStoreItem.Available = updates.Count > 0;

        // Wie beim eigenen Update: melden nur, wenn man den Punkt nicht sieht, und jede Version nur einmal.
        var fresh = updates.Select(entry => $"{entry.Key} {entry.Version}").Except(settings.NotifiedStoreUpdates).ToList();
        if (fresh.Count > 0 && !IsVisible)
        {
            settings.NotifiedStoreUpdates = [.. updates.Select(entry => $"{entry.Key} {entry.Version}")];
            settings.Save();
            ShowTrayNotice(text, $"{string.Join(", ", fresh)}. Klicken, um den Store zu öffnen.", OpenStore);
        }
    }

    private void OpenStore()
    {
        BringToFront();
        StoreNav.IsChecked = true;
    }

    private void PostStore(object message) => storeView?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message));
}
