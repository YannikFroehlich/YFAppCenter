using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace YFAppCenter;

/// <summary>Überschrift eines Bereichs, daneben klein die Anzahl oder Gesamtzeit.</summary>
public sealed record HeaderRow(string Title, string Detail)
{
    // Name für Bedienungshilfen wie die Sprachausgabe.
    public override string ToString() => Title;
}

/// <summary>Eine Zeile Kacheln, bei <paramref name="Compact"/> als flache Karten.</summary>
public sealed record TileRow(IReadOnlyList<LibraryEntry> Items, bool Compact)
{
    // Listen vergleichen sonst nur ihre Adresse; dann gälte jede Zeile bei jeder Aktualisierung als neu.
    public bool Equals(TileRow? other) => other is not null && Compact == other.Compact && Items.SequenceEqual(other.Items);

    public override int GetHashCode() => HashCode.Combine(Compact, Items.Count, Items[0].Id);

    public override string ToString() => string.Join(", ", Items);
}

/// <summary>Ein Platz in der Rangliste der Spielzeit.</summary>
public sealed record PlayRow(LibraryEntry Entry, int Rank, TimeSpan Time, double Fraction)
{
    public string TimeText => LibraryEntry.FormatPlaytime(Time);

    public override string ToString() => $"{Rank}. {Entry}, {TimeText}";
}

/// <summary>Die Bibliothek als eine virtualisierte Liste: gezeichnet werden nur Zeilen, die gerade zu sehen sind.</summary>
public partial class MainWindow
{
    // Muss zum rechten Rand im EntryButton-Stil und zu den Seitenrändern der Zeilen in MainWindow.xaml passen.
    private const double TileGap = 18;
    private const double SideMargins = 60;
    private const double ScrollBarWidth = 12;
    private const double CardMinWidth = 230;
    private static readonly double[] TileMinWidths = [160, 210, 290];

    private readonly ObservableCollection<object> rows = [];
    private int tileColumns = 4;
    private int cardColumns = 4;
    private double rowsWidth;

    private void SetUpRows()
    {
        // Als eigene Elemente der Liste scrollen sie mit, bleiben aber über ihre Namen erreichbar.
        RowParts.Children.Clear();
        Rows.ItemsSource = rows;
    }

    private ScrollViewer? Scroller => Rows.Template.FindName("Scroller", Rows) as ScrollViewer;

    private IEnumerable<object> SectionRows(string title, IReadOnlyList<LibraryEntry> items, string? detail = null)
    {
        if (items.Count == 0)
        {
            yield break;
        }

        if (title.Length > 0)
        {
            yield return new HeaderRow(title, detail ?? items.Count.ToString());
        }

        var compact = items.All(entry => entry is { IsGame: false, TileArtPath: null });
        foreach (var chunk in items.Chunk(compact ? cardColumns : tileColumns))
        {
            yield return new TileRow(chunk, compact);
        }
    }

    /// <summary>Tauscht nur die Zeilen aus, die sich geändert haben; der Rest behält Position, Fokus und fertige Bilder.</summary>
    private void ShowRows(IReadOnlyList<object> next)
    {
        var start = 0;
        while (start < rows.Count && start < next.Count && rows[start].Equals(next[start]))
        {
            start++;
        }

        var tail = 0;
        while (tail < rows.Count - start && tail < next.Count - start && rows[^(tail + 1)].Equals(next[^(tail + 1)]))
        {
            tail++;
        }

        for (var index = rows.Count - tail - 1; index >= start; index--)
        {
            rows.RemoveAt(index);
        }

        for (var index = start; index < next.Count - tail; index++)
        {
            rows.Insert(index, next[index]);
        }
    }

