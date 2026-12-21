using System.Text.Json.Nodes;
using NeedleNet.Models;

namespace NeedleNet.Runtime;

/// <summary>
/// A loaded Needle 3 model with its own system facts, toolset and conversation.
/// </summary>
/// <remarks>
/// Native inference is synchronous and cannot be interrupted. Cancellation tokens cancel an operation only
/// while it waits for the engine; once a native call has started it runs to completion.
/// </remarks>
public interface INeedleEngine : IDisposable, IAsyncDisposable
{
    /// <summary>Gets the full path of the loaded model.</summary>
    string ModelPath { get; }

    /// <summary>Gets the tools currently declared to the model.</summary>
    IReadOnlyList<NeedleTool> Tools { get; }

    /// <summary>Runs one conversation turn with the current toolset.</summary>
    /// <param name="prompt">The user request.</param>
    /// <param name="cancellationToken">Cancels the request while it is queued.</param>
    /// <returns>The model's response.</returns>
    Task<NeedleResult> CompleteAsync(string prompt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs one conversation turn with <paramref name="tools"/>. If the toolset differs from the current one,
    /// the engine is re-initialized with the new tools and the conversation is cleared first, because Cactus
    /// binds one toolset per session.
    /// </summary>
    /// <param name="prompt">The user request.</param>
    /// <param name="tools">The tools the model may call.</param>
    /// <param name="cancellationToken">Cancels the request while it is queued.</param>
    /// <returns>The model's response.</returns>
    Task<NeedleResult> CompleteAsync(string prompt, IReadOnlyList<NeedleTool> tools, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends the results of the calls proposed in the previous turn, one entry per call in call order,
    /// and returns the model's next response. The application executes the tools; the engine never does.
    /// </summary>
    /// <param name="results">One JSON value per proposed call.</param>
    /// <param name="cancellationToken">Cancels the request while it is queued.</param>
    /// <returns>The model's response.</returns>
    Task<NeedleResult> SubmitToolResultsAsync(IReadOnlyList<JsonNode?> results, CancellationToken cancellationToken = default);

    /// <summary>Computes the model's text embedding for <paramref name="text"/>.</summary>
    /// <param name="text">The text to embed.</param>
    /// <param name="cancellationToken">Cancels the request while it is queued.</param>
    /// <returns>The embedding vector.</returns>
    Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken = default);

    /// <summary>Clears the conversation while keeping the system facts and tools.</summary>
    /// <param name="cancellationToken">Cancels the request while it is queued.</param>
    /// <returns>A task that completes when the conversation is cleared.</returns>
    Task ResetAsync(CancellationToken cancellationToken = default);
}
