using System.ComponentModel;
using CDInfoWorks.Application.Abstractions;
using CDInfoWorks.Domain.Discs;

namespace CDInfoWorks.Platform.Windows.Discs;

/// <summary>Test seam for synchronous OS operations. Implementations must return optical drives only.</summary>
public interface IWindowsCdDeviceAccess
{
    IReadOnlyList<CdDrive> EnumerateDrives();
    byte[] ReadToc(string normalizedDrive, CancellationToken cancellationToken);
    DiscToc ReadDiscToc(string normalizedDrive, CancellationToken token)
    {
        var bytes = ReadToc(normalizedDrive, token);
        return WindowsTocParser.Parse(bytes, bytes.Length);
    }
}

public sealed class WindowsCdDriveService : ICdDriveService
{
    private readonly IWindowsCdDeviceAccess access;
    public WindowsCdDriveService(IWindowsCdDeviceAccess access) =>
        this.access = access ?? throw new ArgumentNullException(nameof(access));
    public WindowsCdDriveService() : this(CreateNativeAccess()) { }

    private static IWindowsCdDeviceAccess CreateNativeAccess()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows CD access is required.");
        return new NativeWindowsCdDeviceAccess();
    }

    public Task<IReadOnlyList<CdDrive>> DetectAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Execute(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var drives = access.EnumerateDrives();
            cancellationToken.ThrowIfCancellationRequested();
            return drives;
        }), cancellationToken);

    public Task<DiscToc> ReadTocAsync(DriveId drive, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(drive);
        var normalized = NormalizeDrive(drive.Value);
        return Task.Run(() => Execute(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var drives = access.EnumerateDrives();
            cancellationToken.ThrowIfCancellationRequested();
            if (!drives.Any(d => string.Equals(d.Id.Value, normalized, StringComparison.OrdinalIgnoreCase)))
                throw new CdDriveException(CdDriveError.DriveNotFound, "The selected optical drive is not available.");
            var toc = access.ReadDiscToc(normalized, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return toc;
        }), cancellationToken);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static Task EjectAsync(DriveId drive, DiscToc? expected, CancellationToken token) =>
        Task.Run(() => Execute(() =>
        {
            token.ThrowIfCancellationRequested();
            var normalized = NormalizeDrive(drive.Value);
            if (new DriveInfo(normalized).DriveType != DriveType.CDRom)
                throw new CdDriveException(CdDriveError.DriveNotFound, "The selected optical drive is not available.");
            NativeWindowsCdDeviceAccess.Eject(normalized, expected, token);
            return true;
        }), token);

    public static string NormalizeDrive(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var text = value.Trim();
        if (text.Length == 3 && text[2] == '\\') text = text[..2];
        if (text.Length != 2 || !char.IsAsciiLetter(text[0]) || text[1] != ':')
            throw new ArgumentException("Expected an optical drive letter such as D: or D:\\.", nameof(value));
        return char.ToUpperInvariant(text[0]) + ":";
    }

    private static T Execute<T>(Func<T> operation)
    {
        try { return operation(); }
        catch (Win32Exception ex)
        {
            throw new CdDriveException(ClassifyError(ex.NativeErrorCode), "Windows CD operation failed.", ex.NativeErrorCode, ex);
        }
        catch (InvalidDataException ex) { throw new CdDriveException(CdDriveError.InvalidToc, ex.Message, innerException: ex); }
        catch (UnauthorizedAccessException ex) { throw new CdDriveException(CdDriveError.AccessDenied, ex.Message, innerException: ex); }
        catch (IOException ex) when (ex is not CdDriveException)
        { throw new CdDriveException(CdDriveError.IoFailure, ex.Message, innerException: ex); }
    }

    public static CdDriveError ClassifyError(int code) => code switch
    {
        2 or 3 or 15 or 1167 => CdDriveError.DriveNotFound,
        5 => CdDriveError.AccessDenied,
        1112 => CdDriveError.NoMedia,
        21 => CdDriveError.NotReady,
        32 or 33 or 170 => CdDriveError.Busy,
        121 or 1460 => CdDriveError.Timeout,
        1 or 50 => CdDriveError.Unsupported,
        _ => CdDriveError.IoFailure
    };
}
