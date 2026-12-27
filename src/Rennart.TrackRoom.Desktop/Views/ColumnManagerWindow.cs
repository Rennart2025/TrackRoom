using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Rennart.TrackRoom.Desktop.Views;

public sealed class ColumnManagerWindow : Window
{
    public ColumnManagerWindow(DataGrid grid)
    {
        Title = "Configure Table Columns";
        Width = 390; Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        RequestedThemeVariant = Application.Current?.ActualThemeVariant ?? Avalonia.Styling.ThemeVariant.Dark;
        Background = new SolidColorBrush(Color.Parse(RequestedThemeVariant == Avalonia.Styling.ThemeVariant.Light ? "#f4f6f8" : "#1c2128"));
        var layout = new DockPanel { Margin = new Thickness(18) };
        var text = new TextBlock { Text = "Choose visible columns. Drag column headers in the main table to reorder them. Width, order and visibility are restored after restart.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(text, Dock.Top); layout.Children.Add(text);
        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90, Margin = new Thickness(0, 12, 0, 0) };
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Bottom); layout.Children.Add(close);
        var panel = new StackPanel();
        foreach (var column in grid.Columns.Where(x => x.Header is string).OrderBy(x => x.DisplayIndex))
        {
            var checkbox = new CheckBox { Content = column.Header, IsChecked = column.IsVisible, Margin = new Thickness(0, 4) };
            checkbox.IsCheckedChanged += (_, _) => column.IsVisible = checkbox.IsChecked == true;
            panel.Children.Add(checkbox);
        }
        layout.Children.Add(new ScrollViewer { Content = panel });
        Content = layout;
    }
}
