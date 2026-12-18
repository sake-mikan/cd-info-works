using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using CDInfoWorks.Desktop.Settings;
using CDInfoWorks.Desktop.ViewModels;
using CDInfoWorks.Domain.Discs;
using CDInfoWorks.Infrastructure.Metadata;
using CDInfoWorks.Infrastructure.Metadata.CdInfoMaster;

namespace CDInfoWorks.Desktop.Views;

/// <summary>Review, verify in the browser and submit this disc to CD Info Master's review queue.</summary>
internal sealed class CdInfoMasterSubmitWindow : Window
{
    internal static readonly Uri TermsPath = new("/terms/submissions/", UriKind.Relative);
    private static readonly TimeSpan VerificationTimeout = TimeSpan.FromMinutes(10);

    private readonly MainWindowViewModel vm;
    private readonly DesktopSettingsStore settingsStore;
    private readonly CdInfoMasterProvider site;
    private readonly DiscToc toc;
    private readonly string clientVersion;
    private readonly string? targetId;
    private readonly CheckBox agree = new();
    private readonly RadioButton asNew = new() { GroupName = "kind", IsChecked = true };
    private readonly RadioButton asCorrection = new() { GroupName = "kind" };
    private readonly TextBox comment = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 2000, Height = 64 };
    private readonly TextBox preview = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 200,
        FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"), FontSize = 11
    };
    private readonly TextBlock problems = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.IndianRed, IsVisible = false };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
    private readonly TextBox ticketBox = new() { Width = 360 };
    private readonly StackPanel pastePanel = new() { Orientation = Orientation.Horizontal, Spacing = 8, IsVisible = false };
    private readonly StackPanel resultPanel = new() { Orientation = Orientation.Horizontal, Spacing = 10, IsVisible = false };
    private readonly SelectableTextBlock resultId = new() { FontWeight = FontWeight.SemiBold, FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button send = new() { Classes = { "studio" } };
    private readonly Button close = new() { IsCancel = true };
    private readonly StackPanel form = new() { Spacing = 10 };
    private SubmissionPayload payload = new("", [], []);
    private CancellationTokenSource? waiting;
    private bool termsChanged;
    private TaskCompletionSource<string>? pasted;

    internal CdInfoMasterSubmitWindow(MainWindowViewModel vm, DesktopSettingsStore settingsStore, CdInfoMasterProvider site, DiscToc toc,
        string clientVersion)
    {
        this.vm = vm;
        this.settingsStore = settingsStore;
        this.site = site;
        this.toc = toc;
        this.clientVersion = clientVersion;
        targetId = vm.CdInfoMasterTargetId;
        Title = vm.Text("CdInfoMasterSubmitTitle");
        Width = 680;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var termsAccepted = vm.CdInfoMasterTermsAccepted == CdInfoMasterSubmission.TermsVersion;
        // The site asked for newer terms than this build knows: say so up front instead of after another browser check.
        termsChanged = CdInfoMasterSubmission.IsNewerTerms(vm.CdInfoMasterTermsRequired);
        agree.Content = vm.Text("CdInfoMasterSubmitAgree");
        agree.IsChecked = termsAccepted;
        var openTerms = new Button { Content = vm.Text("CdInfoMasterSubmitOpenTerms") };
        openTerms.Click += (_, _) =>
        {
            if (!TryOpen(new Uri(site.BaseUrl, TermsPath).AbsoluteUri)) status.Text = vm.Text("CdInfoMasterSubmitBrowserFailed");
        };
        var terms = new StackPanel
        {
            Spacing = 6, IsVisible = !termsAccepted,
            Children =
            {
                new TextBlock { Text = vm.Text("CdInfoMasterSubmitTermsSummary"), TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { agree, openTerms } }
            }
        };

        asNew.Content = vm.Text("CdInfoMasterSubmitKindNew");
        asCorrection.Content = vm.Text("CdInfoMasterSubmitKindCorrection");
        asCorrection.IsEnabled = targetId is not null;
        if (targetId is not null) asCorrection.IsChecked = true;
        asNew.IsCheckedChanged += (_, _) => Rebuild();
        comment.PlaceholderText = vm.Text("CdInfoMasterSubmitCommentHint");
        comment.TextChanged += (_, _) => Rebuild();

        var notes = new List<string> { vm.Text(targetId is null ? "CdInfoMasterSubmitIntro" : "CdInfoMasterSubmitIntroKnown") };
        if (vm.PendingCount > 0) notes.Add(vm.FormatText("CdInfoMasterSubmitPendingChoices", vm.PendingCount));
        if (PendingSubmissionStore.Load(Key) is not null) notes.Add(vm.Text("CdInfoMasterSubmitSavedRetry"));

        var pasteButton = new Button { Content = vm.Text("CdInfoMasterSubmitPasteSend") };
        pasteButton.Click += (_, _) =>
        {
            var text = ticketBox.Text?.Trim();
            if (CdInfoMasterSubmission.ValidTicket(text)) pasted?.TrySetResult(text!);
            else status.Text = vm.Text("CdInfoMasterSubmitTicketMalformed");
        };
        ticketBox.PlaceholderText = vm.Text("CdInfoMasterSubmitTicketHint");
        pastePanel.Children.Add(ticketBox);
        pastePanel.Children.Add(pasteButton);

        var copy = new Button { Content = vm.Text("CdInfoMasterSubmitCopyId") };
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clipboard && resultId.Text is { Length: > 0 } id) await clipboard.SetTextAsync(id);
        };
        resultPanel.Children.Add(new TextBlock { Text = vm.Text("CdInfoMasterSubmitReceipt"), VerticalAlignment = VerticalAlignment.Center });
        resultPanel.Children.Add(resultId);
        resultPanel.Children.Add(copy);

        send.Content = vm.Text("CdInfoMasterSubmitSend");
        send.Click += async (_, _) => await SubmitAsync();
        close.Content = vm.Text("TagClose");
        close.Click += (_, _) => Close();
        agree.IsCheckedChanged += (_, _) => UpdateSendState();

        foreach (var child in new Control[]
                 {
                     new TextBlock { Text = string.Join("\n\n", notes), TextWrapping = TextWrapping.Wrap },
                     terms,
                     new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { asNew, asCorrection } },
                     new TextBlock { Text = vm.Text("CdInfoMasterSubmitComment") },
                     comment,
                     new TextBlock { Text = vm.Text("CdInfoMasterSubmitPreview") },
                     preview,
                     problems,
                     new TextBlock { Text = vm.Text("CdInfoMasterSubmitPrivacy"), TextWrapping = TextWrapping.Wrap, Opacity = 0.8 }
                 })
            form.Children.Add(child);
        ScrollViewer.SetAllowAutoHide(preview, false);
        // The status line sits at the top; leave no gap there until there is something to say.
        status.IsVisible = false;
        status.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) status.IsVisible = !string.IsNullOrEmpty(status.Text);
        };

        // The buttons stay outside the scrolling area so they are never pushed off the window.
        var buttons = new StackPanel
        {
            Margin = new Thickness(18, 4, 18, 18), HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal,
            Spacing = 8, Children = { send, close }
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        Content = new DockPanel
        {
            MaxHeight = 820,
            Children =
            {
                buttons,
                new ScrollViewer
                {
                    Content = new StackPanel
                    {
                        Margin = new Thickness(18, 18, 18, 8), Spacing = 10,
                        Children = { status, pastePanel, resultPanel, form }
                    }
                }
            }
        };
        if (termsChanged)
        {
            terms.IsVisible = false;
            status.Text = vm.Text("CdInfoMasterSubmitTermsOutdated");
        }
        Closed += (_, _) => waiting?.Cancel();
        Rebuild();
    }

    private string Key => DiscIdentifiers.MusicBrainz(toc);

    private void Rebuild()
    {
        payload = CdInfoMasterSubmission.BuildPayload(new SubmissionRequest(toc, vm.SubmissionValues(),
            asCorrection.IsChecked == true ? SubmissionKind.Correction : SubmissionKind.New,
            asCorrection.IsChecked == true ? targetId : null, vm.CurrentSubmissionEvidence(), comment.Text), clientVersion);
        preview.Text = payload.Json;
        problems.IsVisible = !payload.CanSend;
        problems.Text = string.Join("\n", new[]
        {
            payload.Missing.Count > 0 ? vm.FormatText("CdInfoMasterSubmitMissing", DescribeMissing(payload.Missing)) : null,
            payload.Problems.Count > 0 ? vm.FormatText("CdInfoMasterSubmitTooLong", string.Join(", ", payload.Problems)) : null
        }.Where(line => line is not null));
        UpdateSendState();
    }

    /// <summary>Puts the payload paths of empty required values ("album.title", "tracks[2].title") into words.</summary>
    private string DescribeMissing(IReadOnlyList<string> missing)
    {
        var parts = new List<string>();
        if (missing.Contains("album.title")) parts.Add(vm.Text("CdInfoMasterSubmitMissingAlbum"));
        var numbers = missing
            .Select(path => System.Text.RegularExpressions.Regex.Match(path, @"^tracks\[(\d+)\]\.title$"))
            .Where(match => match.Success)
            .Select(match => 1 + int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture))
            .Order().ToList();
        if (numbers.Count > 0) parts.Add(vm.FormatText("CdInfoMasterSubmitMissingTracks", TrackRanges(numbers)));
        parts.AddRange(missing.Where(path => path != "album.title" && !path.StartsWith("tracks[", StringComparison.Ordinal)));
        return string.Join(vm.Text("CdInfoMasterSubmitMissingSeparator"), parts);
    }

    /// <summary>1, 2, 3, 5, 7, 8 → "1–3, 5, 7–8".</summary>
    internal static string TrackRanges(IReadOnlyList<int> numbers)
    {
        var ranges = new List<string>();
        for (var i = 0; i < numbers.Count;)
        {
            var j = i;
            while (j + 1 < numbers.Count && numbers[j + 1] == numbers[j] + 1) j++;
            ranges.Add(j == i ? numbers[i].ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{numbers[i]}–{numbers[j]}");
            i = j + 1;
        }
        return string.Join(", ", ranges);
    }

    private void UpdateSendState() =>
        send.IsEnabled = waiting is null && !termsChanged && agree.IsChecked == true && payload.CanSend && !resultPanel.IsVisible;

    private async Task SubmitAsync()
    {
        if (agree.IsChecked != true || !payload.CanSend) return;
        RememberTerms(CdInfoMasterSubmission.TermsVersion);
        var json = payload.Json;
        var saved = PendingSubmissionStore.Load(Key);
        var key = saved is not null && saved.Payload == json ? saved.IdempotencyKey : Guid.NewGuid();
        var nonce = CdInfoMasterSubmission.NewNonce();
        waiting = new CancellationTokenSource(VerificationTimeout);
        form.IsEnabled = false; // What was shown is what is sent: no edits while the browser check runs.
        pasted = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        UpdateSendState();
        try
        {
            string ticket;
            using (var receiver = new LoopbackTicketReceiver(nonce, vm.Text("CdInfoMasterSubmitCallbackPage")))
            {
                var title = vm.SubmissionValues().GetValueOrDefault(new(Domain.Metadata.MetadataField.AlbumTitle));
                Open(CdInfoMasterSubmission.VerifyUri(site.BaseUrl, nonce, toc, title, receiver.Port).AbsoluteUri);
                status.Text = vm.Text("CdInfoMasterSubmitWaiting");
                pastePanel.IsVisible = true;
                var received = receiver.WaitAsync(waiting.Token);
                var done = await Task.WhenAny(received, pasted.Task);
                if (done != received) LoopbackTicketReceiver.Observe(received);
                ticket = await done;
            }
            pastePanel.IsVisible = false;
            status.Text = vm.Text("CdInfoMasterSubmitSending");
            var result = await site.SubmitAsync(ticket, key, json, clientVersion, CancellationToken.None);
            Report(result, key, json);
        }
        catch (OperationCanceledException)
        {
            if (IsVisible) status.Text = vm.Text("CdInfoMasterSubmitTimedOut");
        }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or System.ComponentModel.Win32Exception
                                       or InvalidOperationException)
        {
            status.Text = vm.Text("CdInfoMasterSubmitBrowserFailed");
        }
        finally
        {
            pastePanel.IsVisible = false;
            form.IsEnabled = true;
            waiting?.Dispose();
            waiting = null;
            UpdateSendState();
        }
    }

    private void Report(SubmissionResult result, Guid key, string json)
    {
        switch (result.Outcome)
        {
            case SubmissionOutcome.Accepted:
                PendingSubmissionStore.Delete(Key);
                resultId.Text = result.SubmissionId;
                resultPanel.IsVisible = true;
                form.IsVisible = false;
                send.IsVisible = false;
                status.Text = vm.Text("CdInfoMasterSubmitAccepted");
                vm.ShowStatusText(vm.FormatText("CdInfoMasterSubmitAcceptedStatus", result.SubmissionId));
                break;
            case SubmissionOutcome.TermsOutdated:
                // This version can only send the terms version it was built with, so sending again would fail the same way.
                RememberTerms(null, result.TermsVersion);
                termsChanged = true;
                agree.IsChecked = false;
                status.Text = vm.Text("CdInfoMasterSubmitTermsOutdated");
                break;
            case SubmissionOutcome.TicketRejected:
                status.Text = vm.Text("CdInfoMasterSubmitTicketRejected");
                break;
            case SubmissionOutcome.Invalid:
                status.Text = vm.FormatText("CdInfoMasterSubmitInvalid",
                    result.Fields is { Count: > 0 } fields ? string.Join(", ", fields) : result.Error ?? result.Status.ToString());
                break;
            case SubmissionOutcome.Conflict:
                PendingSubmissionStore.Delete(Key);
                status.Text = vm.Text("CdInfoMasterSubmitConflict");
                break;
            default:
                PendingSubmissionStore.Save(Key, new(key, json, DateTimeOffset.UtcNow));
                var retry = result.RetryAfter is { } after
                    ? vm.FormatText("CdInfoMasterSubmitRetryAt", DateTimeOffset.Now.Add(after).ToString("g")) : "";
                status.Text = vm.Text(result.Outcome switch
                {
                    SubmissionOutcome.RateLimited => "CdInfoMasterSubmitRateLimited",
                    SubmissionOutcome.Unavailable => "CdInfoMasterSubmitUnavailable",
                    _ => "CdInfoMasterSubmitFailed"
                }) + retry;
                break;
        }
    }

    private void RememberTerms(string? version, string? required = null)
    {
        vm.CdInfoMasterTermsAccepted = version;
        vm.CdInfoMasterTermsRequired = required;
        try { settingsStore.Save(settingsStore.Load() with { CdInfoMasterTermsAccepted = version, CdInfoMasterTermsRequired = required }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private static void Open(string target)
    {
        using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
    }

    private static bool TryOpen(string target)
    {
        try { Open(target); return true; }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}

/// <summary>Submissions the server could not take yet (rate limits, full queue, network), kept on this PC to send again.</summary>
internal static class PendingSubmissionStore
{
    internal sealed record Entry(Guid IdempotencyKey, string Payload, DateTimeOffset SavedAt);

    private static string Directory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CDInfoWorks", "submissions");

    private static string PathFor(string discId) => Path.Combine(Directory, "cdinfo-master-" + discId + ".json");

    internal static Entry? Load(string discId)
    {
        try { return JsonSerializer.Deserialize<Entry>(File.ReadAllText(PathFor(discId))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal static void Save(string discId, Entry entry)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(PathFor(discId), JsonSerializer.Serialize(entry));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static void Delete(string discId)
    {
        try { File.Delete(PathFor(discId)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
