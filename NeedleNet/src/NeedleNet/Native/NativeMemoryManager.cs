using System.Runtime.InteropServices;
using System.Text;

namespace NeedleNet.Native;

/// <summary>
/// Owns an unmanaged output buffer allocated with <see cref="Marshal.AllocHGlobal(int)"/>.
/// </summary>
/// <remarks>
/// The P/Invoke marshaller adds a reference to the handle for the duration of each native call, so
/// disposing the buffer while a call is in flight defers the release until that call returns.
/// </remarks>
internal sealed class NativeBuffer : SafeHandle
{
    /// <summary>Initializes a new, invalid instance. Required by the marshaller.</summary>
    public NativeBuffer()
        : base(IntPtr.Zero, ownsHandle: true)
    {
    }

    /// <summary>Gets the capacity of the buffer in bytes.</summary>
    public int Capacity { get; private set; }

    /// <inheritdoc />
    public override bool IsInvalid => handle == IntPtr.Zero;

    /// <summary>Allocates a buffer of <paramref name="capacity"/> bytes whose first byte is zero.</summary>
    /// <param name="capacity">The buffer size in bytes.</param>
    /// <returns>The allocated buffer.</returns>
    public static NativeBuffer Allocate(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        NativeBuffer buffer = new();
        buffer.SetHandle(Marshal.AllocHGlobal(capacity));
        buffer.Capacity = capacity;
        Marshal.WriteByte(buffer.handle, 0, 0);
        return buffer;
    }

    /// <inheritdoc />
    protected override bool ReleaseHandle()
    {
        Marshal.FreeHGlobal(handle);
        return true;
    }
}

/// <summary>
/// Helpers that move strings and buffers across the managed/native boundary.
/// </summary>
/// <remarks>
/// Ownership rules for the Cactus C ABI:
/// <list type="bullet">
///   <item>Input strings are managed, null-terminated UTF-8 arrays pinned only for the duration of a call.</item>
///   <item>Output buffers are allocated and released by this binding (<see cref="NativeBuffer"/>).</item>
///   <item>The pointer returned by <c>cactus_last_error</c> is owned by the engine and is only copied, never freed.</item>
///   <item>The engine never hands ownership of memory to the caller, so no native free function is needed.</item>
/// </list>
/// </remarks>
internal static class NativeMemoryManager
{
    /// <summary>Encodes <paramref name="value"/> as null-terminated UTF-8, or returns <see langword="null"/> for a null string.</summary>
    /// <param name="value">The string to encode.</param>
    /// <returns>The encoded bytes, or <see langword="null"/>.</returns>
    public static byte[]? ToUtf8(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Strings passed to the native engine must not contain null characters.", nameof(value));
        }

        byte[] bytes = new byte[Encoding.UTF8.GetByteCount(value) + 1];
        Encoding.UTF8.GetBytes(value, 0, value.Length, bytes, 0);
        return bytes;
    }

    /// <summary>
    /// Reads the null-terminated UTF-8 string the engine wrote into <paramref name="buffer"/>,
    /// never reading past its capacity.
    /// </summary>
    /// <param name="buffer">The buffer to read.</param>
    /// <returns>The decoded string.</returns>
    public static string ReadUtf8(NativeBuffer buffer)
    {
        bool added = false;
        try
        {
            buffer.DangerousAddRef(ref added);
            IntPtr pointer = buffer.DangerousGetHandle();
            int length = 0;
            while (length < buffer.Capacity && Marshal.ReadByte(pointer, length) != 0)
            {
                length++;
            }

            byte[] bytes = new byte[length];
            Marshal.Copy(pointer, bytes, 0, length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            if (added)
            {
                buffer.DangerousRelease();
            }
        }
    }

    /// <summary>Copies the engine's last error message. Returns an empty string when there is none.</summary>
    /// <returns>The last error message.</returns>
    public static string LastError()
    {
        IntPtr pointer = NativeMethods.cactus_last_error();
        return pointer == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUTF8(pointer) ?? string.Empty;
    }
}
