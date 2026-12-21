namespace NeedleNet.Models;

/// <summary>
/// Options for loading a Needle 3 model with <see cref="Runtime.NeedleEngine.Load(NeedleOptions)"/>.
/// </summary>
/// <remarks>
/// There is no layer-count option: the Cactus C ABI has no such parameter. Needle 3 depth is fixed when a
/// <c>.cact</c> archive is exported (for example <c>cactus build --layers N</c>), so choose depth by choosing
/// the model file.
/// </remarks>
public sealed class NeedleOptions
{
    /// <summary>The default value of <see cref="MaxNewTokens"/>, matching the official Python client.</summary>
    public const int DefaultMaxNewTokens = 512;

    /// <summary>The default value of <see cref="OutputBufferSize"/>, matching the official Python client.</summary>
    public const int DefaultOutputBufferSize = 64 * 1024;

    /// <summary>Gets or sets the path of the Needle 3 <c>.cact</c> archive. Required.</summary>
    public string ModelPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the path of the Cactus shared library (<c>libcactus.dll</c>, <c>.so</c> or <c>.dylib</c>).
    /// When <see langword="null"/>, the <c>CACTUS_LIB_PATH</c> environment variable,
    /// <c>runtimes/&lt;rid&gt;/native/</c> and the application directory are probed.
    /// The library is loaded once per process.
    /// </summary>
    public string? NativeLibraryPath { get; set; }

    /// <summary>
    /// Gets or sets the system facts passed to <c>cactus_init</c>, as <c>key: value</c> pairs joined by <c>; </c>
    /// or as a JSON object. Needle treats these as facts about the environment, not as instructions.
    /// </summary>
    public string? SystemPrompt { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a <c>date: yyyy-MM-dd ddd HH:mm</c> fact for the local time is
    /// prepended to <see cref="SystemPrompt"/> when it carries no date, so relative dates such as "tomorrow"
    /// can resolve. This mirrors the official Python client's <c>auto_date</c> option. Defaults to <see langword="false"/>.
    /// </summary>
    public bool AddDateFact { get; set; }

    /// <summary>
    /// Gets or sets the tools the model may call. Needle 3 is a tool-calling model: with no tools, every
    /// turn returns an empty call.
    /// </summary>
    public IReadOnlyList<NeedleTool> Tools { get; set; } = [];

    /// <summary>
    /// Gets or sets the number of CPU threads the engine uses, or 0 for the automatic count.
    /// Passed to <c>cactus_set_threads</c> before the weights are loaded.
    /// </summary>
    public int Threads { get; set; }

    /// <summary>Gets or sets the maximum number of tokens generated per turn.</summary>
    public int MaxNewTokens { get; set; } = DefaultMaxNewTokens;

    /// <summary>
    /// Gets or sets the initial size, in bytes, of the native buffer that receives each JSON response.
    /// The buffer grows automatically when the engine reports that it is too small.
    /// </summary>
    public int OutputBufferSize { get; set; } = DefaultOutputBufferSize;

    /// <summary>
    /// Gets or sets a value indicating whether the conversation is reset before every
    /// <see cref="Runtime.INeedleEngine.CompleteAsync(string, CancellationToken)"/> call, so that independent
    /// prompts do not influence each other. Tool results submitted with
    /// <see cref="Runtime.INeedleEngine.SubmitToolResultsAsync"/> still continue the current turn.
    /// </summary>
    public bool Stateless { get; set; }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(ModelPath))
        {
            throw new ArgumentException("A model path is required.", nameof(ModelPath));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(Threads, nameof(Threads));
        ArgumentOutOfRangeException.ThrowIfLessThan(MaxNewTokens, 1, nameof(MaxNewTokens));
        ArgumentOutOfRangeException.ThrowIfLessThan(OutputBufferSize, 256, nameof(OutputBufferSize));
        ArgumentNullException.ThrowIfNull(Tools, nameof(Tools));
    }
}
