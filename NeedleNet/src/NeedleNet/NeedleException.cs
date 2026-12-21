namespace NeedleNet;

/// <summary>
/// Identifies the category of a <see cref="NeedleException"/>.
/// </summary>
public enum NeedleErrorKind
{
    /// <summary>The error does not fit a more specific category.</summary>
    Unknown = 0,

    /// <summary>The Cactus native library (<c>libcactus</c>) could not be found.</summary>
    NativeLibraryNotFound,

    /// <summary>The native library was found but could not be loaded by the operating system.</summary>
    NativeLibraryLoadFailed,

    /// <summary>The native library does not export the <c>cactus_*</c> C ABI this binding requires.</summary>
    IncompatibleNativeLibrary,

    /// <summary>The model file could not be found.</summary>
    ModelNotFound,

    /// <summary><c>cactus_load</c> rejected the model file.</summary>
    InvalidModel,

    /// <summary><c>cactus_init</c> failed, for example because the tool definitions are not valid JSON.</summary>
    InitializationFailed,

    /// <summary><c>cactus_complete</c> or <c>cactus_embed</c> reported a failure.</summary>
    InferenceFailed,
}

/// <summary>
/// The exception thrown when the Cactus native runtime reports an error or cannot be used.
/// </summary>
public class NeedleException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="NeedleException"/> class.</summary>
    public NeedleException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="NeedleException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public NeedleException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="NeedleException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The exception that caused this error.</param>
    public NeedleException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="NeedleException"/> class.</summary>
    /// <param name="kind">The error category.</param>
    /// <param name="message">The error message.</param>
    /// <param name="nativeErrorCode">The negative return code reported by the native function, if any.</param>
    /// <param name="innerException">The exception that caused this error, if any.</param>
    public NeedleException(NeedleErrorKind kind, string message, int? nativeErrorCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        NativeErrorCode = nativeErrorCode;
    }

    /// <summary>Gets the error category.</summary>
    public NeedleErrorKind Kind { get; }

    /// <summary>Gets the negative return code reported by the native function, or <see langword="null"/>.</summary>
    public int? NativeErrorCode { get; }
}
