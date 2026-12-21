using System.Text;
using System.Text.Json;

namespace NeedleNet.Models;

/// <summary>
/// A tool the model may call. The definition is passed to the engine as
/// <c>{"name", "description", "parameters", "triggers"}</c>, the raw schema form documented by Cactus.
/// </summary>
/// <remarks>
/// The engine only proposes calls; it never executes them. Running the tool and sending its result back with
/// <see cref="Runtime.INeedleEngine.SubmitToolResultsAsync"/> remains under application control.
/// </remarks>
public sealed class NeedleTool
{
    /// <summary>Initializes a new instance of the <see cref="NeedleTool"/> class.</summary>
    /// <param name="name">The tool name.</param>
    /// <param name="description">What the tool does.</param>
    /// <param name="parameters">A JSON Schema object describing the arguments.</param>
    /// <param name="triggers">Optional case-insensitive regular expressions that route matching requests to this tool.</param>
    public NeedleTool(string name, string description, JsonElement parameters, IReadOnlyList<string>? triggers = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(description);
        if (parameters.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Tool parameters must be a JSON Schema object.", nameof(parameters));
        }

        Name = name;
        Description = description;
        Parameters = parameters.Clone();
        Triggers = triggers ?? [];
    }

    /// <summary>Initializes a new instance of the <see cref="NeedleTool"/> class.</summary>
    /// <param name="name">The tool name.</param>
    /// <param name="description">What the tool does.</param>
    /// <param name="parametersJson">A JSON Schema object, as text, describing the arguments.</param>
    /// <param name="triggers">Optional case-insensitive regular expressions that route matching requests to this tool.</param>
    public NeedleTool(string name, string description, string parametersJson, IReadOnlyList<string>? triggers = null)
        : this(name, description, ParseSchema(parametersJson), triggers)
    {
    }

    /// <summary>Gets the tool name.</summary>
    public string Name { get; }

    /// <summary>Gets the tool description.</summary>
    public string Description { get; }

    /// <summary>Gets the JSON Schema object describing the arguments.</summary>
    public JsonElement Parameters { get; }

    /// <summary>Gets the trigger regular expressions.</summary>
    public IReadOnlyList<string> Triggers { get; }

    /// <summary>Serializes tool definitions into the JSON array passed to <c>cactus_init</c>.</summary>
    /// <param name="tools">The tools.</param>
    /// <returns>The JSON array.</returns>
    public static string ToJson(IEnumerable<NeedleTool> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartArray();
            foreach (NeedleTool tool in tools)
            {
                ArgumentNullException.ThrowIfNull(tool, nameof(tools));
                writer.WriteStartObject();
                writer.WriteString("name", tool.Name);
                writer.WriteString("description", tool.Description);
                writer.WritePropertyName("parameters");
                tool.Parameters.WriteTo(writer);
                if (tool.Triggers.Count > 0)
                {
                    writer.WriteStartArray("triggers");
                    foreach (string trigger in tool.Triggers)
                    {
                        writer.WriteStringValue(trigger);
                    }

                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static JsonElement ParseSchema(string parametersJson)
    {
        ArgumentNullException.ThrowIfNull(parametersJson);
        using JsonDocument document = JsonDocument.Parse(parametersJson);
        return document.RootElement.Clone();
    }
}

/// <summary>A call proposed by the model.</summary>
/// <param name="Name">The name of the tool to call.</param>
/// <param name="Arguments">The arguments, a JSON object constrained by the tool's schema.</param>
public sealed record NeedleFunctionCall(string Name, JsonElement Arguments);
