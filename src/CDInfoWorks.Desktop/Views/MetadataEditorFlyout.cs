using Avalonia.Controls;
using Avalonia.Threading;

namespace CDInfoWorks.Desktop.Views;

public sealed class MetadataEditorFlyout : Flyout
{
    protected override Control CreatePresenter()
    {
        var presenter = base.CreatePresenter();
        presenter.AddHandler(Button.ClickEvent, (_, args) =>
        {
            if (args.Source is Button button && button.Classes.Contains("closeOnApply") &&
                button.Command?.CanExecute(button.CommandParameter) == true)
                // Button runs its command after raising Click.
                Dispatcher.UIThread.Post(Hide);
        });
        return presenter;
    }
}
