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

public partial class MainWindow
{
    // Minimiert verschwindet das Fenster aus der Taskleiste und bleibt über das Tray-Symbol erreichbar.
    private readonly System.Windows.Forms.NotifyIcon tray = new() { Text = "YF AppCenter" };
    private readonly System.Windows.Forms.ToolStripMenuItem trayUpdateItem = new() { Available = false };
    private readonly System.Windows.Forms.ToolStripMenuItem trayStoreItem = new() { Available = false };
    private Action? trayNoticeClicked;

    private void SetUpTray()
    {
        using (var icon = Application.GetResourceStream(new Uri("pack://application:,,,/AppCenter.ico")).Stream)
        {
            tray.Icon = new System.Drawing.Icon(icon, System.Windows.Forms.SystemInformation.SmallIconSize);
        }

        trayUpdateItem.Click += (_, _) => AppUpdater.ApplyAndRestart();
        trayStoreItem.Click += (_, _) => OpenStore();
        tray.BalloonTipClicked += (_, _) => trayNoticeClicked?.Invoke();
        var menu = new System.Windows.Forms.ContextMenuStrip
        {
            Renderer = new System.Windows.Forms.ToolStripProfessionalRenderer(new TrayColors()) { RoundedEdges = false },
            ShowImageMargin = false,
            ForeColor = System.Drawing.Color.FromArgb(0xF3, 0xF4, 0xF6)
        };
        menu.Opening += (_, e) =>
        {
            e.Cancel = false;
            menu.Items.Clear();
            foreach (var entry in library.Where(entry => entry is { LastLaunched: not null, Hidden: false }).OrderByDescending(entry => entry.LastLaunched).Take(5))
            {
                menu.Items.Add(entry.DisplayName.Replace("&", "&&"), null, (_, _) => Launch(entry, quietly: true));
            }

            if (menu.Items.Count > 0)
            {
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            }

            menu.Items.Add(trayUpdateItem);
            menu.Items.Add(trayStoreItem);
            menu.Items.Add("Öffnen", null, (_, _) => BringToFront());
            menu.Items.Add("Beenden", null, (_, _) => Close());
            foreach (System.Windows.Forms.ToolStripItem item in menu.Items)
            {
                item.ForeColor = menu.ForeColor;
            }
        };
        tray.ContextMenuStrip = menu;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left)
            {
                BringToFront();
            }
        };
        tray.Visible = true;
        // Sonst bleibt das Symbol nach dem Beenden stehen, bis die Maus darüberfährt.
        Closed += (_, _) => tray.Dispose();
    }

    /// <summary>Windows-Benachrichtigung; ein Klick darauf führt <paramref name="clicked"/> der zuletzt gezeigten aus.</summary>
    private void ShowTrayNotice(string title, string text, Action clicked)
    {
        trayNoticeClicked = clicked;
        tray.ShowBalloonTip(10000, title, text, System.Windows.Forms.ToolTipIcon.Info);
    }

    /// <summary>Farben des Menüs im Infobereich, wie im Fenster.</summary>
    private sealed class TrayColors : System.Windows.Forms.ProfessionalColorTable
    {
        private static readonly System.Drawing.Color Raised = System.Drawing.Color.FromArgb(0x1D, 0x20, 0x26);
        private static readonly System.Drawing.Color Hover = System.Drawing.Color.FromArgb(0x28, 0x2C, 0x35);
        private static readonly System.Drawing.Color Line = System.Drawing.Color.FromArgb(0x2B, 0x2F, 0x39);

        public override System.Drawing.Color ToolStripDropDownBackground => Raised;
        public override System.Drawing.Color MenuBorder => Line;
        public override System.Drawing.Color MenuItemBorder => Hover;
        public override System.Drawing.Color MenuItemSelected => Hover;
        public override System.Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override System.Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override System.Drawing.Color SeparatorDark => Line;
        public override System.Drawing.Color SeparatorLight => Raised;
    }

    private const int QuickLaunchHotkey = 1;
    private const int HotkeyMessage = 0x0312;
    private QuickLaunch? quickLaunch;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        WindowFrame.Style(hwnd);
        HwndSource.FromHwnd(hwnd).AddHook((IntPtr _, int message, IntPtr id, IntPtr _, ref bool handled) =>
        {
            if (message == HotkeyMessage && id == QuickLaunchHotkey)
            {
                handled = true;
                quickLaunch ??= new QuickLaunch(() => library.Where(entry => !entry.Hidden), entry => Launch(entry, quietly: true));
                quickLaunch.Toggle();
            }

            return IntPtr.Zero;
        });
        ApplyHotkey();
        Closed += (_, _) => UnregisterHotKey(hwnd, QuickLaunchHotkey);
    }

    /// <summary>Meldet Strg+Alt+Y bei Windows an oder ab. AltGr+Y ist auf deutschen Tastaturen unbelegt, das Kürzel stört also beim Tippen nicht.</summary>
    private void ApplyHotkey()
    {
        const uint alt = 1, control = 2, noRepeat = 0x4000;
        var hwnd = new WindowInteropHelper(this).Handle;
        UnregisterHotKey(hwnd, QuickLaunchHotkey);
        var taken = settings.QuickLaunch && !RegisterHotKey(hwnd, QuickLaunchHotkey, alt | control | noRepeat, 'Y');
        QuickLaunchHint.Text = taken
            ? "Strg+Alt+Y ist gerade von einem anderen Programm belegt."
            : "Öffnet überall ein kleines Suchfenster, auch wenn die App im Infobereich liegt.";
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized)
        {
            Hide();
            return;
        }

        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Text = maximized ? "" : "";
        MaximizeButton.ToolTip = maximized ? "Verkleinern" : "Maximieren";
        FitMaximized();
    }

    /// <summary>
    /// Maximiert legt Windows den Fensterrahmen außerhalb des Bildschirms an. Ohne eigene Titelleiste gehört er oben
    /// ganz und an den übrigen Seiten teilweise zum Inhalt; so viel Abstand halten, wie tatsächlich übersteht.
    /// </summary>
    private void FitMaximized()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // Im Vollbild gibt es keinen Rahmen; die Taskleiste würde hier sonst als Überstand zählen.
        if (fullscreen || WindowState != WindowState.Maximized || !GetClientRect(hwnd, out var client))
        {
            Root.Margin = default;
            return;
        }

        var origin = PointToScreen(new Point(0, 0));
        var work = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        Root.Margin = new Thickness(
            Math.Max(0, work.Left - origin.X) / dpi.DpiScaleX,
            Math.Max(0, work.Top - origin.Y) / dpi.DpiScaleY,
            Math.Max(0, origin.X + client.Right - work.Right) / dpi.DpiScaleX,
            Math.Max(0, origin.Y + client.Bottom - work.Bottom) / dpi.DpiScaleY);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect32 rect);

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnFullscreenClick(object sender, RoutedEventArgs e) => SetFullscreen(!fullscreen);

    /// <summary>
    /// Echtes Vollbild über der Taskleiste: nur ein maximiertes Fenster ohne Rahmen deckt sie ab. Dafür muss die
    /// eigene Titelleiste (WindowChrome) weichen; die Knöpfe im Fenster bleiben.
    /// </summary>
    private void SetFullscreen(bool on)
    {
        if (on == fullscreen)
        {
            return;
        }

        if (on)
        {
            stateBeforeFullscreen = WindowState;
        }

        fullscreen = on;
        // Windows berechnet die Größe nur beim Wechsel neu; ein schon maximiertes Fenster bliebe sonst über der Taskleiste stehen.
        WindowState = WindowState.Normal;
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, on ? null : windowFrame);
        WindowStyle = on ? WindowStyle.None : WindowStyle.SingleBorderWindow;
        ResizeMode = on ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowState = on ? WindowState.Maximized : stateBeforeFullscreen;
        FullscreenGlyph.Text = on ? "" : "";
        FullscreenButton.ToolTip = on ? "Vollbild beenden (F11)" : "Vollbild (F11)";
        MaximizeButton.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (autoScroller is not null)
        {
            StopAutoScroll();
            e.Handled = e.Key == Key.Escape;
            if (e.Handled)
            {
                return;
            }
        }

        if (e.Key == Key.F11)
        {
            SetFullscreen(!fullscreen);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && OverlayOpen)
        {
            CloseOverlay();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && dialogFrame is not null && (DialogInput.IsKeyboardFocused || DialogPassword.IsKeyboardFocused))
        {
            CloseDialog(true);
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.Right && ShotHost.Visibility == Visibility.Visible)
        {
            StepShot(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && !OverlayOpen)
        {
            if (e.Key == Key.F)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
            else if (e.Key is >= Key.D1 and <= Key.D8)
            {
                RadioButton[] pages = [.. MainNav.Children.OfType<RadioButton>(), SettingsNav];
                pages[e.Key - Key.D1].IsChecked = true;
                e.Handled = true;
            }
        }
    }

    /// <summary>Liegt gerade etwas über der Bibliothek (Dialog, Details, Startmenü-Auswahl, Bild)?</summary>
    private bool OverlayOpen => dialogFrame is not null || DetailsHost.Visibility == Visibility.Visible || PickerHost.Visibility == Visibility.Visible
        || StoreDetailsHost.Visibility == Visibility.Visible;

    private void CloseOverlay()
    {
        if (dialogFrame is not null)
        {
            CloseDialog(false);
        }
        else if (PickerHost.Visibility == Visibility.Visible)
        {
            ClosePicker();
        }
        else if (ShotHost.Visibility == Visibility.Visible)
        {
            CloseShot();
        }
        else if (StoreDetailsHost.Visibility == Visibility.Visible)
        {
            CloseStoreDetails();
        }
        else
        {
            CloseDetails();
        }
    }

    /// <summary>
    /// Im Infobereich auf Software-Rendering umschalten: dann gibt der Grafiktreiber seinen Speicher im
    /// App-Prozess frei (gemessen gut 200 MB). Sichtbar wieder per Grafikkarte, damit Scrollen flüssig bleibt.
    /// </summary>
    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource { CompositionTarget: { } target })
        {
            target.RenderMode = IsVisible ? System.Windows.Interop.RenderMode.Default : System.Windows.Interop.RenderMode.SoftwareOnly;
        }
    }

    /// <summary>Holt das Fenster aus dem Infobereich nach vorne, etwa bei einem zweiten Start der App.</summary>
    public void BringToFront()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            // Stellt auch ein vorher maximiertes Fenster wieder maximiert her.
            SystemCommands.RestoreWindow(this);
            if (fullscreen)
            {
                // Nach dem Autostart war das Fenster noch nie sichtbar, Windows kennt also nur die normale Größe.
                WindowState = WindowState.Maximized;
            }
        }

        Activate();
    }
}
