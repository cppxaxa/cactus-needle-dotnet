using System.Text.Json;
using System.Text.Json.Nodes;
using NeedleNet.Models;
using NeedleNet.Native;

namespace NeedleNet.Runtime;

/// <summary>
/// Runs Cactus Needle 3 in-process through the official native engine.
/// </summary>
/// <remarks>
/// <para>
/// The Cactus engine is a process-wide singleton. Several <see cref="NeedleEngine"/> instances may exist at
/// once, even with different model files: each keeps its own system facts, tools and conversation, and the
/// runtime restores the right state (reloading weights, re-initializing and replaying the conversation) when
/// another instance runs. All native calls are serialized on one dedicated thread, so concurrent calls are
/// safe but run one at a time, and switching between instances costs a re-initialization.
/// </para>
/// <para>
/// Disposing an engine frees its native output buffer and clears its native conversation. The weights
/// stay resident until the process exits because the C ABI has no unload function.
/// </para>
/// </remarks>
public sealed class NeedleEngine : INeedleEngine
{
    private readonly NativeRuntime _runtime;
    private readonly NativeSession _session;
    private readonly NeedleOptions _options;
    private readonly string? _baseSystemPrompt;
    private volatile IReadOnlyList<NeedleTool> _tools;
    private int _disposed;

    private NeedleEngine(NativeRuntime runtime, NativeSession session, NeedleOptions options, IReadOnlyList<NeedleTool> tools, int prefixTokens)
    {
        _runtime = runtime;
        _session = session;
        _options = options;
        _baseSystemPrompt = options.SystemPrompt;
        _tools = tools;
        PrefixTokens = prefixTokens;
    }

    /// <inheritdoc />
    public string ModelPath => _session.ModelPath;

    /// <summary>Gets the path of the Cactus native library in use.</summary>
    public string NativeLibraryPath => _runtime.LibraryPath ?? string.Empty;