    private void OnRowsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        Hero.Height = Math.Clamp(e.NewSize.Height * 0.52, 300, 620);
        if (e.WidthChanged)
        {
            rowsWidth = e.NewSize.Width;
            FitColumns();
        }
    }

    /// <summary>So viele Spalten wie mit Mindestbreite passen, Rest auf die Kacheln verteilt: jede Zeile schließt bündig ab.</summary>
    private void FitColumns()
    {
        if (rowsWidth == 0)
        {
            return;
        }

        var available = Math.Max(CardMinWidth, rowsWidth - SideMargins - ScrollBarWidth) + TileGap;
        var (tiles, tileWidth) = Fit(TileMinWidths[settings.TileSize]);
        var (cards, cardWidth) = Fit(CardMinWidth);
        Resources["TileWidth"] = tileWidth;
        Resources["TileArtHeight"] = Math.Round(tileWidth * 9 / 16);
        Resources["CardWidth"] = cardWidth;
        if ((tiles, cards) != (tileColumns, cardColumns))
        {
            (tileColumns, cardColumns) = (tiles, cards);
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, Refresh);
        }

        (int Columns, double Width) Fit(double minWidth)
        {
            var columns = Math.Max(1, (int)(available / (minWidth + TileGap)));
            return (columns, Math.Floor(available / columns - TileGap));
        }
    }

    private void SetTileSize(int size)
    {
        size = Math.Clamp(size, 0, TileMinWidths.Length - 1);
        if (size == settings.TileSize)
        {
            return;
        }

        settings.TileSize = size;
        settings.Save();
        ((RadioButton)TileSizePanel.Children[size]).IsChecked = true;
        FitColumns();
    }

    // Weiches Scrollen: das Mausrad setzt ein Ziel, jedes Bild rückt ein Stück näher. Angekommen, meldet es sich wieder ab.
    private double scrollPosition;
    private double scrollTarget;
    private TimeSpan? scrollFrame;
    private bool scrolling;

    private void OnRowsMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Das Mausrad über einer offenen Auswahlliste kommt hier ebenfalls vorbei, gehört aber der Liste.
        if (SourceBox.IsDropDownOpen || SortBox.IsDropDownOpen || Scroller is not { } scroller)
        {
            return;
        }

        e.Handled = true;
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            SetTileSize(settings.TileSize + Math.Sign(e.Delta));
            return;
        }

        if (!scrolling)
        {
            scrollPosition = scrollTarget = scroller.VerticalOffset;
        }

        scrollTarget = Math.Clamp(scrollTarget - e.Delta * 0.9, 0, scroller.ScrollableHeight);
        if (!motion)
        {
            scroller.ScrollToVerticalOffset(scrollTarget);
        }
        else if (!scrolling)
        {
            (scrolling, scrollFrame) = (true, null);
            CompositionTarget.Rendering += OnScrollFrame;
        }
    }

    private void OnScrollFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        // WPF meldet dasselbe Bild mehrmals, weil jedes Scrollen einen weiteren Durchlauf auslöst; einmal rücken genügt.
        if (now == scrollFrame)
        {
            return;
        }

        var elapsed = scrollFrame is { } last ? (now - last).TotalSeconds : 1 / 60.0;
        scrollFrame = now;
        scrollPosition += (scrollTarget - scrollPosition) * (1 - Math.Exp(-elapsed * 16));
        if (Math.Abs(scrollTarget - scrollPosition) < 0.5)
        {
            scrollPosition = scrollTarget;
            StopScrolling();
        }

        Scroller?.ScrollToVerticalOffset(Math.Round(scrollPosition));
    }

    private void StopScrolling()
    {
        scrolling = false;
        CompositionTarget.Rendering -= OnScrollFrame;
    }

    /// <summary>Neue Seite oben beginnen und kurz einblenden.</summary>
    private void ShowPage()
    {
        StopScrolling();
        Scroller?.ScrollToTop();
        FadeIn(Rows, RowsShift, TranslateTransform.YProperty, 12);
    }

    private void FadeIn(UIElement element, TranslateTransform? shift = null, DependencyProperty? axis = null, double from = 0)
    {
        if (!motion)
        {
            return;
        }

        element.BeginAnimation(OpacityProperty, Ease(0, 1));
        shift?.BeginAnimation(axis!, Ease(from, 0));

        DoubleAnimation Ease(double start, double end) => new(start, end, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = (IEasingFunction)FindResource("EaseOut"), FillBehavior = FillBehavior.Stop
        };
    }

    private static LibraryEntry? EntryOf(object? element) => (element as Button)?.Tag as LibraryEntry;

    /// <summary>Setzt den Fokus auf die Kachel eines Eintrags und scrollt sie dafür in Sicht.</summary>
    private void FocusTile(LibraryEntry? entry)
    {
        if (entry is null || FindDescendants<VirtualizingStackPanel>(Rows).FirstOrDefault() is not { } panel)
        {
            return;
        }

        // Steht die Kachel schon da (auch in einem anderen Bereich weiter unten), nicht erst nach oben springen.
        if (FindTile() is not { } tile)
        {
            var index = rows.ToList().FindIndex(row => row is TileRow tiles && tiles.Items.Any(IsSame) || row is PlayRow play && IsSame(play.Entry));
            if (index < 0)
            {
                return;
            }

            panel.BringIndexIntoViewPublic(index);
            UpdateLayout();
            tile = FindTile();
        }

        tile?.Focus();

        bool IsSame(LibraryEntry other) => other.Id == entry.Id;
        Button? FindTile() => FindDescendants<Button>(Rows).FirstOrDefault(button => EntryOf(button) is { } shown && IsSame(shown));
    }
}
