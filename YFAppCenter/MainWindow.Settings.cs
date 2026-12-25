using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace YFAppCenter;

/// <summary>Seite „Einstellungen“. Jede Änderung gilt sofort und wird gleich gespeichert.</summary>
public partial class MainWindow
{
    private void SetUpSettings()
    {
        settings.TileSize = Math.Clamp(settings.TileSize, 0, TileMinWidths.Length - 1);
        AutostartBox.IsChecked = Autostart.IsEnabled;
        StartFullscreenBox.IsChecked = settings.StartFullscreen;
        FullscreenAtLogonBox.IsChecked = settings.FullscreenAtLogon;
        FullscreenAtLogonBox.IsEnabled = Autostart.IsEnabled;
        QuickLaunchBox.IsChecked = settings.QuickLaunch;
        StoreUpdatesBox.IsChecked = settings.StoreUpdateNotices;
        SortBox.SelectedItem = SortBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == settings.Sort) ?? SortBox.Items[0];
        ((RadioButton)TileSizePanel.Children[settings.TileSize]).IsChecked = true;
        VersionText.Text = $"YF AppCenter {AppUpdater.CurrentVersion}";
        LogoPanel.ToolTip = VersionText.Text;

        AddAccent("Passend zum Cover", Accents.FromCover, null);
        foreach (var (name, color) in Accents.Fixed)
        {
            AddAccent(name, name, color);
        }

        // Erst nach dem Einlesen oben, sonst würde schon das Setzen der gespeicherten Werte als Änderung gelten.
        OnToggled(QuickLaunchBox, OnQuickLaunchToggled);
        OnToggled(StoreUpdatesBox, OnStoreUpdatesToggled);
        OnToggled(AutostartBox, OnAutostartToggled);
        OnToggled(FullscreenAtLogonBox, OnStartModeToggled);
        OnToggled(StartFullscreenBox, OnStartModeToggled);
        OnToggled(ShowHiddenBox, OnShowHiddenToggled);
    }

    /// <summary>Meldet jede Umschaltung. Click genügt nicht: Controller und Sprachausgabe schalten ohne dieses Ereignis um.</summary>
    internal static void OnToggled(ToggleButton box, RoutedEventHandler handler)
    {
        box.Checked += handler;
        box.Unchecked += handler;
    }

    private void AddAccent(string label, string value, Color? color)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        if (color is { } fill)
        {
            content.Children.Add(new Ellipse { Width = 14, Height = 14, Margin = new Thickness(0, 0, 9, 0), Fill = new SolidColorBrush(fill) });
        }

        content.Children.Add(new TextBlock { Text = label });
        var chip = new RadioButton { Style = (Style)FindResource("Chip"), GroupName = "Accent", Content = content, IsChecked = settings.Accent == value };
        System.Windows.Automation.AutomationProperties.SetName(chip, label);
        chip.Checked += (_, _) =>
        {
            settings.Accent = value;
            settings.Save();
            Accents.Apply(value, coverColor);
        };
        AccentPanel.Children.Add(chip);
    }

    private void OnTileSizeChecked(object sender, RoutedEventArgs e) => SetTileSize(TileSizePanel.Children.IndexOf((UIElement)sender));

    private void OnShowHiddenToggled(object sender, RoutedEventArgs e) => Refresh();

    private void OnAutostartToggled(object sender, RoutedEventArgs e)
    {
        FullscreenAtLogonBox.IsEnabled = AutostartBox.IsChecked == true;
        Autostart.Set(AutostartBox.IsChecked == true);
    }

    private void OnStartModeToggled(object sender, RoutedEventArgs e)
    {
        settings.StartFullscreen = StartFullscreenBox.IsChecked == true;
        settings.FullscreenAtLogon = FullscreenAtLogonBox.IsChecked == true;
        settings.Save();
    }

    private void OnStoreUpdatesToggled(object sender, RoutedEventArgs e)
    {
        settings.StoreUpdateNotices = StoreUpdatesBox.IsChecked == true;
        settings.Save();
        ShowStoreUpdates();
    }

    private void OnQuickLaunchToggled(object sender, RoutedEventArgs e)
    {
        settings.QuickLaunch = QuickLaunchBox.IsChecked == true;
        settings.Save();
        ApplyHotkey();
    }
}
