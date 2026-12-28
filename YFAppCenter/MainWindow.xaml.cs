using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace YFAppCenter;

public partial class MainWindow : Window
{
    private const int RecentCount = 20;

    private readonly AppSettings settings = AppSettings.Load();
    private readonly System.Windows.Shell.WindowChrome windowFrame;
    private WindowState stateBeforeFullscreen = WindowState.Normal;
    private bool fullscreen;

    private List<LibraryEntry> library = Library.Load();
    private List<LibraryEntry> visible = [];
    private string filter = "all";
    private LibraryEntry? featured;
    private HashSet<string> runningIds = [];
    private bool checkingRunning;
    private bool rescanOnActivate;
    private readonly System.Windows.Threading.DispatcherTimer runningTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    // Übergänge nur, wenn Windows-Animationen an sind und eine Grafikkarte rendert (nicht etwa über Remotedesktop).
    // Dauerhaft laufende Effekte gibt es bewusst keine: ruht die Maus, zeichnet die App nichts.
    private readonly bool motion = SystemParameters.ClientAreaAnimation && RenderCapability.Tier >> 16 == 2;

    public MainWindow()
    {
        InitializeComponent();
        SetUpRows();
        windowFrame = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
        // Kachelbilder in der tatsächlich benötigten Auflösung laden (auf großen Bildschirmen bis gut 300 px breit).
        ImageCache.TileWidth = (int)(340 * VisualTreeHelper.GetDpi(this).DpiScaleX);
        SetUpSettings();
        SetUpTray();
        IsVisibleChanged += OnVisibilityChanged;
        var atLogon = Environment.GetCommandLineArgs().Contains(Autostart.MinimizedArgument);
        if (settings.OpensFullscreen(atLogon))
        {
            SetFullscreen(true);
        }

        if (settings.StaysInTray(atLogon))
        {
            WindowState = WindowState.Minimized;
            // Beim ersten Anzeigen meldet WPF keinen Zustandswechsel, daher hier selbst in den Infobereich.
            // Bei der Windows-Anmeldung nichts durchsuchen; erst wenn das Fenster zum ersten Mal geöffnet wird.
            Loaded += (_, _) =>
            {
                Hide();
                IsVisibleChanged += RescanOnFirstShow;
            };
        }
        else
        {
            // Erst zeigen, dann suchen: das Fenster steht sofort mit der gespeicherten Bibliothek.
            ContentRendered += async (_, _) => await RescanAsync();
        }

        Refresh();
        // Laufende Programme und Controller nur, solange das Fenster im Vordergrund ist: beim Spielen kosten sie nichts.
        runningTimer.Tick += async (_, _) => await UpdateRunningAsync();
        padTimer.Tick += (_, _) => PollGamepad();
        Activated += async (_, _) =>
        {
            runningTimer.Start();
            padTimer.Start();
            if (rescanOnActivate)
            {
                rescanOnActivate = false;
                await RescanAsync();
            }
            else
            {
                // Zurück nach dem Spielen: die gerade gemessene Zeit zeigen.
                await UpdatePlaytimeAsync();
            }
        };
        Deactivated += (_, _) =>
        {
            runningTimer.Stop();
            padTimer.Stop();
        };
        AppUpdater.SyncInstalledVersion();
        Task.Run(Store.RemoveBrowserData);
        Loaded += async (_, _) => await CheckAllUpdatesAsync();
        updateTimer.Tick += async (_, _) => await CheckAllUpdatesAsync();
        updateTimer.Start();
    }

