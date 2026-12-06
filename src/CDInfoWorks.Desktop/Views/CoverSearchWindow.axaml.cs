using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Desktop.Views;

public partial class CoverSearchWindow : Window
{
    public CoverSearchWindow() => AvaloniaXamlLoader.Load(this);

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is CoverSearchViewModel vm && vm.SearchCommand.CanExecute(null)) vm.SearchCommand.Execute(null);
    }

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as CoverSearchViewModel)?.Stop();
        base.OnClosed(e);
    }

    private void Apply(object? sender, RoutedEventArgs e) => Close((DataContext as CoverSearchViewModel)?.Chosen);
    private void Cancel(object? sender, RoutedEventArgs e) => Close();
}
