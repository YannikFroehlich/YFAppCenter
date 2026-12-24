using System.Windows;
using System.Windows.Controls;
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
        SortBox.SelectedItem = SortBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == settings.Sort) ?? SortBox.Items[0];
        ((RadioButton)TileSizePanel.Children[settings.TileSize]).IsChecked = true;
        VersionText.Text = $"YF AppCenter {AppUpdater.CurrentVersion}";
        LogoPanel.ToolTip = VersionText.Text;

        AddAccent("Passend zum Cover", Accents.FromCover, null);
        foreach (var (name, color) in Accents.Fixed)
        {
            AddAccent(name, name, color);
        }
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
        chip.Click += (_, _) =>
        {
            settings.Accent = value;
            settings.Save();
            Accents.Apply(value, coverColor);
        };
        AccentPanel.Children.Add(chip);
    }

    private void OnTileSizeChecked(object sender, RoutedEventArgs e) => SetTileSize(TileSizePanel.Children.IndexOf((UIElement)sender));

    private void OnShowHiddenClick(object sender, RoutedEventArgs e) => Refresh();

    private void OnAutostartClick(object sender, RoutedEventArgs e)
    {
        FullscreenAtLogonBox.IsEnabled = AutostartBox.IsChecked == true;
        Autostart.Set(AutostartBox.IsChecked == true);
    }

    private void OnStartModeClick(object sender, RoutedEventArgs e)
    {
        settings.StartFullscreen = StartFullscreenBox.IsChecked == true;
        settings.FullscreenAtLogon = FullscreenAtLogonBox.IsChecked == true;
        settings.Save();
    }

    private void OnQuickLaunchClick(object sender, RoutedEventArgs e)
    {
        settings.QuickLaunch = QuickLaunchBox.IsChecked == true;
        settings.Save();
        ApplyHotkey();
    }
}
