using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using NeedleNet.Runtime;

namespace NeedleNet.Native;

/// <summary>
/// Conversation state that <see cref="NativeRuntime"/> can restore into the process-wide engine.
/// </summary>
/// <remarks>
/// Every member except <see cref="IsDisposed"/> is read and written only on the runtime's native thread.
/// </remarks>
internal sealed class NativeSession
{
    private volatile bool _disposed;

    public NativeSession(string modelPath, int threads, string? systemPrompt, string toolsJson, int outputBufferSize)
    {
        ModelPath = modelPath;
        Threads = threads;
        SystemPrompt = systemPrompt;
        ToolsJson = toolsJson;
        Buffer = NativeBuffer.Allocate(outputBufferSize);
    }

    public string ModelPath { get; }

    public int Threads { get; }

    public string? SystemPrompt { get; set; }

    public string ToolsJson { get; set; }

    public int PrefixTokens { get; set; }

    /// <summary>Turns accepted by the engine since the last init or reset, replayed when the session is restored.</summary>
    public List<(string Input, int MaxNewTokens)> History { get; } = [];

    public NativeBuffer Buffer { get; private set; }

    public bool IsDisposed => _disposed;

    public void MarkDisposed() => _disposed = true;

    public void GrowBuffer(int capacity)
    {
        NativeBuffer replacement = NativeBuffer.Allocate(capacity);
        Buffer.Dispose();
        Buffer = replacement;
    }

    public void ReleaseBuffer() => Buffer.Dispose();
}

/// <summary>
/// Owns the process-wide Cactus engine: locates and loads <c>libcactus</c>, and executes every native call
/// on one dedicated thread.
/// </summary>
/// <remarks>
/// The Cactus C ABI keeps one global model, one system prompt/toolset and one conversation per process, and
/// provides no handles, no locking and no unload function. This class therefore:
/// <list type="bullet">
///   <item>serializes all native calls on a single dedicated thread, which also keeps blocking inference off
///   the .NET thread pool;</item>
///   <item>tracks which <see cref="NativeSession"/> currently owns the engine and, when another session runs,
///   restores it by reloading its weights if needed, calling <c>cactus_init</c> and replaying its history
///   (the same strategy the official Python client uses);</item>
///   <item>keeps the native library loaded for the lifetime of the process.</item>
/// </list>
/// </remarks>
internal sealed partial class NativeRuntime
{
    private const string LibraryPathEnvironmentVariable = "CACTUS_LIB_PATH";

    private readonly BlockingCollection<Action> _queue = [];
    private readonly Lock _libraryLock = new();
    private IntPtr _library;
    private string? _libraryPath;

    // Engine state, accessed only on the native thread.
    private string? _loadedModelPath;
    private int _loadedThreads;
    private NativeSession? _active;

    static NativeRuntime()
    {
        NativeLibrary.SetDllImportResolver(typeof(NativeMethods).Assembly, ResolveLibrary);
    }

    private NativeRuntime()
    {
        Thread thread = new(ProcessQueue)
        {
            IsBackground = true,
            Name = "Cactus native engine",
        };
        thread.Start();
    }

    /// <summary>Gets the process-wide runtime.</summary>
    public static NativeRuntime Instance { get; } = new();

    /// <summary>Gets the platform-specific file name of the Cactus shared library.</summary>
    public static string LibraryFileName =>
        OperatingSystem.IsWindows() ? "libcactus.dll"
        : OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? "libcactus.dylib"
        : "libcactus.so";

    /// <summary>Gets the path of the loaded native library, or <see langword="null"/> before it is loaded.</summary>
    public string? LibraryPath
    {
        get
        {
            lock (_libraryLock)
            {
                return _libraryPath;
            }
        }
    }

    /// <summary>
    /// Loads the native library once per process and verifies that it exports the required C ABI.
    /// </summary>
    /// <param name="explicitPath">A path supplied by the caller, or <see langword="null"/> to probe the default locations.</param>
    /// <returns>The full path of the loaded library.</returns>
    public string EnsureLibraryLoaded(string? explicitPath)
    {
        string? requested = null;
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            requested = Path.GetFullPath(explicitPath);
            if (!File.Exists(requested))
            {
                throw new NeedleException(
                    NeedleErrorKind.NativeLibraryNotFound,
                    $"The Cactus native library was not found at '{requested}'.");
            }
        }

