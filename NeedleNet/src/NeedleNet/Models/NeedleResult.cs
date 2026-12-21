using System.Text.Json;

namespace NeedleNet.Models;

/// <summary>The kind of answer the model gave, from the envelope's <c>type</c> field.</summary>
public enum NeedleResponseType
{
    /// <summary>The engine returned a type this binding does not recognize; see <see cref="NeedleResult.TypeName"/>.</summary>
    Unknown = 0,

    /// <summary>The model wants tool calls. An empty <see cref="NeedleResult.FunctionCalls"/> list is a refusal.</summary>
    Call,

    /// <summary>The loop is finished, or the model asks the user to clarify (see <see cref="NeedleResult.Reasoning"/>).</summary>
    Respond,
}

/// <summary>
/// The result of one Needle 3 turn: the JSON envelope returned by <c>cactus_complete</c>.
/// </summary>
/// <remarks>
/// Needle 3 is a tool-calling and extraction model, not a chat model: it does not write free-form answers.
/// Its output is a set of proposed <see cref="FunctionCalls"/> plus a short <see cref="Reasoning"/> string.
/// </remarks>
public sealed class NeedleResult
{
    private NeedleResult(string rawJson, int generatedTokens)
    {
        RawJson = rawJson;
        GeneratedTokens = generatedTokens;
    }

    /// <summary>Gets the raw JSON envelope returned by the engine.</summary>
    public string RawJson { get; }

    /// <summary>Gets the number of tokens generated, as returned by <c>cactus_complete</c>.</summary>
    public int GeneratedTokens { get; }

    /// <summary>Gets the kind of answer.</summary>
    public NeedleResponseType Type { get; private init; }

    /// <summary>Gets the raw <c>type</c> value.</summary>
    public string? TypeName { get; private init; }

    /// <summary>Gets a value indicating whether the turn completed. It is false, for example, when the token budget ran out.</summary>
    public bool Success { get; private init; }

    /// <summary>Gets the error message reported in the envelope, if any.</summary>
    public string? Error { get; private init; }

    /// <summary>Gets the error code reported in the envelope, for example <c>truncated</c>.</summary>
    public string? ErrorCode { get; private init; }

    /// <summary>Gets the engine's <c>reason</c> field, for example <c>runtime_failure</c>.</summary>
    public string? Reason { get; private init; }

    /// <summary>Gets the calls the model proposes. Arguments are grammar-constrained to the tool schema.</summary>
    public IReadOnlyList<NeedleFunctionCall> FunctionCalls { get; private init; } = [];

    /// <summary>Gets the calls the engine withheld because of low confidence or a rule that doubts them.</summary>
    public IReadOnlyList<NeedleFunctionCall> SuppressedCalls { get; private init; } = [];

    /// <summary>Gets the model's short derivation of each argument from the request.</summary>
    public string? Reasoning { get; private init; }

    /// <summary>
    /// Gets the free text the engine returned for this turn. Needle 3 produces no other prose, so this is
    /// <see cref="Reasoning"/>, or an empty string.
    /// </summary>
    public string Text => Reasoning ?? string.Empty;

    /// <summary>Gets the calibrated confidence score in [0, 1], if reported.</summary>
    public double? Confidence { get; private init; }

    /// <summary>Gets the prefill throughput in tokens per second, if reported.</summary>
    public double? PrefillTokensPerSecond { get; private init; }

    /// <summary>Gets the decode throughput in tokens per second, if reported.</summary>
    public double? DecodeTokensPerSecond { get; private init; }

    /// <summary>Gets the engine's peak memory use in megabytes, if reported.</summary>
    public double? PeakRamMegabytes { get; private init; }

    /// <summary>Gets the engine's <c>validation</c> report (ungrounded arguments, negation, rules), if present.</summary>
    public JsonElement? Validation { get; private init; }

    /// <summary>Gets a value indicating whether the token budget ran out before the answer was complete.</summary>
    public bool IsTruncated => string.Equals(ErrorCode, "truncated", StringComparison.Ordinal);

    /// <summary>Parses an engine envelope.</summary>
    /// <param name="json">The JSON envelope.</param>
    /// <param name="generatedTokens">The value returned by <c>cactus_complete</c>.</param>
    /// <returns>The parsed result.</returns>
    /// <exception cref="NeedleException">The envelope is not valid JSON.</exception>
    public static NeedleResult Parse(string json, int generatedTokens)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new NeedleException(NeedleErrorKind.InferenceFailed, $"The engine returned an unparseable response: {ex.Message}", innerException: ex);
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new NeedleException(NeedleErrorKind.InferenceFailed, "The engine response is not a JSON object.");
            }

            string? type = GetString(root, "type");
            return new NeedleResult(json, generatedTokens)
            {
                TypeName = type,
                Type = type switch
                {
                    "call" => NeedleResponseType.Call,
                    "respond" => NeedleResponseType.Respond,
                    _ => NeedleResponseType.Unknown,
                },
                Success = root.TryGetProperty("success", out JsonElement success) && success.ValueKind == JsonValueKind.True,
                Error = GetString(root, "error"),
                ErrorCode = GetString(root, "error_code"),
                Reason = GetString(root, "reason"),
                FunctionCalls = GetCalls(root, "function_calls"),
                SuppressedCalls = GetCalls(root, "suppressed_calls"),
                Reasoning = GetString(root, "reasoning"),
                Confidence = GetDouble(root, "confidence"),
                PrefillTokensPerSecond = GetDouble(root, "prefill_tps"),
                DecodeTokensPerSecond = GetDouble(root, "decode_tps"),
                PeakRamMegabytes = GetDouble(root, "peak_ram_mb"),
                Validation = root.TryGetProperty("validation", out JsonElement validation) && validation.ValueKind == JsonValueKind.Object
                    ? validation.Clone()
                    : null,
            };
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static double? GetDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static JsonElement EmptyObject()
    {
        using JsonDocument document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static NeedleFunctionCall[] GetCalls(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement calls) || calls.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        List<NeedleFunctionCall> result = [];
        foreach (JsonElement call in calls.EnumerateArray())
        {
            if (call.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            string callName = GetString(call, "name") ?? string.Empty;
            JsonElement arguments = call.TryGetProperty("arguments", out JsonElement value) && value.ValueKind == JsonValueKind.Object
                ? value.Clone()
                : EmptyObject();
            result.Add(new NeedleFunctionCall(callName, arguments));
        }

        return [.. result];
    }
}
