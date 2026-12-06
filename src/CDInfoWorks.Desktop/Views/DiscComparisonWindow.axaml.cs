using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Desktop.Views;

public sealed partial class DiscComparisonWindow : Window
{
    public DiscComparisonWindow() => AvaloniaXamlLoader.Load(this);
    internal bool ForTagEditor { get; init; }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (!ForTagEditor || DataContext is not MainWindowViewModel vm) return;
        this.FindControl<Button>("ApplyTags")!.IsVisible = true;
        vm.PropertyChanged += UpdateApply;
        UpdateApply(null, new(null));
        await vm.SearchSavedDiscAsync();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (ForTagEditor && DataContext is MainWindowViewModel vm)
        {
            vm.PropertyChanged -= UpdateApply;
            if (vm.IsBusy) vm.CancelCommand.Execute(null);
            vm.StopCoverPreview();
        }
        base.OnClosed(e);
    }

    private void UpdateApply(object? sender, PropertyChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm) this.FindControl<Button>("ApplyTags")!.IsEnabled = vm.CanApplyReview;
    }

    private void Apply(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel { CanApplyReview: true }) Close(true);
    }

    private void CloseReview(object? sender, RoutedEventArgs e) => Close(false);
}
