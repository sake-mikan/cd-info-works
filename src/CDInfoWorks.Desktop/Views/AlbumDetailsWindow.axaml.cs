using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;

namespace CDInfoWorks.Desktop.Views;

public sealed partial class AlbumDetailsWindow : Window
{
    public AlbumDetailsWindow() => AvaloniaXamlLoader.Load(this);

    private void CloseDetails(object? sender, RoutedEventArgs e) => Close();
}