    /// <summary>Gets the number of prompt tokens <c>cactus_init</c> produced for the system facts and tools.</summary>
    public int PrefixTokens { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<NeedleTool> Tools => _tools;

    internal NativeSession Session => _session;

    /// <summary>Loads the native runtime and the model, and initializes the engine.</summary>
    /// <param name="options">The load options.</param>
    /// <returns>The loaded engine.</returns>
    /// <exception cref="NeedleException">The native library or model could not be loaded or initialized.</exception>
    public static NeedleEngine Load(NeedleOptions options) =>
        LoadAsync(options, CancellationToken.None).GetAwaiter().GetResult();

    /// <summary>Loads the native runtime and the model, and initializes the engine.</summary>
    /// <param name="options">The load options.</param>
    /// <param name="cancellationToken">Cancels the load while it waits for the engine.</param>
    /// <returns>The loaded engine.</returns>
    /// <exception cref="NeedleException">The native library or model could not be loaded or initialized.</exception>
    public static async Task<NeedleEngine> LoadAsync(NeedleOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        string modelPath = Path.GetFullPath(options.ModelPath);
        if (!File.Exists(modelPath))
        {
            throw new NeedleException(NeedleErrorKind.ModelNotFound, $"The model file '{modelPath}' was not found.");
        }

        NativeRuntime runtime = NativeRuntime.Instance;
        runtime.EnsureLibraryLoaded(options.NativeLibraryPath);

        IReadOnlyList<NeedleTool> tools = [.. options.Tools];
        NeedleOptions snapshot = new()
        {
            ModelPath = modelPath,
            NativeLibraryPath = options.NativeLibraryPath,
            SystemPrompt = options.SystemPrompt,
            AddDateFact = options.AddDateFact,
            Tools = tools,
            Threads = options.Threads,
            MaxNewTokens = options.MaxNewTokens,
            OutputBufferSize = options.OutputBufferSize,
            Stateless = options.Stateless,
        };

        NativeSession session = new(
            modelPath,
            snapshot.Threads,
            ComputeSystemPrompt(snapshot.SystemPrompt, snapshot.AddDateFact),
            NeedleTool.ToJson(tools),
            snapshot.OutputBufferSize);

        try
        {
            int prefixTokens = await runtime
                .InvokeAsync(() => runtime.Activate(session, forceInit: true), cancellationToken)
                .ConfigureAwait(false);
            return new NeedleEngine(runtime, session, snapshot, tools, prefixTokens);
        }
        catch
        {
            await ReleaseAsync(runtime, session).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc />
    public Task<NeedleResult> CompleteAsync(string prompt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ThrowIfDisposed();
        return RunAsync(
            () =>
            {
                if (_options.Stateless)
                {
                    ResetCore();
                }

                return Turn(prompt);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<NeedleResult> CompleteAsync(string prompt, IReadOnlyList<NeedleTool> tools, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(tools);
        ThrowIfDisposed();

        IReadOnlyList<NeedleTool> snapshot = [.. tools];
        string toolsJson = NeedleTool.ToJson(snapshot);
        return RunAsync(
            () =>
            {
                if (!string.Equals(toolsJson, _session.ToolsJson, StringComparison.Ordinal))
                {
                    _session.ToolsJson = toolsJson;
                    _session.History.Clear();
                    _session.SystemPrompt = ComputeSystemPrompt(_baseSystemPrompt, _options.AddDateFact);
                    PrefixTokens = _runtime.Activate(_session, forceInit: true);
                    _tools = snapshot;
                }
                else if (_options.Stateless)
                {
                    ResetCore();
                }

                return Turn(prompt);
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<NeedleResult> SubmitToolResultsAsync(IReadOnlyList<JsonNode?> results, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        ThrowIfDisposed();

        JsonArray array = [.. results.Select(node => node?.DeepClone())];
        string input = array.ToJsonString();
        return RunAsync(() => Turn(input), cancellationToken);
    }

    /// <inheritdoc />
    public Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ThrowIfDisposed();
        return RunAsync(() => _runtime.Embed(_session, text), cancellationToken);
    }

    /// <inheritdoc />
    public Task ResetAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return RunAsync(
            () =>
            {
                ResetCore();
                return true;
            },
            cancellationToken);
    }

    /// <summary>Gets the <c>cactus_models</c> bit mask of model kinds loaded in the engine (1 = text, 2 = speech, 4 = vision).</summary>
    /// <param name="cancellationToken">Cancels the request while it is queued.</param>
    /// <returns>The bit mask.</returns>
    public Task<int> GetLoadedModelKindsAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return RunAsync(NativeRuntime.LoadedModels, cancellationToken);
    }

    /// <summary>
    /// Marks the engine as disposed and schedules release of its native buffer and conversation.
    /// Queued operations that have not started fail with <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _session.MarkDisposed();
            _ = ReleaseAsync(_runtime, _session);
        }
    }

    /// <summary>
    /// Marks the engine as disposed and waits until its native buffer and conversation have been released.
    /// </summary>
    /// <returns>A task that completes when the native resources are released.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _session.MarkDisposed();
            await ReleaseAsync(_runtime, _session).ConfigureAwait(false);
        }
    }

    private static string? ComputeSystemPrompt(string? systemPrompt, bool addDateFact) =>
        addDateFact ? SystemFacts.WithDateFact(systemPrompt, DateTime.Now) : systemPrompt;

    private static Task<bool> ReleaseAsync(NativeRuntime runtime, NativeSession session) =>
        runtime.InvokeAsync(
            () =>
            {
                runtime.Release(session);
                return true;
            },
            CancellationToken.None);

    private Task<T> RunAsync<T>(Func<T> operation, CancellationToken cancellationToken) =>
        _runtime.InvokeAsync(operation, cancellationToken);

    // Native thread only.
    private NeedleResult Turn(string input)
    {
        (string json, int tokens) = _runtime.Complete(_session, input, _options.MaxNewTokens);
        return NeedleResult.Parse(json, tokens);
    }

    // Native thread only.
    private void ResetCore()
    {
        string? system = ComputeSystemPrompt(_baseSystemPrompt, _options.AddDateFact);
        bool changed = !string.Equals(system, _session.SystemPrompt, StringComparison.Ordinal);
        _session.SystemPrompt = system;
        _runtime.Reset(_session, reinitialize: changed);
        if (changed)
        {
            PrefixTokens = _session.PrefixTokens;
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    /// <summary>Formats proposed calls as indented JSON, for display.</summary>
    /// <param name="calls">The calls.</param>
    /// <returns>A JSON array.</returns>
    public static string FormatCalls(IEnumerable<NeedleFunctionCall> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        JsonArray array = [];
        foreach (NeedleFunctionCall call in calls)
        {
            JsonNode item = new JsonObject
            {
                ["name"] = call.Name,
                ["arguments"] = JsonNode.Parse(call.Arguments.GetRawText()),
            };
            array.Add(item);
        }

        return array.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }
}
