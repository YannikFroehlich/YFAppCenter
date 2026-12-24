using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace YFAppCenter;

/// <summary>„Aus dem Startmenü hinzufügen“: alle Verknüpfungen des Startmenüs zum Ankreuzen.</summary>
public partial class MainWindow
{
    /// <param name="pickedChanged">Kommt vom Wert statt vom Klick: Controller und Sprachausgabe schalten ohne Click-Ereignis um.</param>
    public sealed class PickItem(LibraryEntry entry, Action pickedChanged)
    {
        public LibraryEntry Entry { get; } = entry;

        public bool Picked
        {
            get;
            set
            {
                field = value;
                pickedChanged();
            }
        }
    }

    private List<PickItem> pickItems = [];

    private async void OnPickerOpenClick(object sender, RoutedEventArgs e)
    {
        pickItems = [];
        PickerSearch.Text = "";
        ShowPicks();
        PickerEmpty.Text = "Startmenü wird gelesen …";
        PickerHost.Visibility = Visibility.Visible;
        FadeIn(PickerHost);
        PickerSearch.Focus();
        var known = library.SelectMany(entry => new[] { entry.Name, entry.DisplayName }).ToList();
        var found = await Task.Run(() => StartMenu.Find(known));
        pickItems = found.Select(path => new PickItem(new LibraryEntry
        {
            Id = path, Name = Path.GetFileNameWithoutExtension(path), Target = path, IconPath = path
        }, ShowPickCount)).ToList();
        ShowPicks();
    }

    private void ShowPicks()
    {
        var shown = pickItems.Where(item => AppSearch.Score(item.Entry.Name, PickerSearch.Text) is not null).ToList();
        PickerList.ItemsSource = shown;
        PickerEmpty.Text = shown.Count > 0 ? "" : PickerSearch.Text.Length > 0 ? "Nichts gefunden" : "Alles aus dem Startmenü ist schon da";
        ShowPickCount();
    }

    private void ShowPickCount()
    {
        var count = pickItems.Count(item => item.Picked);
        PickerConfirm.IsEnabled = count > 0;
        PickerConfirm.Content = count switch { 0 => "Hinzufügen", 1 => "1 Programm hinzufügen", _ => $"{count} Programme hinzufügen" };
    }

    private void OnPickerSearchChanged(object sender, TextChangedEventArgs e) => ShowPicks();

    private void ClosePicker() => PickerHost.Visibility = Visibility.Collapsed;

    private void OnPickerCancelClick(object sender, RoutedEventArgs e) => ClosePicker();

    private void OnPickerConfirmClick(object sender, RoutedEventArgs e)
    {
        ClosePicker();
        AddFiles(pickItems.Where(item => item.Picked).Select(item => item.Entry.Target));
    }
}

public static class StartMenu
{
    private static readonly string[] Clutter = ["uninstall", "deinstall", "readme", "release notes", "documentation", "website", "handbuch", "manual"];

    /// <summary>Verknüpfungen aus dem Startmenü (alle Benutzer und eigenes), ohne Beiwerk und ohne schon bekannte Namen.</summary>
    // ponytail: Store-Apps ohne Verknüpfung (Rechner, Fotos …) fehlen hier; dafür müsste man shell:AppsFolder auslesen.
    public static List<string> Find(IEnumerable<string> known) => Find(
        [Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs)], known);

    internal static List<string> Find(IEnumerable<string> folders, IEnumerable<string> known)
    {
        var seen = known.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        return folders
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            .Where(path => !Clutter.Any(word => Path.GetFileName(path).Contains(word, StringComparison.OrdinalIgnoreCase)))
            .Where(path => seen.Add(Path.GetFileNameWithoutExtension(path)))
            .OrderBy(path => Path.GetFileNameWithoutExtension(path), StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}
