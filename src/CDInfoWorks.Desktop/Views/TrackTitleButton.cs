using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Desktop.Views;

public sealed class TrackTitleButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);
    private IDisposable? pendingEditor;
    private PointerType pointerType = PointerType.Mouse;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        pointerType = e.Pointer.Type;
        if (e.ClickCount >= 2 && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            TryPlayback() is { } playback)
        {
            pendingEditor?.Dispose();
            e.Handled = true;
            _ = playback.Model.PlayTrackAsync(playback.Number);
            return;
        }
        base.OnPointerPressed(e);
    }

    protected override void OnClick()
    {
        base.OnClick();
        pendingEditor?.Dispose();
        if (TryPlayback() is null)
        {
            FlyoutBase.ShowAttachedFlyout(this);
            return;
        }
        var tapInterval = this.GetPlatformSettings()?.GetDoubleTapTime(pointerType)
            ?? TimeSpan.FromMilliseconds(500);
        var cell = DataContext;
        pendingEditor = DispatcherTimer.RunOnce(() =>
        {
            pendingEditor = null;
            if (ReferenceEquals(DataContext, cell) && IsEffectivelyVisible && IsEffectivelyEnabled)
                FlyoutBase.ShowAttachedFlyout(this);
        }, tapInterval + TimeSpan.FromMilliseconds(25));
    }

    private (MainWindowViewModel Model, int Number)? TryPlayback() =>
        DataContext is MetadataCellViewModel { Key.TrackNumber: int number } &&
        TopLevel.GetTopLevel(this)?.DataContext is MainWindowViewModel model && model.CanPlayTrack(number)
            ? (model, number) : null;
}
