using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace YFAppCenter;

/// <summary>
/// Bereich „Store“: die eigenen Windows-Programme als Karten, Details im Panel rechts, Bilder in groß.
/// Katalog, Prüfung und Installation stehen in <see cref="Store"/>, der Zustand jedes Programms in <see cref="StoreItem"/>.
/// </summary>
public partial class MainWindow
{
    private const double StoreCardMinWidth = 330;

    private static readonly HttpClient StoreHttp = new() { DefaultRequestHeaders = { { "User-Agent", "YFAppCenter" } } };
    private List<StoreItem> storeItems = [];
    private Task<bool>? storeLoading;

    private StoreItem? StoreDetailsItem => StoreDetailsHost.DataContext as StoreItem;

    /// <summary>Zeigt oder versteckt den Store. Beim Öffnen steht sofort der letzte Stand da, der neue kommt nach.</summary>
    private void ShowStore(bool show)
    {
        var opening = show && StoreHost.Visibility != Visibility.Visible;
        StoreHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (opening)
        {
            StoreHost.ScrollToTop();
            FadeIn(StoreHost, StoreShift, TranslateTransform.YProperty, 12);
            _ = LoadStoreAsync();
        }
    }

    /// <summary>Lädt Katalog und Texte neu; mehrere Aufrufe zugleich teilen sich eine Anfrage. Liefert false ohne Verbindung.</summary>
    private Task<bool> LoadStoreAsync() => storeLoading is { IsCompleted: false } running ? running : storeLoading = LoadAsync();

    private async Task<bool> LoadAsync()
    {
        if (storeItems.Count == 0)
        {
            ShowStorePage("Wird geladen …");
        }

        try
        {
            var loadingCatalog = Store.LoadCatalogAsync(StoreHttp, settings.StoreLogin);
            var apps = await Store.LoadAppsAsync(StoreHttp);
            var catalog = await loadingCatalog;
            // Bekannte Programme behalten: an ihnen hängen laufende Downloads und die fertigen Bilder.
            var known = storeItems.ToDictionary(item => item.Info.CatalogKey);
            var items = new List<StoreItem>();
            foreach (var app in apps)
            {
                if (!catalog.TryGetValue(app.CatalogKey, out var entry))
                {
                    continue;
                }

                if (known.TryGetValue(app.CatalogKey, out var item))
                {
                    item.SetCatalog(app, entry);
                }
                else
                {
                    item = new StoreItem(app, entry);
                }

                items.Add(item);
            }

            storeItems = items;
            await RefreshInstalledAsync();
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException)
        {
            // Kein Internet oder Store nicht erreichbar: der letzte Stand bleibt stehen.
            Debug.WriteLine(e);
            ShowStorePage("Der Store ist gerade nicht erreichbar.");
            return false;
        }
    }

    /// <summary>Liest die installierten Versionen neu, etwa wenn sich ein Programm inzwischen selbst aktualisiert hat.</summary>
    private async Task RefreshInstalledAsync()
    {
        if (storeItems.Count == 0)
        {
            // Noch nichts geladen: der Hinweis dazu bleibt stehen.
            return;
        }

        var keys = storeItems.Select(item => item.Entry.Key).ToList();
        var installed = await Task.Run(() => keys.ConvertAll(key => (Store.InstalledVersion(key), Store.IsMachineInstall(key))));
        foreach (var (item, (version, machine)) in storeItems.Where(item => keys.Contains(item.Entry.Key))
                     .Select(item => (item, installed[keys.IndexOf(item.Entry.Key)])))
        {
            item.SetInstalled(version, machine);
        }

        ShowStorePage();
        ShowStoreUpdates();
    }

