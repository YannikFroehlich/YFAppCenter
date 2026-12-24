using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace YFAppCenter;

/// <summary>
/// Scrollen mit der mittleren Maustaste wie im Browser: kurz klicken und die Maus bewegen oder gedrückt halten und ziehen.
/// Je weiter die Maus vom Startpunkt weg ist, desto schneller. Der Store ist eine Webseite und bringt das selbst mit.
/// </summary>
public partial class MainWindow
{
    private const double AutoScrollDeadZone = 12;

    private ScrollViewer? autoScroller;
    private Point autoScrollOrigin;
    private double autoScrollPosition;
    private TimeSpan? autoScrollFrame;

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (autoScroller is not null)
        {
            // Jeder weitere Klick beendet nur das Scrollen und startet nicht versehentlich eine App.
            StopAutoScroll();
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.Middle && ScrollableAt(e.OriginalSource) is { } scroller)
        {
            StartAutoScroll(scroller, e.GetPosition(this));
            e.Handled = true;
        }
    }

    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        // Gezogen: Loslassen beendet. Nur geklickt: weiter scrollen bis zum nächsten Klick.
        if (e.ChangedButton == MouseButton.Middle && autoScroller is not null && AutoScrollSpeed(e.GetPosition(this).Y - autoScrollOrigin.Y) != 0)
        {
            StopAutoScroll();
            e.Handled = true;
        }
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        StopAutoScroll();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        // Etwa beim Wechsel in ein anderes Fenster.
        if (!IsMouseCaptured)
        {
            StopAutoScroll();
        }
    }

    /// <summary>Der innerste Bereich unter der Maus, in dem es etwas zu scrollen gibt; aufgeklappte Listen und Menüs zählen nicht.</summary>
    private ScrollViewer? ScrollableAt(object source)
    {
        // Text kann aus Teilen bestehen, die selbst nicht im sichtbaren Baum stehen.
        while (source is FrameworkContentElement content)
        {
            source = content.Parent;
        }

        var scroller = source is Visual visual ? FindAncestor<ScrollViewer>(visual) : null;
        while (scroller is { ScrollableHeight: 0 })
        {
            scroller = VisualTreeHelper.GetParent(scroller) is { } parent ? FindAncestor<ScrollViewer>(parent) : null;
        }

        return scroller?.IsDescendantOf(this) == true ? scroller : null;
    }

    private void StartAutoScroll(ScrollViewer scroller, Point origin)
    {
        if (!CaptureMouse())
        {
            return;
        }

        StopScrolling();
        (autoScroller, autoScrollOrigin, autoScrollPosition, autoScrollFrame) = (scroller, origin, scroller.VerticalOffset, null);
        AutoScrollMark.Margin = new Thickness(origin.X - AutoScrollMark.Width / 2, origin.Y - AutoScrollMark.Height / 2, 0, 0);
        AutoScrollMark.Visibility = Visibility.Visible;
        Mouse.OverrideCursor = Cursors.ScrollNS;
        CompositionTarget.Rendering += OnAutoScrollFrame;
    }

    private void StopAutoScroll()
    {
        if (autoScroller is null)
        {
            return;
        }

        // Zuerst leeren: das Freigeben der Maus ruft diese Methode noch einmal auf.
        autoScroller = null;
        CompositionTarget.Rendering -= OnAutoScrollFrame;
        AutoScrollMark.Visibility = Visibility.Collapsed;
        Mouse.OverrideCursor = null;
        ReleaseMouseCapture();
    }

    private void OnAutoScrollFrame(object? sender, EventArgs e)
    {
        var now = ((RenderingEventArgs)e).RenderingTime;
        if (now == autoScrollFrame || autoScroller is not { } scroller)
        {
            return;
        }

        var elapsed = autoScrollFrame is { } last ? (now - last).TotalSeconds : 0;
        autoScrollFrame = now;
        var speed = AutoScrollSpeed(Mouse.GetPosition(this).Y - autoScrollOrigin.Y);
        Mouse.OverrideCursor = speed < 0 ? Cursors.ScrollN : speed > 0 ? Cursors.ScrollS : Cursors.ScrollNS;
        if (speed != 0)
        {
            autoScrollPosition = Math.Clamp(autoScrollPosition + speed * elapsed, 0, scroller.ScrollableHeight);
            scroller.ScrollToVerticalOffset(Math.Round(autoScrollPosition));
        }
    }

    /// <summary>Tempo in Pixeln pro Sekunde: nah am Startpunkt fein, weiter weg überproportional schneller.</summary>
    internal static double AutoScrollSpeed(double distance) =>
        Math.Sign(distance) * Math.Pow(Math.Max(0, Math.Abs(distance) - AutoScrollDeadZone), 1.35) * 3;
}
