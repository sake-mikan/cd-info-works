using Avalonia.Interactivity;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Desktop.Views;

public partial class MainWindow
{
    private async void SubmitToCdInfoMaster(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.CdInfoMasterSite is not { } site || vm.CdInfoMasterSubmissionToc is not { } toc)
        {
            await UpdateDialog.ShowMessageAsync(this, vm, vm.Text("CdInfoMasterSubmitUnsupported"), vm.Text("CdInfoMasterSubmitTitle"));
            return;
        }
        if (!Infrastructure.Metadata.CdInfoMasterProvider.ValidBaseUrl(site.BaseUrl))
        {
            await UpdateDialog.ShowMessageAsync(this, vm, vm.Text("CdInfoMasterSubmitBadSite"), vm.Text("CdInfoMasterSubmitTitle"));
            return;
        }
        var window = new CdInfoMasterSubmitWindow(vm, SettingsStore, site, toc, Updates.UpdateCoordinator.Current.ToString(3)) { Icon = Icon };
        await window.ShowDialog(this);
    }
}
