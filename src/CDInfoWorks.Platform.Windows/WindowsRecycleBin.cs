using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CDInfoWorks.Domain.Metadata;

namespace CDInfoWorks.Platform.Windows;

[SupportedOSPlatform("windows")]
public static class WindowsRecycleBin
{
    private static readonly Guid RecycleFolder = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");
    private static readonly Guid ShellItemInterface = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid TransferHandler = new("D5E346A1-F753-4932-B403-4574800E2498");
    private static readonly Guid TransferSourceInterface = new("00ADB003-BDE9-45C6-8E29-D09F9353E108");

    public static Task<int> MoveImportedAudioAsync(IReadOnlyList<AudioTagFileReference> sources,
        IReadOnlyList<string> outputFiles, CancellationToken token)
    {
        if (token.IsCancellationRequested || sources.Count == 0 || sources.Count != outputFiles.Count)
            return Task.FromResult(0);
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { completion.SetResult(MoveImportedAudio(sources, outputFiles, token)); }
            catch (Exception ex) { completion.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static int MoveImportedAudio(IReadOnlyList<AudioTagFileReference> sources,
        IReadOnlyList<string> outputFiles, CancellationToken token)
    {
        var moved = 0;
        try
        {
            var sourcePaths = sources.Select(file => Path.GetFullPath(file.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var outputPaths = outputFiles.Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (sourcePaths.Count != sources.Count || sourcePaths.Count != outputPaths.Count ||
                sourcePaths.Overlaps(outputPaths) || !outputPaths.All(path => VerifyPlainFile(path).Length > 0) ||
                !sources.All(HasOriginalVersion)) return 0;

            Marshal.ThrowExceptionForHR(SHGetKnownFolderItem(in RecycleFolder, 0, 0, in ShellItemInterface, out var bin));
            try
            {
                foreach (var file in sources)
                {
                    if (token.IsCancellationRequested || !HasOriginalVersion(file) || !RecycleFile(file.Path, bin)) break;
                    moved++;
                }
            }
            finally { Marshal.ReleaseComObject(bin); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or COMException or NotSupportedException)
        { /* Return only the moves the Shell confirmed before an error. */ }
        return moved;
    }

    private static bool HasOriginalVersion(AudioTagFileReference file)
    {
        var info = VerifyPlainFile(file.Path);
        return file.Version == new AudioTagVersion(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc);
    }

    private static FileInfo VerifyPlainFile(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            throw new IOException("The file must be on a local fixed drive.");
        var info = new FileInfo(path);
        if (!info.Exists || (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0)
            throw new IOException("The path no longer identifies a regular file.");
        for (var folder = info.Directory; folder is not null; folder = folder.Parent)
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked folder.");
        return info;
    }

    private static bool RecycleFile(string path, IShellItem bin)
    {
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, 0, in ShellItemInterface, out var item));
        try
        {
            item.GetParent(out var parent);
            try
            {
                parent.BindToHandler(0, in TransferHandler, in TransferSourceInterface, out var transfer);
                try
                {
                    // The Shell returns the item in the bin after a successful recycle.
                    transfer.RecycleItem(item, bin, 0, out var recycledItem);
                    if (recycledItem is null) return false;
                    Marshal.ReleaseComObject(recycledItem);
                    return true;
                }
                finally { Marshal.ReleaseComObject(transfer); }
            }
            finally { Marshal.ReleaseComObject(parent); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(string path, nint bindContext, in Guid iid, out IShellItem item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderItem(in Guid folder, uint flags, nint token, in Guid iid, out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(nint bindContext, in Guid handler, in Guid iid, out ITransferSource result);
        void GetParent(out IShellItem parent);
    }

    [ComImport, Guid("00ADB003-BDE9-45C6-8E29-D09F9353E108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITransferSource
    {
        // Keep the vtable order through RecycleItem from shobjidl_core.h.
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetProperties(nint properties);
        void OpenItem(nint item, uint flags, in Guid iid, out nint result);
        void MoveItem(nint item, nint destination, [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out nint result);
        void RecycleItem(IShellItem item, IShellItem destination, uint flags, out IShellItem? recycledItem);
    }
}