    private async void RescanOnFirstShow(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            IsVisibleChanged -= RescanOnFirstShow;
            await RescanAsync();
        }
    }

    // Läuft die App per Autostart tagelang, soll sie trotzdem neue Versionen finden.
    private readonly System.Windows.Threading.DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };

    private async Task CheckAllUpdatesAsync()
    {
        await CheckForUpdateAsync();
        await LoadStoreAsync();
    }

    private async Task CheckForUpdateAsync()
    {
        try
        {
            if (await AppUpdater.DownloadUpdateAsync() is { } version && !trayUpdateItem.Available)
            {
                UpdateButton.Content = $"Version {version} installieren";
                UpdateButton.Visibility = Visibility.Visible;
                trayUpdateItem.Text = $"Version {version} installieren";
                trayUpdateItem.Available = true;
                // Im Infobereich (etwa nach dem Autostart) sieht man den Hinweis im Fenster nicht; einmal pro Version melden.
                if (!IsVisible)
                {
                    ShowTrayNotice("Update verfügbar", $"YF AppCenter {version} ist bereit. Klicken, um es jetzt zu installieren.", AppUpdater.ApplyAndRestart);
                }
            }
        }
        catch (Exception)
        {
            // Kein Internet oder GitHub nicht erreichbar: beim nächsten Mal erneut versuchen.
        }
    }

    private void OnUpdateRestartClick(object sender, RoutedEventArgs e) => AppUpdater.ApplyAndRestart();

    /// <summary>Prüft alle paar Sekunden, welche Einträge gerade laufen; nur solange das Fenster sichtbar ist.</summary>
    private async Task UpdateRunningAsync()
    {
        if (checkingRunning || WindowState == WindowState.Minimized)
        {
            return;
        }

        checkingRunning = true;
        try
        {
            var ids = await RunningDetector.GetRunningIdsAsync(library);
            if (!ids.SetEquals(runningIds))
            {
                runningIds = ids;
                Refresh();
            }
        }
        catch (Exception)
        {
            // Nur eine Statusanzeige; beim nächsten Durchlauf wird es erneut versucht.
        }
        finally
        {
            checkingRunning = false;
        }
    }

    private async Task RescanAsync()
    {
        RescanButton.IsEnabled = false;
        StatusText.Text = "Suche installierte Spiele …";
        try
        {
            var detected = await GameScanner.ScanAsync();
            var merged = Library.Merge(library, detected);
            var keptIds = merged.Select(entry => entry.Id).ToHashSet();
            var removed = library.Where(entry => !keptIds.Contains(entry.Id)).ToList();
            library = merged;
            Library.Save(library);
            // Erst nach dem Speichern löschen, damit die Bibliothek nie auf fehlende Dateien zeigt.
            removed.ForEach(Library.DeleteImportedFiles);
            StatusText.Text = "";
            RescanButton.ToolTip = $"Installierte Spiele neu suchen\n{detected.Count} Spiele erkannt · {library.Count(entry => entry.IsManual)} eigene Einträge";
        }
        catch (Exception exception)
        {
            StatusText.Text = $"Spielsuche fehlgeschlagen: {exception.Message}";
        }
        finally
        {
            RescanButton.IsEnabled = true;
        }

        Refresh();
        // Das Detailpanel zeigt noch den Eintrag von vor der Suche.
        if (DetailsEntry is { } shown)
        {
            if (library.Find(entry => entry.Id == shown.Id) is { } current)
            {
                ShowDetails(current);
            }
            else
            {
                CloseDetails();
            }
        }

        await UpdatePlaytimeAsync();
        if (await StoreArt.FetchMissingAsync(library))
        {
            SaveAndRefresh();
        }
    }

    /// <summary>Übernimmt die Spielzeit aus YFTimeTracker; ohne Tracker bleibt sie leer.</summary>
    private async Task UpdatePlaytimeAsync()
    {
        Dictionary<string, TimeSpan> playtime;
        try
        {
            var now = DateTimeOffset.Now;
            // Woche ab Montag, Monat ab dem 1., jeweils 0 Uhr Ortszeit.
            var weekStart = new DateTimeOffset(now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7)), now.Offset);
            var monthStart = new DateTimeOffset(new DateTime(now.Year, now.Month, 1), now.Offset);
            (playtime, weekPlaytime, monthPlaytime) = await Task.Run(() => (
                PlaytimeReader.Read(PlaytimeReader.DatabasePath, now),
                PlaytimeReader.Read(PlaytimeReader.DatabasePath, now, weekStart),
                PlaytimeReader.Read(PlaytimeReader.DatabasePath, now, monthStart)));
        }
        catch (Exception exception) when (exception is Microsoft.Data.Sqlite.SqliteException or IOException)
        {
            // Datenbank gesperrt oder von einer anderen Tracker-Version: beim nächsten Mal erneut versuchen.
            return;
        }

        var changed = false;
        foreach (var entry in library)
        {
            TimeSpan? time = playtime.TryGetValue(entry.Id, out var value) ? value : null;
            changed |= entry.Playtime != time;
            entry.Playtime = time;
        }

        // Neu aufbauen, damit „Meistgespielt“ die neue Reihenfolge zeigt.
        if (changed || filter == "playtime")
        {
            Refresh();
        }
    }

    public sealed record CategoryItem(string Name, int Count, bool IsSelected);

    private const string CategoryPrefix = "cat:";

    private List<CategoryItem> shownCategories = [];

    // Spielzeit dieser Woche und dieses Monats aus YFTimeTracker, für die Seite „Spielzeit“.
    private Dictionary<string, TimeSpan> weekPlaytime = [];
    private Dictionary<string, TimeSpan> monthPlaytime = [];

    private const string AllSources = "Alle Launcher";
    private string sourceFilter = AllSources;
    private bool updatingFilters;

    private string? SelectedCategory => filter.StartsWith(CategoryPrefix, StringComparison.Ordinal) ? filter[CategoryPrefix.Length..] : null;

    private void Refresh()
    {
        // Nach einem Umbau soll der Fokus auf derselben Kachel bleiben (wichtig für Controller und Tastatur).
        if (EntryOf(Keyboard.FocusedElement) is { } focusedEntry && Keyboard.FocusedElement is Button focusedTile && Rows.IsAncestorOf(focusedTile))
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (EntryOf(Keyboard.FocusedElement)?.Id != focusedEntry.Id && !SearchBox.IsKeyboardFocused && !OverlayOpen)
                {
                    FocusTile(focusedEntry);
                }
            });
        }

        var query = SearchBox.Text.Trim();
        var pool = library.Where(entry => ShowHiddenBox.IsChecked == true || !entry.Hidden).ToList();
        foreach (var entry in library)
        {
            entry.IsRunning = runningIds.Contains(entry.Id);
        }

        var categories = pool
            .Where(entry => entry.Category is not null)
            .GroupBy(entry => entry.Category!)
            .OrderBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new CategoryItem(group.Key, group.Count(), group.Key == SelectedCategory))
            .ToList();
        if (SelectedCategory is not null && !categories.Any(category => category.IsSelected))
        {
            // Die gewählte Kategorie ist leer geworden.
            filter = "all";
            HomeNav.IsChecked = true;
        }

        BuildCategoryNav(categories);

        var isHome = filter == "all" && query.Length == 0;
        var sources = pool.Select(entry => entry.SourceName).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).Prepend(AllSources).ToList();
        if (SourceBox.ItemsSource is not List<string> shownSources || !shownSources.SequenceEqual(sources))
        {
            updatingFilters = true;
            SourceBox.ItemsSource = sources;
            SourceBox.SelectedItem = sources.Contains(sourceFilter) ? sourceFilter : AllSources;
            sourceFilter = (string)SourceBox.SelectedItem;
            updatingFilters = false;
        }

        var scored = pool
            .Where(entry => filter switch
            {
                "games" => entry.IsGame,
                "apps" => !entry.IsGame,
                "favorites" => entry.Favorite,
                "recent" => entry.LastLaunched is not null,
                "playtime" => entry.Playtime is not null,
                _ when SelectedCategory is { } category => entry.Category == category,
                _ => true
            })
            // Der Launcher-Filter steht in der Seitenüberschrift; die Startseite hat keine und zeigt immer alles.
            .Where(entry => isHome || sourceFilter == AllSources || entry.SourceName == sourceFilter)
            .Select(entry => (Entry: entry, Score: AppSearch.Score(entry.DisplayName, query)))
            .Where(match => match.Score is not null)
            .OrderBy(match => match.Entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var byName = scored.Select(match => match.Entry).ToList();
        var recent = byName.Where(entry => entry.LastLaunched is not null).OrderByDescending(entry => entry.LastLaunched);
        // OrderBy ist stabil: bei Gleichstand bleibt die alphabetische Reihenfolge.
        IEnumerable<LibraryEntry> sorted = query.Length > 0
            ? scored.OrderByDescending(match => match.Score).Select(match => match.Entry)
            : settings.Sort switch
            {
                "recent" => byName.OrderByDescending(entry => entry.LastLaunched ?? DateTime.MinValue),
                "playtime" => byName.OrderByDescending(entry => entry.Playtime ?? TimeSpan.Zero),
                _ => byName.OrderByDescending(entry => entry.Favorite)
            };
        // Vor den Bereichen, denn das Spiel auf der Startbühne soll nicht direkt darunter noch einmal auftauchen.
        UpdateHero(pool);

        List<object> content = isHome
            // Startseite: in Bereiche gegliedert. „Zuletzt gestartet“ und „Meistgespielt“ bleiben je eine einzige Reihe.
            ?
            [
                .. SectionRows("Läuft gerade", byName.Where(entry => entry.IsRunning && entry != featured).ToList()),
                .. SectionRows("Zuletzt gestartet", recent.Where(entry => entry != featured).Take(tileColumns).ToList(), ""),
                .. SectionRows("Meistgespielt", byName.Where(entry => entry.Playtime is not null).OrderByDescending(entry => entry.Playtime)
                    .Take(tileColumns).ToList(), ""),
                .. SectionRows("Favoriten", byName.Where(entry => entry.Favorite).ToList()),
                .. categories.SelectMany(category => SectionRows(category.Name, byName.Where(entry => entry.Category == category.Name).ToList())),
                // Einträge mit Kategorie stehen schon in ihrem eigenen Bereich.
                .. SectionRows("Spiele", byName.Where(entry => entry.IsGame && entry.Category is null).ToList()),
                .. SectionRows("Programme", byName.Where(entry => !entry.IsGame && entry.Category is null).ToList())
            ]
            : filter switch
            {
                "playtime" when query.Length == 0 =>
                [
                    .. PlaytimeRows("Diese Woche", weekPlaytime),
                    .. PlaytimeRows("Dieser Monat", monthPlaytime),
                    .. PlaytimeRows("Insgesamt", byName.ToDictionary(entry => entry.Id, entry => entry.Playtime!.Value))
                ],
                "recent" when query.Length == 0 => [.. SectionRows("", recent.Take(RecentCount).ToList())],
                _ => [.. SectionRows("", sorted.ToList())]
            };

        // Rangliste eines Zeitraums, daneben seine Summe.
        IEnumerable<object> PlaytimeRows(string title, Dictionary<string, TimeSpan> times)
        {
            var played = byName.Where(entry => times.ContainsKey(entry.Id)).OrderByDescending(entry => times[entry.Id]).ToList();
            if (played.Count == 0)
            {
                return [];
            }

            var total = played.Aggregate(TimeSpan.Zero, (sum, entry) => sum + times[entry.Id]);
            var most = times[played[0].Id];
            return played
                .Select((entry, index) => (object)new PlayRow(entry, index + 1, times[entry.Id], times[entry.Id] / most))
                .Prepend(new HeaderRow(title, LibraryEntry.FormatPlaytime(total)));
        }

        visible = content.SelectMany(row => row switch
        {
            TileRow tiles => tiles.Items,
            PlayRow play => [play.Entry],
            _ => Enumerable.Empty<LibraryEntry>()
        }).ToList();
        if (categories.Count > 0 && query.Length == 0 && filter is not ("favorites" or "recent" or "playtime"))
        {
            content.Insert(0, CategoryNav);
        }

        // Die Startbühne ersetzt auf der Startseite die Überschrift.
        content.Insert(0, isHome && featured is not null ? Hero : PageHeader);
        ShowRows(content);

        PageTitle.Text = query.Length > 0 ? "Suchergebnisse" : filter switch
        {
            "favorites" => "Favoriten",
            "recent" => "Zuletzt gestartet",
            "playtime" => "Spielzeit",
            "games" => "Spiele",
            "apps" => "Programme",
            _ when SelectedCategory is { } category => category,
            _ => "Deine Sammlung"
        };
        PageSubtitle.Text = isHome
            ? $"{pool.Count(entry => entry.IsGame)} Spiele · {pool.Count(entry => !entry.IsGame)} Programme"
            : byName.Count == 1 ? "1 Eintrag" : $"{byName.Count} Einträge";
        FilterPanel.Visibility = isHome ? Visibility.Collapsed : Visibility.Visible;
        // In der Suche und auf „Zuletzt gestartet“ und „Spielzeit“ ergibt sich die Reihenfolge von selbst.
        SortBox.Visibility = query.Length > 0 || filter is "recent" or "playtime" ? Visibility.Collapsed : Visibility.Visible;

        EmptyState.Visibility = visible.Count == 0 && (!isHome || featured is null) && Rows.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        EmptyActions.Visibility = pool.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        (EmptyGlyph.Text, EmptyTitle.Text, EmptyText.Text) = (query.Length > 0, filter) switch
        {
            (true, _) => ("\uE721", "Keine Treffer", $"Nichts passt zu „{query}“."),
            (_, "favorites") => ("\uE734", "Noch keine Favoriten", "Rechtsklick auf eine Kachel und „Zu Favoriten hinzufügen“."),
            (_, "recent") => ("\uE81C", "Noch nichts gestartet", "Alles, was du hier startest, taucht in dieser Liste auf."),
            (_, "playtime") => ("\uE916", "Noch keine Spielzeit", "Die Spielzeit kommt aus YFTimeTracker. Ist er installiert, erscheint sie nach dem ersten Spielen hier."),
            _ when sourceFilter != AllSources && !isHome => ("\uE71C", "Keine Treffer", $"Hier gibt es nichts von {sourceFilter}."),
            _ => ("\uE710", "Noch nichts hier", "Hol dir Programme aus dem Startmenü oder zieh Verknüpfungen einfach ins Fenster.")
        };
    }

    private (string Id, string? Art, string? Logo)? shownHero;

    private void UpdateHero(List<LibraryEntry> pool)
    {
        var games = pool.Where(entry => entry.IsGame).ToList();
        var withArt = games.Where(entry => entry.HeroPath is not null).ToList();
        var daily = withArt.Count > 0 ? withArt : games;
        featured = pool.Where(entry => entry.IsRunning).MaxBy(entry => entry.LastLaunched)
            ?? pool.Where(entry => entry.LastLaunched is not null).MaxBy(entry => entry.LastLaunched)
            ?? pool.FirstOrDefault(entry => entry.Favorite)
            ?? (daily.Count > 0 ? daily[DateTime.Today.DayOfYear % daily.Count] : null);
        if (featured is null)
        {
            Accents.Apply(settings.Accent, null);
            return;
        }

        Hero.DataContext = featured;
        HeroLabel.Text = featured.IsRunning ? "Läuft gerade"
            : featured.LastLaunched is { } launched ? $"Zuletzt gestartet, {Ago(launched)}"
            : featured.Favorite ? "Aus deinen Favoriten" : "Tipp des Tages";
        HeroPlayText.Text = featured.IsGame ? "Spielen" : "Öffnen";
        HeroFavoriteGlyph.Text = featured.Favorite ? "\uE735" : "\uE734";
        HeroFavoriteGlyph.Foreground = (Brush)FindResource(featured.Favorite ? "StarBrush" : "TextBrush");
        HeroFavoriteButton.ToolTip = featured.Favorite ? "Aus Favoriten entfernen" : "Zu Favoriten hinzufügen";
        _ = LoadHeroArtAsync(featured);
    }

    private async Task LoadHeroArtAsync(LibraryEntry entry)
    {
        var hero = (entry.Id, Art: entry.CustomCoverPath ?? entry.HeroPath, Logo: entry.LogoPath);
        if (shownHero == hero)
        {
            return;
        }

        shownHero = hero;
        // Bis die Bilder da sind, steht die Bühne in der Farbe des Symbols; der Name bleibt weg, wenn ein Schriftzug kommt.
        HeroImage.ImageSource = null;
        HeroLogo.Source = null;
        HeroShade.Visibility = hero.Art is null ? Visibility.Collapsed : Visibility.Visible;
        HeroIcon.Visibility = hero.Art is null ? Visibility.Visible : Visibility.Collapsed;
        HeroTitle.Visibility = hero.Logo is null ? Visibility.Visible : Visibility.Collapsed;

        var loadingLogo = ImageCache.LoadAsync(hero.Logo, 800);
        var art = await ImageCache.LoadAsync(hero.Art, 1920);
        var logo = await loadingLogo;
        await entry.EnsureIconAsync();
        if (shownHero != hero)
        {
            // Inzwischen steht etwas anderes auf der Bühne.
            return;
        }

        HeroImage.ImageSource = art;
        HeroLogo.Source = logo;
        HeroLogo.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        HeroTitle.Visibility = logo is null ? Visibility.Visible : Visibility.Collapsed;
        HeroIcon.Visibility = art is null ? Visibility.Visible : Visibility.Collapsed;
        coverColor = art is BitmapSource picture ? LibraryEntry.DominantColor(picture) : entry.IconColor;
        Accents.Apply(settings.Accent, coverColor);
    }

    private Color? coverColor;

    private static string Ago(DateTime time) => (DateTime.Now - time) switch
    {
        { TotalMinutes: < 1 } => "gerade eben",
        { TotalHours: < 1 } span => $"vor {(int)span.TotalMinutes} Min.",
        { TotalDays: < 1 } span => $"vor {(int)span.TotalHours} Std.",
        { TotalDays: < 2 } => "gestern",
        var span => $"vor {(int)span.TotalDays} Tagen"
    };

    private void OnHeroPlayClick(object sender, RoutedEventArgs e)
    {
        if (featured is not null)
        {
            Launch(featured);
        }
    }

    private void OnHeroFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (featured is not null)
        {
            ToggleFavorite(featured);
        }
    }

    private void OnHeroDetailsClick(object sender, RoutedEventArgs e)
    {
        if (featured is not null)
        {
            ShowDetails(featured);
        }
    }

    private void ToggleFavorite(LibraryEntry entry)
    {
        entry.Favorite = !entry.Favorite;
        SaveAndRefresh();
    }

    private void SaveAndRefresh()
    {
        Library.Save(library);
        Refresh();
        // Name, Cover, Favorit usw. melden sich nicht einzeln; das hier erreicht nur Kacheln, die gerade zu sehen sind.
        foreach (var entry in library)
        {
            entry.Notify();
        }

        if (DetailsEntry is { } shown)
        {
            ShowDetailsFavorite(shown);
        }
    }

    /// <param name="quietly">Aus Schnellstarter oder Infobereich: ohne Startsequenz, das Fenster bleibt, wie es ist.</param>
    private async void Launch(LibraryEntry entry, bool quietly = false)
    {
        // Doppelklick oder A-Taste während der Startsequenz: nicht ein zweites Mal starten.
        if (LaunchOverlay.Visibility == Visibility.Visible)
        {
            return;
        }

        try
        {
            Library.Launch(entry.LaunchTarget);
            if (padConnected && !quietly)
            {
                _ = XInput.RumbleAsync(TimeSpan.FromMilliseconds(250));
            }

            entry.LastLaunched = DateTime.Now;
            SaveAndRefresh();
        }
        catch (Exception exception)
        {
            if (quietly)
            {
                BringToFront();
            }

            ShowDialogCard($"„{entry.DisplayName}“ konnte nicht gestartet werden", exception.Message);
            return;
        }

        if (!quietly)
        {
            await PlayLaunchSplashAsync(entry);
            WindowState = WindowState.Minimized;
            LaunchOverlay.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Das Programm startet schon im Hintergrund; so lange überbrückt die Sequenz die Wartezeit.</summary>
    private async Task PlayLaunchSplashAsync(LibraryEntry entry)
    {
        if (!motion)
        {
            return;
        }

        LaunchOverlay.DataContext = entry;
        LaunchOverlay.Visibility = Visibility.Visible;
        FadeIn(LaunchOverlay);
        var zoom = new DoubleAnimation(0.92, 1, TimeSpan.FromMilliseconds(500)) { EasingFunction = (IEasingFunction)FindResource("EaseOut") };
        LaunchScale.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
        LaunchScale.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);
        await Task.Delay(900);
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths.Where(File.Exists))
        {
            var entry = Library.CreateManual(path, isGame: filter == "games");
            entry.Category = SelectedCategory;
            library.Add(entry);
        }

        SaveAndRefresh();
    }

    private void OnActivated(object? sender, EventArgs e)
    {
        if (!OverlayOpen)
        {
            SearchBox.Focus();
        }

        if (StoreHost.Visibility == Visibility.Visible)
        {
            _ = RefreshInstalledAsync();
        }

        _ = UpdateRunningAsync();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        // Suchen auf „Store“ oder „Einstellungen“ führt zurück in die Bibliothek.
        if (Rows.Visibility != Visibility.Visible && SearchBox.Text.Length > 0)
        {
            HomeNav.IsChecked = true;
        }

        Refresh();
        Scroller?.ScrollToTop();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && visible.Count > 0)
        {
            Launch(visible[0]);
        }
        else if (e.Key == Key.Escape)
        {
            SearchBox.Clear();
        }
    }

    private void OnNavChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag })
        {
            return;
        }

        // Store und Einstellungen sind eigene Seiten; die Bibliothek mit ihrem Filter bleibt dahinter stehen.
        // Vor dem Laden (die Startseite wird beim Aufbau angehakt) gibt es diese Bereiche noch nicht.
        if (IsLoaded)
        {
            // Kategorien liegen in der Liste und können gerade außer Sicht sein; dann erreicht sie die Gruppe der Schaltflächen nicht.
            foreach (var other in NavItems().Where(item => item != sender))
            {
                other.IsChecked = false;
            }

            ShowStore(tag == "store");
            SettingsHost.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
            var returning = Rows.Visibility != Visibility.Visible;
            Rows.Visibility = tag is "store" or "settings" ? Visibility.Collapsed : Visibility.Visible;
            if (Rows.Visibility != Visibility.Visible)
            {
                EmptyState.Visibility = Visibility.Collapsed;
                return;
            }

            if (returning && tag == filter)
            {
                Refresh();
            }
        }

        // Beim Neuaufbau der Kategorieliste wird der gewählte Eintrag erneut angehakt; dann nichts tun.
        if (tag == filter)
        {
            return;
        }

        filter = tag;
        if (IsLoaded)
        {
            Refresh();
            ShowPage();
        }
    }

    /// <summary>
    /// Direkt als Schaltflächen aufgebaut statt über ein ItemsControl, weil dessen Elemente für die
    /// Sprachausgabe sonst leer erscheinen.
    /// </summary>
    private void BuildCategoryNav(List<CategoryItem> categories)
    {
        // Sonst spielt der gewählte Eintrag bei jedem Refresh (etwa jedem Tastendruck in der Suche) seine Animation neu ab.
        if (categories.SequenceEqual(shownCategories))
        {
            return;
        }

        shownCategories = categories;
        CategoryNav.Children.Clear();
        foreach (var category in categories)
        {
            var rename = new MenuItem { Header = "Umbenennen …" };
            rename.Click += (_, _) => RenameCategory(category);
            var dissolve = new MenuItem { Header = "Kategorie auflösen" };
            dissolve.Click += (_, _) => DissolveCategory(category);
            var button = new RadioButton
            {
                Style = (Style)FindResource("Chip"),
                GroupName = "Nav",
                Tag = CategoryPrefix + category.Name,
                Content = $"{category.Name}  {category.Count}",
                ContextMenu = new ContextMenu { Items = { rename, dissolve } }
            };
            System.Windows.Automation.AutomationProperties.SetName(button, category.Name);
            button.IsChecked = category.IsSelected;
            button.Checked += OnNavChecked;
            CategoryNav.Children.Add(button);
        }
    }

    private void RenameCategory(CategoryItem category)
    {
        if (Prompt("Kategorie umbenennen", category.Name) is not { Length: > 0 } name || name == category.Name)
        {
            return;
        }

        foreach (var entry in library.Where(entry => entry.Category == category.Name))
        {
            entry.Category = name;
        }

        if (SelectedCategory == category.Name)
        {
            filter = CategoryPrefix + name;
        }

        SaveAndRefresh();
    }

    private void DissolveCategory(CategoryItem category)
    {
        foreach (var entry in library.Where(entry => entry.Category == category.Name))
        {
            entry.Category = null;
        }

        SaveAndRefresh();
    }

    private async void OnRescanClick(object sender, RoutedEventArgs e) => await RescanAsync();

    private void OnTileClick(object sender, RoutedEventArgs e) => Launch(EntryOf(sender)!);

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SortBox.SelectedItem is ComboBoxItem { Tag: string sort } && sort != settings.Sort)
        {
            settings.Sort = sort;
            settings.Save();
            Refresh();
        }
    }

    private void OnSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingFilters && SourceBox.SelectedItem is string source)
        {
            sourceFilter = source;
            Refresh();
        }
    }

    /// <summary>„Was spiel ich?“: schlägt ein zufälliges sichtbares Spiel vor.</summary>
    private void OnRandomClick(object sender, RoutedEventArgs e)
    {
        var games = library.Where(entry => entry.IsGame && !entry.Hidden).ToList();
        if (games.Count == 0)
        {
            ShowDialogCard("Keine Spiele gefunden", "Sobald installierte Spiele erkannt sind, schlägt dieser Knopf eins vor.");
            return;
        }

        var pick = games[Random.Shared.Next(games.Count)];
        if (ShowDialogCard($"Wie wär's mit „{pick.DisplayName}“?", pick.Subtitle, "Spielen", "Nein danke"))
        {
            Launch(pick);
        }
    }

    private void OnExportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Bibliothek sichern",
            FileName = $"YFAppCenter-Sicherung-{DateTime.Now:yyyy-MM-dd}.zip",
            Filter = "Sicherung|*.zip"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            Library.Save(library);
            Library.Export(dialog.FileName);
            ShowDialogCard("Bibliothek gesichert", $"Favoriten, Kategorien, eigene Einträge und Cover stehen in {dialog.FileName}.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowDialogCard("Sichern fehlgeschlagen", exception.Message);
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Bibliothek wiederherstellen", Filter = "Sicherung|*.zip" };
        if (dialog.ShowDialog(this) != true
            || !ShowDialogCard("Bibliothek wiederherstellen?",
                "Favoriten, Kategorien, eigene Einträge und Cover werden durch die Sicherung ersetzt. Danach sucht die App die installierten Spiele neu.",
                "Wiederherstellen", "Abbrechen"))
        {
            return;
        }

        try
        {
            Library.Import(dialog.FileName);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ShowDialogCard("Wiederherstellen fehlgeschlagen", exception.Message);
            return;
        }

        library = Library.Load();
        await RescanAsync();
    }

    private void OnAddMenuClick(object sender, RoutedEventArgs e)
    {
        AddButton.ContextMenu.PlacementTarget = AddButton;
        AddButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        AddButton.ContextMenu.VerticalOffset = 6;
        AddButton.ContextMenu.IsOpen = true;
    }

    private void OnAddClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Programm oder Verknüpfung hinzufügen",
            Filter = "Programme und Verknüpfungen|*.exe;*.lnk;*.url;*.bat;*.cmd|Alle Dateien|*.*",
            Multiselect = true,
            // Sonst liefert der Dialog statt der Verknüpfung deren Ziel und Startparameter gehen verloren.
            DereferenceLinks = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        };
        if (dialog.ShowDialog(this) == true)
        {
            AddFiles(dialog.FileNames);
        }
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            DropOverlay.Visibility = Visibility.Visible;
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDragLeave(object sender, DragEventArgs e)
    {
        // DragLeave feuert auch beim Wechsel zwischen Kindelementen; nur beim Verlassen des Fensters ausblenden.
        var position = e.GetPosition(this);
        if (position.X <= 0 || position.Y <= 0 || position.X >= ActualWidth || position.Y >= ActualHeight)
        {
            DropOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            AddFiles(paths);
        }
    }
}
