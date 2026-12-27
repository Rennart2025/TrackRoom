using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Rennart.TrackRoom.Core.Models;
using Rennart.TrackRoom.Desktop.Services;
using Rennart.TrackRoom.Desktop.ViewModels;

namespace Rennart.TrackRoom.Desktop.Views;

public sealed class KeywordManagerWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly ListBox _list = new() { MinHeight = 300 };

    public KeywordManagerWindow(MainViewModel viewModel)
    {
        _viewModel = viewModel;
        Title = "Manage Keywords";
        Width = 540; Height = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        RequestedThemeVariant = Application.Current?.ActualThemeVariant ?? Avalonia.Styling.ThemeVariant.Dark;
        Background = new SolidColorBrush(Color.Parse(RequestedThemeVariant == Avalonia.Styling.ThemeVariant.Light ? "#f4f6f8" : "#1c2128"));
        var grid = new Grid { Margin = new Thickness(18), RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(new TextBlock { Text = "Unused keywords remain in the catalog until explicitly deleted.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        Grid.SetRow(_list, 1); grid.Children.Add(_list);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetRow(buttons, 2); grid.Children.Add(buttons);
        AddButton(buttons, "Rename…", Rename);
        AddButton(buttons, "Delete…", Delete);
        AddButton(buttons, "Close", Close);
        Content = grid;
        Refresh();
    }

    private void Refresh() => _list.ItemsSource = _viewModel.GetKeywords().Select(x => new DialogChoice<KeywordRecord>($"{x.Name}  —  {x.TrackCount} track(s)", x)).ToArray();

    private async void Rename()
    {
        if (_list.SelectedItem is not DialogChoice<KeywordRecord> selected) return;
        var dialogs = new DialogService(this);
        var name = await dialogs.Prompt("Rename Keyword", "The new name is applied to every linked track.", selected.Value.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        try { _viewModel.RenameKeyword(selected.Value.Id, name); Refresh(); }
        catch (Exception ex) { await dialogs.Message("Rename Keyword", ex.Message); }
    }

    private async void Delete()
    {
        if (_list.SelectedItem is not DialogChoice<KeywordRecord> selected) return;
        var dialogs = new DialogService(this);
        if (!await dialogs.Confirm("Delete Keyword", $"Delete '{selected.Value.Name}' from the keyword list and every track? Audio files are not affected.", "Delete")) return;
        _viewModel.DeleteKeyword(selected.Value.Id);
        Refresh();
    }

    private static void AddButton(Panel panel, string label, Action action)
    {
        var button = new Button { Content = label, MinWidth = 90, Margin = new Thickness(6, 12, 0, 0) };
        button.Click += (_, _) => action();
        panel.Children.Add(button);
    }
}
