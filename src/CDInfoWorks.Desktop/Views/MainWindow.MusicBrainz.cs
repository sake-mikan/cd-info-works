using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Metadata;
using CDInfoWorks.Infrastructure.Metadata.MusicBrainz;

namespace CDInfoWorks.Desktop.Views;

public partial class MainWindow
{
    private enum MusicBrainzChoice { Cancel, NewRelease, AttachDiscId }

    internal static string MusicBrainzSeedDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CDInfoWorks", "musicbrainz");

    private async void SubmitToMusicBrainz(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;
        if (vm.SubmissionToc is not { } toc)
        {
            await UpdateDialog.ShowMessageAsync(this, vm, vm.Text("MusicBrainzSubmitUnsupported"), vm.Text("MusicBrainzSubmitTitle"));
            return;
        }
        var values = vm.SubmissionValues();
        var choice = await AskMusicBrainzChoiceAsync(vm, values, toc.Tracks.Length);
        try
        {
            switch (choice)
            {
                case MusicBrainzChoice.AttachDiscId:
                    OpenInBrowser(MusicBrainzSubmission.AttachUri(toc).AbsoluteUri);
                    break;
                case MusicBrainzChoice.NewRelease:
                    var fields = MusicBrainzSubmission.SeedFields(toc, values, "CD Info Works " + Updates.UpdateCoordinator.Current.ToString(3));
                    var page = MusicBrainzSubmission.SeedPage(fields, vm.Text("MusicBrainzSubmitTitle"),
                        vm.Text("MusicBrainzSeedPageMessage"), vm.Text("MusicBrainzSeedPageButton"));
                    OpenInBrowser(WriteSeedPage(page));
                    break;
                default:
                    return;
            }
            vm.ShowStatusText(vm.Text("MusicBrainzSubmitOpened"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            vm.ShowStatusText(vm.Text("MusicBrainzSubmitFailed"));
        }
    }

    private Task<MusicBrainzChoice> AskMusicBrainzChoiceAsync(MainWindowViewModel vm, IReadOnlyDictionary<FieldKey, string> values, int tracks)
    {
        string Value(MetadataField field) => values.GetValueOrDefault(new(field)) ?? "—";
        var titled = Enumerable.Range(1, tracks).Count(number => values.ContainsKey(new(MetadataField.TrackTitle, number)));
        var summary = vm.FormatText("MusicBrainzSubmitSummary", Value(MetadataField.AlbumTitle), Value(MetadataField.AlbumArtist),
            tracks, titled, vm.DiscId);
        var intro = vm.Text(vm.MusicBrainzKnowsDisc ? "MusicBrainzSubmitKnown" : "MusicBrainzSubmitIntro");
        if (vm.PendingCount > 0) summary += "\n\n" + vm.FormatText("MusicBrainzSubmitPending", vm.PendingCount);

        var add = new Button { Content = vm.Text("MusicBrainzSubmitNew"), Classes = { "studio" } };
        var attach = new Button { Content = vm.Text("MusicBrainzSubmitAttach") };
        var cancel = new Button { Content = vm.Text("CancelLabel"), IsCancel = true };
        var dialog = new Window
        {
            Title = vm.Text("MusicBrainzSubmitTitle"), Icon = Icon, Width = 560, SizeToContent = SizeToContent.Height,
            CanResize = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(18), Spacing = 12,
                Children =
                {
                    new TextBlock { Text = intro, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new SelectableTextBlock { Text = summary, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new TextBlock
                    {
                        Text = vm.Text("MusicBrainzSubmitHint"), TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.8
                    },
                    new StackPanel
                    {
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                        Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, Children = { add, attach, cancel }
                    }
                }
            }
        };
        add.Click += (_, _) => dialog.Close(MusicBrainzChoice.NewRelease);
        attach.Click += (_, _) => dialog.Close(MusicBrainzChoice.AttachDiscId);
        cancel.Click += (_, _) => dialog.Close(MusicBrainzChoice.Cancel);
        dialog.Opened += (_, _) => (vm.MusicBrainzKnowsDisc ? attach : add).Focus();
        return dialog.ShowDialog<MusicBrainzChoice>(this);
    }

    private static string WriteSeedPage(string page)
    {
        var directory = Directory.CreateDirectory(MusicBrainzSeedDirectory);
        foreach (var old in directory.EnumerateFiles("seed-*.html"))
        {
            try { if (old.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1)) old.Delete(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var path = Path.Combine(directory.FullName, $"seed-{Guid.NewGuid():N}.html");
        File.WriteAllText(path, page, new System.Text.UTF8Encoding(false));
        return path;
    }

    private static void OpenInBrowser(string target)
    {
        using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }
}
