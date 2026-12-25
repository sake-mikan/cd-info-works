using Avalonia;
using Avalonia.Controls;
using CDInfoWorks.Desktop.ViewModels;

namespace CDInfoWorks.Desktop.Themes;

/// <summary>Colours text for a metadata source. <see cref="SourceBadge.Color"/> is a badge background made for white text;
/// on a dark page it is too dark to read, so text uses the theme's own colour for that source.</summary>
public static class SourceInk
{
    public static readonly AttachedProperty<SourceBadge?> SourceProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, SourceBadge?>("Source", typeof(SourceInk));
    private static readonly AttachedProperty<IDisposable?> BindingProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, IDisposable?>("Binding", typeof(SourceInk));

    static SourceInk() => SourceProperty.Changed.AddClassHandler<TextBlock>((text, _) =>
    {
        text.GetValue(BindingProperty)?.Dispose();
        text.SetValue(BindingProperty, GetSource(text) is { } source
            ? text.Bind(TextBlock.ForegroundProperty, text.GetResourceObservable(source.TextResource)) : null);
    });

    public static SourceBadge? GetSource(TextBlock text) => text.GetValue(SourceProperty);
    public static void SetSource(TextBlock text, SourceBadge? value) => text.SetValue(SourceProperty, value);
}
