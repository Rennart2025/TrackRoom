using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Rennart.TrackRoom.Desktop.Services;

namespace Rennart.TrackRoom.Desktop.Views;

public sealed class FontSettingsWindow : Window
{
    private readonly UserFontService _fonts;
    private readonly AppSettings _settings;
    private readonly ComboBox _families;
    private readonly NumericUpDown _size;
    private readonly TextBlock _details;

    public FontSettingsWindow(UserFontService fonts, AppSettings settings)
    {
        _fonts = fonts;
        _settings = settings;
        Title = "Interface Font";
        Width = 600;
        Height = 390;
        MinWidth = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;

        _families = new ComboBox { MinWidth = 360, HorizontalAlignment = HorizontalAlignment.Stretch };
        _size = new NumericUpDown
        {
            Minimum = 10,
            Maximum = 28,
            Increment = 1,
            Value = (decimal)Math.Clamp(settings.FontSize, 10, 28),
            Width = 140
        };
        _details = new TextBlock
        {
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            MaxHeight = 110,
            Text = $"Copy .ttf and .otf files to:\n{fonts.FontsPath}"
        };
        var reload = new Button { Content = "Reload Fonts", MinWidth = 120 };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 90 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 };
        reload.Click += (_, _) => ReloadChoices();
        _families.SelectionChanged += (_, _) => UpdateDetails();
        ok.Click += (_, _) => ApplyAndClose();
        cancel.Click += (_, _) => Close();

        var familyRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        familyRow.Children.Add(_families);
        Grid.SetColumn(reload, 1);
        familyRow.Children.Add(reload);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var panel = new StackPanel { Margin = new Thickness(22), Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = "Font Family", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        panel.Children.Add(familyRow);
        panel.Children.Add(new TextBlock { Text = "Main Font Size", FontWeight = Avalonia.Media.FontWeight.SemiBold });
        panel.Children.Add(_size);
        panel.Children.Add(new TextBlock
        {
            Text = "Roboto Condensed Light is the main default; Folders, Collections and TRACK INSPECTOR use Roboto Condensed Medium. Interface icons are SVG files stored in data\\svg.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        });
        panel.Children.Add(_details);
        panel.Children.Add(buttons);
        Content = panel;
        ReloadChoices();
    }

    private void ReloadChoices()
    {
        var previous = (_families.SelectedItem as UserFontOption)?.FamilyName ?? _settings.FontFamily;
        var choices = _fonts.LoadFontChoices();
        _families.ItemsSource = choices;
        _families.SelectedItem = choices.FirstOrDefault(x => string.Equals(x.FamilyName, previous, StringComparison.OrdinalIgnoreCase))
            ?? choices[0];
        UpdateDetails();
    }

    private void UpdateDetails()
    {
        if (_families.SelectedItem is not UserFontOption selected) return;
        var files = selected.Files.Count == 0 ? "Bundled Roboto Condensed Light" : string.Join(", ", selected.Files);
        var errors = _fonts.LastErrors.Count == 0 ? string.Empty : "\n\n" + string.Join("\n", _fonts.LastErrors);
        _details.Text = $"Main: {files}\n\nCopy .ttf and .otf files to:\n{_fonts.FontsPath}{errors}";
    }

    private void ApplyAndClose()
    {
        var family = (_families.SelectedItem as UserFontOption)?.FamilyName;
        var size = (double)(_size.Value ?? 14);
        _settings.FontFamily = family;
        _settings.FontSize = Math.Clamp(size, 10, 28);
        _settings.Save();
        _fonts.Apply(family, _settings.FontSize);
        Close();
    }
}
