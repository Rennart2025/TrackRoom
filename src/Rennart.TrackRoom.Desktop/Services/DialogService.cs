using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Rennart.TrackRoom.Core.Models;

namespace Rennart.TrackRoom.Desktop.Services;

public sealed class DialogService(Window owner)
{
    public async Task<string?> Prompt(string title, string label, string initial = "")
    {
        var box = new TextBox { Text = initial, MinWidth = 420, Margin = new Thickness(0, 5, 0, 15) };
        var result = new TaskCompletionSource<string?>();
        var dialog = CreateDialog(title, 500, 190);
        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "OK", IsDefault = true, MinWidth = 90 });
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 });
        panel.Children.Add(buttons);
        dialog.Content = panel;
        ((Button)buttons.Children[0]).Click += (_, _) => { result.TrySetResult(box.Text); dialog.Close(); };
        ((Button)buttons.Children[1]).Click += (_, _) => { result.TrySetResult(null); dialog.Close(); };
        dialog.Closed += (_, _) => result.TrySetResult(null);
        _ = dialog.ShowDialog(owner);
        box.Focus();
        return await result.Task;
    }

    public Task<bool> Confirm(string title, string message, string confirm = "OK", string cancel = "Cancel")
        => Select(title, message, [new DialogChoice<bool>(confirm, true), new DialogChoice<bool>(cancel, false)], true).ContinueWith(t => t.Result?.Value == true, TaskScheduler.Default);

    public async Task<DialogChoice<T>?> Select<T>(string title, string message, IReadOnlyList<DialogChoice<T>> choices, bool showCancel = false)
    {
        var result = new TaskCompletionSource<DialogChoice<T>?>();
        var dialog = CreateDialog(title, 620, 440);
        var grid = new Grid { Margin = new Thickness(20), RowDefinitions = new RowDefinitions("Auto,Auto,*,Auto") };
        grid.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var list = new ListBox { ItemsSource = choices, MinHeight = 170, Margin = new Thickness(0, 12, 0, 12) };
        Grid.SetRow(list, 2);
        grid.Children.Add(list);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetRow(buttons, 3);
        grid.Children.Add(buttons);
        if (choices.Count <= 6)
        {
            Grid.SetRow(list, 1);
            list.IsVisible = false;
            Grid.SetRow(buttons, 2);
            buttons.Orientation = Orientation.Vertical;
            buttons.HorizontalAlignment = HorizontalAlignment.Stretch;
            foreach (var choice in choices)
            {
                var button = new Button { Content = choice.Label, HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3), MinHeight = 36 };
                button.Click += (_, _) => { result.TrySetResult(choice); dialog.Close(); };
                buttons.Children.Add(button);
            }
        }
        else
        {
            var select = new Button { Content = "Select", IsDefault = true, MinWidth = 100 };
            select.Click += (_, _) => { if (list.SelectedItem is DialogChoice<T> choice) { result.TrySetResult(choice); dialog.Close(); } };
            buttons.Children.Add(select);
            list.DoubleTapped += (_, _) => { if (list.SelectedItem is DialogChoice<T> choice) { result.TrySetResult(choice); dialog.Close(); } };
        }
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 100 };
        cancel.Click += (_, _) => { result.TrySetResult(null); dialog.Close(); };
        buttons.Children.Add(cancel);
        dialog.Content = grid;
        dialog.Closed += (_, _) => result.TrySetResult(null);
        _ = dialog.ShowDialog(owner);
        return await result.Task;
    }

    public async Task Message(string title, string message)
    {
        await Select<object>(title, message, [new DialogChoice<object>("OK", new object())]);
    }

    public async Task<string?> PickFolder(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return folders.Count > 0 ? folders[0].Path.LocalPath : null;
    }

    public async Task<string?> PickNewCatalog()
    {
        var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Create TrackRoom Catalog",
            SuggestedFileName = "Rennart Music.rtrcat",
            DefaultExtension = "rtrcat",
            FileTypeChoices = [CatalogType]
        });
        return file?.Path.LocalPath;
    }

    public async Task<string?> PickCatalog()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open TrackRoom Catalog", AllowMultiple = false, FileTypeFilter = [CatalogType] });
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    public async Task<string?> PickAudioFile(string title, string extension)
    {
        var type = new FilePickerFileType("Matching media file") { Patterns = ["*" + extension] };
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = title, AllowMultiple = false, FileTypeFilter = [type] });
        return files.Count > 0 ? files[0].Path.LocalPath : null;
    }

    private static FilePickerFileType CatalogType { get; } = new("Rennart TrackRoom Catalog") { Patterns = ["*.rtrcat"] };

    private Window CreateDialog(string title, double width, double height) => new()
    {
        Title = title,
        Width = width,
        Height = height,
        MinWidth = Math.Min(width, 420),
        SizeToContent = SizeToContent.Height,
        CanResize = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Background = new SolidColorBrush(Color.Parse(owner.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light ? "#f4f6f8" : "#1c2128")),
        Foreground = new SolidColorBrush(Color.Parse(owner.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light ? "#20262e" : "#e5e7eb")),
        RequestedThemeVariant = owner.ActualThemeVariant
    };
}

public sealed record DialogChoice<T>(string Label, T Value)
{
    public override string ToString() => Label;
}
