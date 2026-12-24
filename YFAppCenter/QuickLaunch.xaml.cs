using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace YFAppCenter;

/// <summary>Kleines Suchfenster über allen Programmen. Entsteht beim ersten Aufruf und bleibt danach versteckt bereit.</summary>
public partial class QuickLaunch : Window
{
    private const int ResultCount = 6;
    private readonly Func<IEnumerable<LibraryEntry>> library;
    private readonly Action<LibraryEntry> launch;

    public QuickLaunch(Func<IEnumerable<LibraryEntry>> library, Action<LibraryEntry> launch)
    {
        InitializeComponent();
        (this.library, this.launch) = (library, launch);
        Deactivated += (_, _) => Hide();
        // Alt+F4 soll es nur verstecken; ein geschlossenes Fenster ließe sich nicht wieder zeigen.
        Closing += (_, e) =>
        {
            e.Cancel = true;
            Hide();
        };
    }

    public void Toggle()
    {
        if (IsVisible)
        {
            Hide();
            return;
        }

        Query.Text = "";
        ShowResults();
        // ponytail: immer auf dem Hauptbildschirm; für den Bildschirm mit der Maus bräuchte es Umrechnung je Skalierung.
        var area = SystemParameters.WorkArea;
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + area.Height * 0.22;
        Show();
        Activate();
        Query.Focus();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowFrame.Style(new WindowInteropHelper(this).Handle);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        switch (e.Key)
        {
            case Key.Escape:
                Hide();
                break;
            case Key.Enter:
                LaunchSelected();
                break;
            case Key.Down when Results.Items.Count > 0:
                Results.SelectedIndex = (Results.SelectedIndex + 1) % Results.Items.Count;
                break;
            case Key.Up when Results.Items.Count > 0:
                Results.SelectedIndex = (Results.SelectedIndex + Results.Items.Count - 1) % Results.Items.Count;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e) => ShowResults();

    /// <summary>Ohne Eingabe die zuletzt gestarteten Apps, sonst die besten Treffer; bei Gleichstand gewinnt das zuletzt Gestartete.</summary>
    private void ShowResults()
    {
        Results.ItemsSource = library()
            .Select(entry => (Entry: entry, Score: AppSearch.Score(entry.DisplayName, Query.Text)))
            .Where(match => match.Score is not null)
            .OrderByDescending(match => match.Score)
            .ThenByDescending(match => match.Entry.LastLaunched ?? DateTime.MinValue)
            .ThenBy(match => match.Entry.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Take(ResultCount)
            .Select(match => match.Entry)
            .ToList();
        Results.SelectedIndex = 0;
    }

    private void OnResultClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Results, (DependencyObject)e.OriginalSource) is ListBoxItem item)
        {
            item.IsSelected = true;
            LaunchSelected();
        }
    }

    private void LaunchSelected()
    {
        if (Results.SelectedItem is LibraryEntry entry)
        {
            Hide();
            launch(entry);
        }
    }
}

/// <summary>Fensterrahmen von Windows passend zum dunklen Design: dunkler Rand, runde Ecken.</summary>
internal static class WindowFrame
{
    private const int UseImmersiveDarkMode = 20;
    private const int CornerPreference = 33;
    private const int BorderColor = 34;

    public static void Style(IntPtr window)
    {
        Set(UseImmersiveDarkMode, 1);
        Set(CornerPreference, 2);
        // 0x00BBGGRR, entspricht LineBrush (#2B2F39).
        Set(BorderColor, 0x00392F2B);

        // Ältere Windows-Versionen kennen einzelne Werte nicht; dann bleibt deren Standard.
        void Set(int attribute, int value) => _ = DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