        lock (_libraryLock)
        {
            if (_library != IntPtr.Zero)
            {
                if (requested is not null && !PathsEqual(requested, _libraryPath!))
                {
                    throw new NeedleException(
                        NeedleErrorKind.NativeLibraryLoadFailed,
                        $"The Cactus native library is already loaded from '{_libraryPath}'. The engine is a process-wide " +
                        $"singleton, so a second library ('{requested}') cannot be loaded into the same process.");
                }

                return _libraryPath!;
            }

            IReadOnlyList<string> candidates = requested is not null ? [requested] : GetProbePaths();
            string? path = candidates.FirstOrDefault(File.Exists);
            if (path is null)
            {
                throw new NeedleException(
                    NeedleErrorKind.NativeLibraryNotFound,
                    $"The Cactus native library ({LibraryFileName}) was not found. Run native/fetch-runtime.ps1 (or .sh), " +
                    $"set NeedleOptions.NativeLibraryPath, or set {LibraryPathEnvironmentVariable}. Searched:{Environment.NewLine}  " +
                    string.Join(Environment.NewLine + "  ", candidates));
            }

            IntPtr handle;
            try
            {
                handle = NativeLibrary.Load(path);
            }
            catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException)
            {
                string hint = OperatingSystem.IsWindows()
                    ? " On Windows, Smart App Control or another App Control policy can block unsigned DLLs; " +
                      "also check that the library matches the process architecture."
                    : " Check that the library matches the process architecture and C runtime (glibc or musl).";
                throw new NeedleException(
                    NeedleErrorKind.NativeLibraryLoadFailed,
                    $"The Cactus native library at '{path}' could not be loaded: {ex.Message}{hint}",
                    innerException: ex);
            }

            string[] missing = FindMissingExports(handle);
            if (missing.Length > 0)
            {
                NativeLibrary.Free(handle);
                throw new NeedleException(
                    NeedleErrorKind.IncompatibleNativeLibrary,
                    $"'{path}' does not export the Cactus 4 C ABI. Missing: {string.Join(", ", missing)}.");
            }

