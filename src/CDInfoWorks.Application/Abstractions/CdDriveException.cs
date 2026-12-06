namespace CDInfoWorks.Application.Abstractions;

public enum CdDriveError
{
    DriveNotFound, AccessDenied, NoMedia, NotReady, Busy, Timeout,
    Unsupported, InvalidToc, IoFailure
}

// Stable application-facing errors; retain the OS code for diagnostics without parsing messages.
public sealed class CdDriveException(CdDriveError error, string message, int? nativeErrorCode = null,
    Exception? innerException = null) : IOException(message, innerException)
{
    public CdDriveError Error { get; } = error;
    public int? NativeErrorCode { get; } = nativeErrorCode;
}