    /// <param name="notice">Statt der Karten, solange es noch keine gibt; sonst klein neben der Überschrift.</param>
    private void ShowStorePage(string? notice = null)
    {
        List<StoreSection> sections =
        [
            new("Updates", storeItems.FindAll(item => item is { Installed: not null } && WantsUpdate(item))),
            new("Entdecken", storeItems.FindAll(item => item.Installed is null)),
            new("Installiert", storeItems.FindAll(item => item is { Installed: not null } && !WantsUpdate(item)))
        ];
        sections.RemoveAll(section => section.Items.Count == 0);
        var shown = StoreSections.ItemsSource as List<StoreSection> ?? [];
        // Unverändert nicht neu aufbauen: Fokus, Scrollstand und Bilder bleiben.
        if (sections.Count != shown.Count || sections.Zip(shown).Any(pair => pair.First.Title != pair.Second.Title || !pair.First.Items.SequenceEqual(pair.Second.Items)))
        {
            var focused = StoreHost.IsKeyboardFocusWithin ? (Keyboard.FocusedElement as Button)?.Tag as StoreItem : null;
            StoreSections.ItemsSource = sections;
            if (focused is not null)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => FocusStoreCard(focused));
            }
        }

        var updates = storeItems.Count(item => item.State == StoreState.Update);
        StoreSubtitle.Text = storeItems.Count == 0 ? "Meine Programme für Windows"
            : $"{storeItems.Count} Programme · {updates switch { 0 => "alles aktuell", 1 => "1 Update", _ => $"{updates} Updates" }}";
        StoreUpdateAll.Visibility = updates > 1 ? Visibility.Visible : Visibility.Collapsed;
        StoreNotice.Text = notice;
        StoreNoticePanel.Visibility = notice is null ? Visibility.Collapsed : Visibility.Visible;
        StoreLoginButton.ToolTip = settings.StoreLogin is null ? "Private Programme: anmelden" : "Private Programme: abmelden";
        StoreLoginGlyph.SetResourceReference(TextBlock.ForegroundProperty, settings.StoreLogin is null ? "MutedBrush" : "AccentBrush");

        static bool WantsUpdate(StoreItem item) => item.State == StoreState.Update || item.IsBusy;
    }

    /// <summary>Punkt am Store-Symbol (NavItem zeigt ihn, solange es einen Tooltip gibt) und Eintrag im Infobereich.</summary>
    private void ShowStoreUpdates()
    {
        var updates = settings.StoreUpdateNotices ? storeItems.FindAll(item => item.State == StoreState.Update) : [];
        var text = updates.Count == 1 ? $"Update für {updates[0].Info.Name}" : $"{updates.Count} Updates im Store";
        StoreNav.ToolTip = updates.Count == 0 ? null : $"{text}: {string.Join(", ", updates.Select(item => $"{item.Info.Name} {item.Entry.Version}"))}";
        trayStoreItem.Text = text;
        trayStoreItem.Available = updates.Count > 0;

        // Wie beim eigenen Update: melden nur, wenn man den Punkt nicht sieht, und jede Version nur einmal.
        var versions = updates.ConvertAll(item => $"{item.Entry.Key} {item.Entry.Version}");
        var fresh = versions.Except(settings.NotifiedStoreUpdates).ToList();
        if (fresh.Count > 0 && !IsVisible)
        {
            settings.NotifiedStoreUpdates = versions;
            settings.Save();
            ShowTrayNotice(text, $"{string.Join(", ", fresh)}. Klicken, um den Store zu öffnen.", OpenStore);
        }
    }

    private void OpenStore()
    {
        BringToFront();
        StoreNav.IsChecked = true;
    }

    private void FocusStoreCard(StoreItem? item) => FindDescendants<Button>(StoreSections).FirstOrDefault(button => button.Tag == item)?.Focus();

    private void OnStoreSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Karten füllen die Zeile; die Bildhöhe folgt ihrer Breite. Zwei passen auch ins kleinste Fenster. Ränder wie in StoreHost und an den Karten.
        var available = Math.Max(StoreCardMinWidth, e.NewSize.Width - SideMargins - ScrollBarWidth) + TileGap;
        var columns = Math.Max(2, (int)(available / (StoreCardMinWidth + TileGap)));
        Resources["StoreColumns"] = columns;
        Resources["StoreArtHeight"] = Math.Round((available / columns - TileGap - 20) * 9 / 16);
    }

    private async void OnStoreReloadClick(object sender, RoutedEventArgs e) => await LoadStoreAsync();

    private async void OnStoreActionClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not StoreItem item)
        {
            return;
        }

        switch (item.State)
        {
            case StoreState.Downloading:
                item.Cancel();
                break;
            case StoreState.Installed:
                OpenStoreItem(item);
                break;
            case StoreState.Available or StoreState.Update when await ConfirmCloseAsync(item):
                await InstallAsync(item);
                break;
        }
    }

    private async void OnStoreUpdateAllClick(object sender, RoutedEventArgs e)
    {
        // Erst alles fragen, dann laden: so muss danach niemand mehr davorsitzen.
        var confirmed = new List<StoreItem>();
        foreach (var item in storeItems.FindAll(item => item.State == StoreState.Update))
        {
            if (await ConfirmCloseAsync(item))
            {
                confirmed.Add(item);
            }
        }

        await Task.WhenAll(confirmed.Select(InstallAsync));
    }

    private void OpenStoreItem(StoreItem item)
    {
        if (Store.MainExe(item.Entry.Key) is not { } exe)
        {
            ShowDialogCard($"„{item.Info.Name}“ konnte nicht gestartet werden", "Die Programmdatei fehlt. Eine neue Installation behebt das meist.");
            return;
        }

        CloseStoreDetails();
        if (library.Find(entry => string.Equals(entry.LaunchTarget, exe, StringComparison.OrdinalIgnoreCase)) is { } known)
        {
            Launch(known);
            return;
        }

        try
        {
            Library.Launch(exe);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            ShowDialogCard($"„{item.Info.Name}“ konnte nicht gestartet werden", exception.Message);
        }
    }

    /// <summary>Läuft das Programm, muss es für das Update beendet werden; das nicht ungefragt tun.</summary>
    private async Task<bool> ConfirmCloseAsync(StoreItem item) =>
        item.Installed is null || !await Store.IsRunningAsync(item.Entry.Key)
        || ShowDialogCard($"„{item.Info.Name}“ läuft gerade", "Für das Update wird es geschlossen und danach wieder gestartet. Nicht Gespeichertes geht verloren.", "Aktualisieren", "Abbrechen");

    private async Task InstallAsync(StoreItem item)
    {
        // Doppelklick, oder „Alle aktualisieren“ läuft schon.
        if (!item.IsOffer)
        {
            return;
        }

        var isNew = item.Installed is null;
        var cancel = item.Begin();
        string? error = null;
        try
        {
            // Immer den frischen Katalog: ein älterer nennt womöglich einen Installer, den es nicht mehr gibt.
            if (!await LoadStoreAsync())
            {
                throw new HttpRequestException();
            }

            var entry = item.Entry;
            var path = await Store.DownloadAsync(StoreHttp, entry, new Progress<double>(item.Report), cancel);
            cancel.ThrowIfCancellationRequested();
            item.BeginInstall();
            var wasRunning = await Store.IsRunningAsync(entry.Key);
            await Store.CloseRunningAsync(entry.Key);
            await Store.RunInstallerAsync(path);
            FinishInstall(item, entry.Key, isNew, wasRunning && !await Store.IsRunningAsync(entry.Key));
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Selbst abgebrochen: kein Fehler.
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or InvalidOperationException
                                      or OperationCanceledException or UnauthorizedAccessException or Win32Exception)
        {
            error = e is HttpRequestException or HttpIOException or OperationCanceledException ? "Keine Verbindung" : e.Message;
        }

        item.End(error);
        await RefreshInstalledAsync();
    }

    /// <summary>Nach der ersten Installation steht das Programm auch in der Bibliothek; lief es vor dem Update, läuft es wieder.</summary>
    private void FinishInstall(StoreItem item, string key, bool isNew, bool restart)
    {
        if (Store.MainExe(key) is not { } exe)
        {
            return;
        }

        if (isNew && !library.Exists(entry => string.Equals(entry.LaunchTarget, exe, StringComparison.OrdinalIgnoreCase)))
        {
            var entry = Library.CreateManual(exe, item.Info.Game);
            entry.Name = item.Info.Name;
            library.Add(entry);
            SaveAndRefresh();
        }

        if (restart)
        {
            Library.Launch(exe);
        }
    }

    // ---------- Details ----------

    private void OnStoreCardClick(object sender, RoutedEventArgs e)
    {
        StoreDetailsHost.DataContext = ((Button)sender).Tag;
        StoreDetailsScroller.ScrollToTop();
        StoreDetailsHost.Visibility = Visibility.Visible;
        FadeIn(StoreDetailsHost, StoreDetailsShift, TranslateTransform.XProperty, 40);
        // Beim ersten Öffnen gibt es den Inhalt der ScrollViewer-Vorlage noch nicht; ohne Layout ginge der Fokus ins Leere.
        StoreDetailsHost.UpdateLayout();
        StoreDetailsAction.Focus();
    }

    private void CloseStoreDetails()
    {
        if (StoreDetailsItem is { } item)
        {
            StoreDetailsHost.Visibility = Visibility.Collapsed;
            StoreDetailsHost.DataContext = null;
            FocusStoreCard(item);
        }
    }

    private void OnStoreDetailsCloseClick(object sender, RoutedEventArgs e) => CloseStoreDetails();

    private void OnStoreDetailsScrimClick(object sender, MouseButtonEventArgs e) => CloseStoreDetails();

    /// <summary>Öffnet die Adresse aus dem Tag des Knopfs im Browser; nur https, sie kommt aus dem Netz.</summary>
    private void OnStoreLinkClick(object sender, RoutedEventArgs e)
    {
        if (Uri.TryCreate((sender as FrameworkElement)?.Tag as string, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
    }

    // ---------- Bilder in groß ----------

    private int shotIndex;

    private void OnShotClick(object sender, RoutedEventArgs e)
    {
        if (StoreDetailsItem is { } item && ((FrameworkElement)sender).Tag is StoreShot shot)
        {
            ShotHost.Visibility = Visibility.Visible;
            FadeIn(ShotHost);
            ShotNext.Focus();
            _ = ShowShotAsync(item.Shots.ToList().IndexOf(shot));
        }
    }

    private async Task ShowShotAsync(int index)
    {
        if (StoreDetailsItem is not { Shots: { Count: > 0 } shots })
        {
            return;
        }

        shotIndex = (index + shots.Count) % shots.Count;
        var shot = shots[shotIndex];
        ShotCaption.Text = shot.Caption;
        ShotCount.Text = $"{shotIndex + 1} von {shots.Count}";
        // Die Vorschau überbrückt, bis die volle Größe da ist.
        ShotImage.Source = shot.Thumb.Source;
        var full = await ImageCache.LoadAsync(await RemoteImage.FetchAsync(shot.Url), 1920);
        // Inzwischen weitergeblättert oder geschlossen?
        if (full is not null && ShotHost.Visibility == Visibility.Visible && StoreDetailsItem?.Shots.ElementAtOrDefault(shotIndex) == shot)
        {
            ShotImage.Source = full;
        }
    }

    private void StepShot(int step) => _ = ShowShotAsync(shotIndex + step);

    private void CloseShot()
    {
        ShotHost.Visibility = Visibility.Collapsed;
        ShotImage.Source = null;
        StoreDetailsAction.Focus();
    }

    private void OnShotPreviousClick(object sender, RoutedEventArgs e) => StepShot(-1);

    private void OnShotNextClick(object sender, RoutedEventArgs e) => StepShot(1);

    private void OnShotCloseClick(object sender, RoutedEventArgs e) => CloseShot();

    private void OnShotScrimClick(object sender, MouseButtonEventArgs e) => CloseShot();

    // ---------- Private Programme ----------

    private async void OnStoreLoginClick(object sender, RoutedEventArgs e)
    {
        if (settings.StoreLogin is not null)
        {
            if (ShowDialogCard("Von den privaten Programmen abmelden?", "Sie verschwinden aus dem Store. Was installiert ist, bleibt auf dem PC.", "Abmelden", "Abbrechen"))
            {
                await SaveLoginAsync(null);
            }

            return;
        }

        var text = "Zeigt private Programme und Entwicklerversionen. Der Zugang ist derselbe wie auf apps.yfserver.de.";
        while (ShowDialogCard("Private Programme", text, "Anmelden", "Abbrechen", "", withPassword: true))
        {
            var login = Store.ProtectLogin(DialogInput.Text.Trim(), DialogPassword.Password);
            DialogPassword.Clear();
            try
            {
                if (await Store.IsValidLoginAsync(StoreHttp, login))
                {
                    await SaveLoginAsync(login);
                    return;
                }

                text = "Benutzername oder Passwort stimmt nicht.";
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
            {
                text = "Der Store ist gerade nicht erreichbar.";
            }
        }
    }

    private async Task SaveLoginAsync(string? login)
    {
        settings.StoreLogin = login;
        settings.Save();
        await LoadStoreAsync();
    }
}
