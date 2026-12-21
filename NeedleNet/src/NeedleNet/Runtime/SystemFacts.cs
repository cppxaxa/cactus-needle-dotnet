using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NeedleNet.Runtime;

/// <summary>
/// Adds the local <c>date:</c> fact to a system prompt, following the official Python client
/// (<c>cactus/agent/grounding.py</c>, <c>_with_date_fact</c>).
/// </summary>
internal static partial class SystemFacts
{
    public static string WithDateFact(string? system, DateTime now)
    {
        system ??= string.Empty;
        string stamp = now.ToString("yyyy-MM-dd ddd HH:mm", CultureInfo.InvariantCulture);

        if (system.TrimStart().StartsWith('{'))
        {
            JsonDocument document;
            try
            {
                document = JsonDocument.Parse(system);
            }
            catch (JsonException)
            {
                return system;
            }

            using (document)
            {
                JsonElement facts = document.RootElement;
                if (facts.ValueKind != JsonValueKind.Object
                    || facts.EnumerateObject().Any(p => string.Equals(p.Name, "date", StringComparison.OrdinalIgnoreCase))
                    || DateFactRegex().IsMatch(system))
                {
                    return system;
                }

                using MemoryStream stream = new();
                using (Utf8JsonWriter writer = new(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                {
                    writer.WriteStartObject();
                    writer.WriteString("date", stamp);
                    foreach (JsonProperty property in facts.EnumerateObject())
                    {
                        property.WriteTo(writer);
                    }

                    writer.WriteEndObject();
                }

                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        if (DateFactRegex().IsMatch(system))
        {
            return system;
        }

        return "date: " + stamp + (string.IsNullOrWhiteSpace(system) ? string.Empty : "; " + system);
    }

    [GeneratedRegex(@"(?<![A-Za-z])date:|\d{4}-\d{2}-\d{2}")]
    private static partial Regex DateFactRegex();
}
