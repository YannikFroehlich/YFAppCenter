using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace YFAppCenter;

/// <summary>Details einer App im Panel rechts: Spielzeit, Speicherplatz, Ablageort.</summary>
public partial class MainWindow
{
    private const int DetailDays = 14;
    private CancellationTokenSource? detailsLoading;

    private LibraryEntry? DetailsEntry => DetailsHost.DataContext as LibraryEntry;

    private async void ShowDetails(LibraryEntry entry)
    {
        detailsLoading?.Cancel();
        using var loading = new CancellationTokenSource();
        detailsLoading = loading;
        var opening = DetailsHost.Visibility != Visibility.Visible;
        DetailsHost.DataContext = entry;
        FillDetails(entry);
        DetailsHost.Visibility = Visibility.Visible;
        if (opening)
        {
            FadeIn(DetailsHost, DetailsShift, TranslateTransform.XProperty, 40);
            DetailsPlayButton.Focus();
        }

        try
        {
            if (entry.Playtime is not null)
            {
                var days = await Task.Run(() => PlaytimeReader.ReadDays(PlaytimeReader.DatabasePath, entry.Id, DateTimeOffset.Now, DetailDays), loading.Token);
                ShowDays(days);
            }

            if (entry.InstallDirectory is { } directory)
            {
                DetailsSize.Text = "Wird berechnet …";
                var size = await Task.Run(() => FolderSize(directory, loading.Token), loading.Token);
                DetailsSize.Text = size >= 1L << 30 ? $"{size / (double)(1L << 30):0.0} GB" : $"{size / (1 << 20)} MB";
            }
        }
        catch (OperationCanceledException)
        {
            // Panel geschlossen oder andere App geöffnet.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (!loading.IsCancellationRequested)
            {
                DetailsSize.Text = "Unbekannt";
            }
        }
        finally
        {
            if (detailsLoading == loading)
            {
                detailsLoading = null;
            }
        }
    }

    private void FillDetails(LibraryEntry entry)
    {
        DetailsPlaytime.Visibility = entry.Playtime is null ? Visibility.Collapsed : Visibility.Visible;
        DetailsWeek.Text = LibraryEntry.FormatPlaytime(weekPlaytime.GetValueOrDefault(entry.Id));
        DetailsMonth.Text = LibraryEntry.FormatPlaytime(monthPlaytime.GetValueOrDefault(entry.Id));
        DetailsTotal.Text = LibraryEntry.FormatPlaytime(entry.Playtime ?? TimeSpan.Zero);
        DetailsDays.Children.Clear();
        DetailsLast.Text = entry.LastLaunched is { } launched ? $"{launched:dd.MM.yyyy, HH:mm} Uhr" : "Noch nie von hier aus";
        DetailsSizePanel.Visibility = entry.InstallDirectory is null ? Visibility.Collapsed : Visibility.Visible;
        DetailsPath.Text = entry.InstallDirectory ?? entry.IconSource ?? entry.LaunchTarget;
        DetailsPlayButton.Content = entry.IsGame ? "Spielen" : "Öffnen";
        ShowDetailsFavorite(entry);
    }

    private void ShowDetailsFavorite(LibraryEntry entry)
    {
        DetailsFavoriteGlyph.Text = entry.Favorite ? "\uE735" : "\uE734";
        DetailsFavoriteGlyph.Foreground = (Brush)FindResource(entry.Favorite ? "StarBrush" : "TextBrush");
    }

    private void ShowDays(TimeSpan[] days)
    {
        var most = Math.Max(1, days.Max(day => day.TotalMinutes));
        for (var index = 0; index < days.Length; index++)
        {
            var bar = new Border
            {
                Height = Math.Max(3, 72 * days[index].TotalMinutes / most),
                Margin = new Thickness(0, 0, 4, 0),
                CornerRadius = new CornerRadius(3),
                VerticalAlignment = VerticalAlignment.Bottom,
                ToolTip = $"{DateTime.Today.AddDays(index - days.Length + 1):ddd, dd.MM.}: {LibraryEntry.FormatPlaytime(days[index])}"
            };
            bar.SetResourceReference(Border.BackgroundProperty, days[index] > TimeSpan.Zero ? "AccentBrush" : "HoverBrush");
            DetailsDays.Children.Add(bar);
        }
    }

    private static long FolderSize(string directory, CancellationToken cancel)
    {
        var size = 0L;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            cancel.ThrowIfCancellationRequested();
            size += file.Length;
        }

        return size;
    }

    private void CloseDetails()
    {
        detailsLoading?.Cancel();
        var entry = DetailsEntry;
        DetailsHost.Visibility = Visibility.Collapsed;
        DetailsHost.DataContext = null;
        FocusTile(entry);
    }

    private void OnDetailsCloseClick(object sender, RoutedEventArgs e) => CloseDetails();

    private void OnDetailsScrimClick(object sender, MouseButtonEventArgs e) => CloseDetails();

    private void OnDetailsPlayClick(object sender, RoutedEventArgs e)
    {
        var entry = DetailsEntry!;
        CloseDetails();
        Launch(entry);
    }

    private void OnDetailsFavoriteClick(object sender, RoutedEventArgs e) => ToggleFavorite(DetailsEntry!);

    private void OnDetailsMenuClick(object sender, RoutedEventArgs e) => OpenTileMenu(DetailsMenuButton);
}