            _library = handle;
            _libraryPath = path;
            return path;
        }
    }

    /// <summary>Runs <paramref name="operation"/> on the native thread.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="operation">The operation to run.</param>
    /// <param name="cancellationToken">
    /// Cancels the operation only while it is still queued. A native call that has started cannot be interrupted.
    /// </param>
    /// <returns>A task that completes with the result of <paramref name="operation"/>.</returns>
    public Task<T> InvokeAsync<T>(Func<T> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        WorkItem<T> item = new(operation, cancellationToken);
        _queue.Add(item.Execute, CancellationToken.None);
        return item.Task;
    }

    /// <summary>Makes <paramref name="session"/> the engine's active session and returns its prefix token count.</summary>
    /// <remarks>Native thread only.</remarks>
    public int Activate(NativeSession session, bool forceInit = false)
    {
        ObjectDisposedException.ThrowIf(session.IsDisposed, typeof(NeedleEngine));

        if (!string.Equals(_loadedModelPath, session.ModelPath, StringComparison.Ordinal) || _loadedThreads != session.Threads)
        {
            LoadWeights(session);
        }

        if (forceInit || !ReferenceEquals(_active, session))
        {
            _active = null;
            byte[]? system = NativeMemoryManager.ToUtf8(session.SystemPrompt);
            byte[]? tools = NativeMemoryManager.ToUtf8(session.ToolsJson);
            int prefix = NativeMethods.cactus_init(system, tools, null);
            if (prefix < 0)
            {
                throw new NeedleException(
                    NeedleErrorKind.InitializationFailed,
                    Describe("cactus_init failed", prefix),
                    prefix);
            }

            session.PrefixTokens = prefix;
            foreach ((string input, int maxNewTokens) in session.History)
            {
                int code = NativeMethods.cactus_complete(
                    NativeMemoryManager.ToUtf8(input), IntPtr.Zero, 0, maxNewTokens, session.Buffer, session.Buffer.Capacity);
                if (code < 0)
                {
                    session.History.Clear();
                    throw new NeedleException(
                        NeedleErrorKind.InferenceFailed,
                        Describe("Restoring the conversation failed; the conversation was reset", code),
                        code);
                }
            }

            _active = session;
        }

        return session.PrefixTokens;
    }

    /// <summary>Runs one conversation turn for <paramref name="session"/>.</summary>
    /// <remarks>Native thread only.</remarks>
    /// <returns>The JSON envelope written by the engine and the number of generated tokens.</returns>
    public (string Json, int Tokens) Complete(NativeSession session, string input, int maxNewTokens)
    {
        Activate(session);
        byte[]? encoded = NativeMemoryManager.ToUtf8(input);

        int tokens = NativeMethods.cactus_complete(encoded, IntPtr.Zero, 0, maxNewTokens, session.Buffer, session.Buffer.Capacity);
        if (tokens < 0)
        {
            string error = NativeMemoryManager.LastError();
            Match needed = BytesNeededRegex().Match(error);
            if (!needed.Success
                || !int.TryParse(needed.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int size)
                || size <= session.Buffer.Capacity)
            {
                throw new NeedleException(NeedleErrorKind.InferenceFailed, Describe("cactus_complete failed", tokens, error), tokens);
            }

            // The engine ran the turn before discovering the buffer was too small, so the native conversation may
            // already contain it. Grow the buffer, rebuild the conversation from history and run the turn again.
            session.GrowBuffer(size + 1);
            Activate(session, forceInit: true);
            tokens = NativeMethods.cactus_complete(encoded, IntPtr.Zero, 0, maxNewTokens, session.Buffer, session.Buffer.Capacity);
            if (tokens < 0)
            {
                throw new NeedleException(NeedleErrorKind.InferenceFailed, Describe("cactus_complete failed", tokens), tokens);
            }
        }

        session.History.Add((input, maxNewTokens));
        return (NativeMemoryManager.ReadUtf8(session.Buffer), tokens);
    }

    /// <summary>Clears the conversation of <paramref name="session"/>.</summary>
    /// <remarks>Native thread only.</remarks>
    public void Reset(NativeSession session, bool reinitialize)
    {
        ObjectDisposedException.ThrowIf(session.IsDisposed, typeof(NeedleEngine));
        session.History.Clear();
        if (reinitialize)
        {
            Activate(session, forceInit: true);
        }
        else if (ReferenceEquals(_active, session))
        {
            NativeMethods.cactus_reset();
        }
    }

    /// <summary>Computes the embedding of <paramref name="text"/> with the session's model.</summary>
    /// <remarks>Native thread only.</remarks>
    public float[] Embed(NativeSession session, string text)
    {
        Activate(session);
        byte[]? encoded = NativeMemoryManager.ToUtf8(text);
        int dimension = NativeMethods.cactus_embed(encoded, IntPtr.Zero, 0, null, 0);
        if (dimension <= 0)
        {
            throw new NeedleException(NeedleErrorKind.InferenceFailed, Describe("cactus_embed failed", dimension), dimension);
        }

        float[] embedding = new float[dimension];
        int code = NativeMethods.cactus_embed(encoded, IntPtr.Zero, 0, embedding, dimension);
        if (code != dimension)
        {
            throw new NeedleException(NeedleErrorKind.InferenceFailed, Describe("cactus_embed failed", code), code);
        }

        return embedding;
    }

    /// <summary>Gets the <c>cactus_models</c> bit mask.</summary>
    /// <remarks>Native thread only.</remarks>
    public static int LoadedModels() => NativeMethods.cactus_models();

    /// <summary>
    /// Releases the session: clears its native conversation if it is active and frees its output buffer.
    /// The model weights stay resident because the C ABI has no unload function.
    /// </summary>
    /// <remarks>Native thread only.</remarks>
    public void Release(NativeSession session)
    {
        session.MarkDisposed();
        session.History.Clear();
        if (ReferenceEquals(_active, session))
        {
            _active = null;
            NativeMethods.cactus_reset();
        }

        session.ReleaseBuffer();
    }

    /// <summary>Returns the required <c>cactus_*</c> exports that <paramref name="library"/> lacks.</summary>
    /// <param name="library">A handle returned by <see cref="NativeLibrary.Load(string)"/>.</param>
    /// <returns>The missing export names.</returns>
    internal static string[] FindMissingExports(IntPtr library) =>
        [.. NativeMethods.RequiredExports.Where(name => !NativeLibrary.TryGetExport(library, name, out _))];

    private void LoadWeights(NativeSession session)
    {
        byte[] archive;
        try
        {
            archive = File.ReadAllBytes(session.ModelPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new NeedleException(NeedleErrorKind.ModelNotFound, $"The model file '{session.ModelPath}' was not found.", innerException: ex);
        }

        // Loading replaces the previous model and invalidates cactus_init state.
        _active = null;
        _loadedModelPath = null;
        NativeMethods.cactus_set_threads(session.Threads);
        int code = NativeMethods.cactus_load(archive, (ulong)archive.LongLength);
        if (code < 0)
        {
            throw new NeedleException(
                NeedleErrorKind.InvalidModel,
                Describe($"cactus_load rejected '{session.ModelPath}'", code),
                code);
        }

        _loadedModelPath = session.ModelPath;
        _loadedThreads = session.Threads;
    }

    private static string Describe(string operation, int code, string? error = null)
    {
        error ??= NativeMemoryManager.LastError();
        return string.IsNullOrEmpty(error)
            ? $"{operation} (code {code})."
            : $"{operation} (code {code}): {error}";
    }

    private static List<string> GetProbePaths()
    {
        List<string> paths = [];
        string? fromEnvironment = Environment.GetEnvironmentVariable(LibraryPathEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            paths.Add(Path.GetFullPath(fromEnvironment));
        }

        string baseDirectory = AppContext.BaseDirectory;
        foreach (string rid in GetRuntimeIdentifiers())
        {
            paths.Add(Path.Combine(baseDirectory, "runtimes", rid, "native", LibraryFileName));
        }

        paths.Add(Path.Combine(baseDirectory, LibraryFileName));
        return [.. paths.Distinct(StringComparer.Ordinal)];
    }

    private static IEnumerable<string> GetRuntimeIdentifiers()
    {
        yield return RuntimeInformation.RuntimeIdentifier;

        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
        yield return $"{os}-{arch}";
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(left, right, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!string.Equals(libraryName, NativeMethods.LibraryName, StringComparison.Ordinal))
        {
            return IntPtr.Zero;
        }

        lock (Instance._libraryLock)
        {
            return Instance._library;
        }
    }

    private void ProcessQueue()
    {
        foreach (Action item in _queue.GetConsumingEnumerable())
        {
            item();
        }
    }

    [GeneratedRegex(@"(\d+) bytes needed")]
    private static partial Regex BytesNeededRegex();

    private sealed class WorkItem<T>
    {
        private const int Pending = 0;
        private const int Running = 1;
        private const int Canceled = 2;

        private readonly Func<T> _operation;
        private readonly TaskCompletionSource<T> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly CancellationToken _cancellationToken;
        private readonly CancellationTokenRegistration _registration;
        private int _state;

        public WorkItem(Func<T> operation, CancellationToken cancellationToken)
        {
            _operation = operation;
            _cancellationToken = cancellationToken;
            if (cancellationToken.CanBeCanceled)
            {
                _registration = cancellationToken.Register(static state => ((WorkItem<T>)state!).Cancel(), this);
            }
        }

        public Task<T> Task => _completion.Task;

        public void Execute()
        {
            if (Interlocked.CompareExchange(ref _state, Running, Pending) != Pending)
            {
                return;
            }

            _registration.Dispose();
            try
            {
                _completion.TrySetResult(_operation());
            }
#pragma warning disable CA1031 // Every failure is forwarded to the awaiting caller.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                _completion.TrySetException(ex);
            }
        }

        private void Cancel()
        {
            if (Interlocked.CompareExchange(ref _state, Canceled, Pending) == Pending)
            {
                _completion.TrySetCanceled(_cancellationToken);
            }
        }
    }
}
