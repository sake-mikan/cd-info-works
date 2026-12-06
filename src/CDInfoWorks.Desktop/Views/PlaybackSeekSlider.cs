using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Desktop.Views;

public sealed class PlaybackSeekSlider : Slider
{
    public static readonly StyledProperty<double> PositionSecondsProperty =
        AvaloniaProperty.Register<PlaybackSeekSlider, double>(nameof(PositionSeconds));

    private IPointer? seekingPointer;
    private int? trackAtPress;
    private double valueAtPress;

    public PlaybackSeekSlider()
    {
        AddHandler(PointerPressedEvent, BeginSeek, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, EndSeek, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, CancelSeek, RoutingStrategies.Direct | RoutingStrategies.Bubble, handledEventsToo: true);
    }

    protected override Type StyleKeyOverride => typeof(Slider);

    public double PositionSeconds
    {
        get => GetValue(PositionSecondsProperty);
        set => SetValue(PositionSecondsProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (seekingPointer is null && (change.Property == PositionSecondsProperty || change.Property == MaximumProperty))
            SetCurrentValue(ValueProperty, PositionSeconds);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var previous = Value;
        base.OnKeyDown(e);
        if (seekingPointer is null && e.Handled && Value != previous &&
            DataContext is MainWindowViewModel { IsPlaying: true, IsIdle: true } vm)
            _ = vm.SeekPlaybackAsync(Value);
    }

    private void BeginSeek(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ||
            DataContext is not MainWindowViewModel { PlayingTrackNumber: int track, IsIdle: true }) return;
        seekingPointer = e.Pointer;
        trackAtPress = track;
        valueAtPress = Value;
    }

    private void EndSeek(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || !ReferenceEquals(e.Pointer, seekingPointer)) return;
        seekingPointer = null;
        if (Value != valueAtPress &&
            DataContext is MainWindowViewModel { IsIdle: true } vm && vm.PlayingTrackNumber == trackAtPress)
            _ = vm.SeekPlaybackAsync(Value);
        else
            SetCurrentValue(ValueProperty, PositionSeconds);
    }

    private void CancelSeek(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!ReferenceEquals(e.Pointer, seekingPointer)) return;
        seekingPointer = null;
        SetCurrentValue(ValueProperty, PositionSeconds);
    }
}
