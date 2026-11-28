using Microsoft.Win32.SafeHandles;

namespace Fb.Core;

/// <summary>
/// Safe handle wrapper for process handles returned by <c>OpenProcess</c>.
/// INVALID_HANDLE_VALUE and NULL both mean failure, so the invalid value is -1 and
/// a zero handle is also rejected (see <see cref="SafeHandleZeroOrMinusOneIsInvalid"/>).
/// </summary>
public sealed class SafeProcessHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeProcessHandle()
        : base(ownsHandle: true)
    {
    }

    public SafeProcessHandle(IntPtr existingHandle, bool ownsHandle = true)
        : base(ownsHandle)
    {
        SetHandle(existingHandle);
    }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);

    /// <summary>True when the handle is neither NULL nor INVALID_HANDLE_VALUE.</summary>
    public bool IsValid => !IsInvalid && !IsClosed && handle != IntPtr.Zero;
}

/// <summary>
/// Safe handle for thread handles returned by <c>OpenThread</c>.
/// </summary>
public sealed class SafeThreadHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeThreadHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);

    public bool IsValid => !IsInvalid && !IsClosed && handle != IntPtr.Zero;
}

/// <summary>
/// Safe handle for the snapshot returned by <c>CreateToolhelp32Snapshot</c>.
/// A failed snapshot returns INVALID_HANDLE_VALUE (-1), not NULL.
/// </summary>
public sealed class SafeSnapshotHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeSnapshotHandle()
        : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);

    public bool IsValid => !IsInvalid && !IsClosed && handle != IntPtr.Zero && handle != new IntPtr(-1);
}
