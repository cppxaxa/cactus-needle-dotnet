using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeedleNet;
using NeedleNet.Models;
using NeedleNet.Runtime;

namespace NeedleNet.ConsoleApp;

/// <summary>Interactive Needle 3 demo that runs inference in-process through the native Cactus engine.</summary>
internal static class Program
{
    private const string ModelFileName = "needle3.cact";
    private const string ModelEnvironmentVariable = "NEEDLE_MODEL_PATH";
    private const int MaxToolSteps = 4;

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("Needle 3 .NET Demo");
        Console.WriteLine();

        string? modelArgument = GetOption(args, "--model");
        string? libraryArgument = GetOption(args, "--lib");
        bool noTools = args.Contains("--no-tools", StringComparer.Ordinal);
        bool showRaw = args.Contains("--raw", StringComparer.Ordinal);

        string? modelPath = LocateModel(modelArgument);
        if (modelPath is null)
        {
            Console.Error.WriteLine(
                $"Model not found. Pass --model <path>, set {ModelEnvironmentVariable}, or run native/fetch-runtime.ps1 " +
                $"to download models/{ModelFileName}.");
            return 2;
        }

        using CancellationTokenSource shutdown = new();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            shutdown.Cancel();
        };

        NeedleOptions options = new()
        {
            ModelPath = modelPath,
            NativeLibraryPath = libraryArgument,
            Tools = noTools ? [] : DemoTools.All,
            AddDateFact = true,
            Stateless = true,
        };

        NeedleEngine engine;
        try
        {
            Console.WriteLine("Loading native runtime...");
            Console.WriteLine("Loading model...");
            engine = await NeedleEngine.LoadAsync(options, shutdown.Token).ConfigureAwait(false);
        }
        catch (NeedleException ex)
        {
            Console.Error.WriteLine($"Failed to load Needle 3 ({ex.Kind}): {ex.Message}");
            return 1;
        }
        catch (OperationCanceledException)
        {
            return 130;
        }

        await using (engine.ConfigureAwait(false))
        {
            Console.WriteLine("Model loaded successfully.");
            Console.WriteLine($"  model:   {engine.ModelPath}");
            Console.WriteLine($"  runtime: {engine.NativeLibraryPath}");
            Console.WriteLine($"  tools:   {(engine.Tools.Count == 0 ? "(none: Needle 3 will return empty calls)" : string.Join(", ", engine.Tools.Select(t => t.Name)))}");
            Console.WriteLine();
            Console.WriteLine("Needle 3 is a tool-calling model: it answers with proposed function calls, which this demo");
            Console.WriteLine("executes itself (with simulated data) and sends back. Commands: /raw toggles JSON, exit quits.");
            Console.WriteLine();
            Console.WriteLine("Enter prompt (or 'exit'):");

            while (!shutdown.IsCancellationRequested)
            {
                Console.WriteLine();
                Console.Write("You: ");
                string? prompt = Console.ReadLine();
                if (prompt is null || shutdown.IsCancellationRequested)
                {
                    break;
                }

                prompt = prompt.Trim();
                if (prompt.Length == 0)
                {
                    continue;
                }

                if (prompt.Equals("exit", StringComparison.OrdinalIgnoreCase) || prompt.Equals("quit", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }

                if (prompt.Equals("/raw", StringComparison.OrdinalIgnoreCase))
                {
                    showRaw = !showRaw;
                    Console.WriteLine($"Raw JSON {(showRaw ? "on" : "off")}.");
                    continue;
                }

                try
                {
                    await RunTurnAsync(engine, prompt, showRaw, shutdown.Token).ConfigureAwait(false);
                }
                catch (NeedleException ex)
                {
                    Console.WriteLine($"Needle error ({ex.Kind}): {ex.Message}");
                    await engine.ResetAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            Console.WriteLine();
            Console.WriteLine("Shutting down...");
        }

        return 0;
    }

    private static async Task RunTurnAsync(NeedleEngine engine, string prompt, bool showRaw, CancellationToken cancellationToken)
    {
        NeedleResult result = await engine.CompleteAsync(prompt, cancellationToken).ConfigureAwait(false);

        for (int step = 0; ; step++)
        {
            Print(result, showRaw);
            if (result.Type != NeedleResponseType.Call || result.FunctionCalls.Count == 0 || step >= MaxToolSteps)
            {
                return;
            }

            // The application, not the engine, executes the proposed calls.
            List<JsonNode?> outputs = [.. result.FunctionCalls.Select(DemoTools.Execute)];
            foreach ((NeedleFunctionCall call, JsonNode? output) in result.FunctionCalls.Zip(outputs))
            {
                Console.WriteLine($"  [app ran {call.Name} -> {output?.ToJsonString()}]");
            }

            result = await engine.SubmitToolResultsAsync(outputs, cancellationToken).ConfigureAwait(false);
        }
    }

    private static void Print(NeedleResult result, bool showRaw)
    {
        if (showRaw)
        {
            Console.WriteLine($"  raw: {result.RawJson}");
        }

        if (!result.Success)
        {
            Console.WriteLine($"Needle: (incomplete: {result.ErrorCode ?? "error"}) {result.Error}");
            return;
        }

        if (result.FunctionCalls.Count > 0)
        {
            string calls = string.Join(", ", result.FunctionCalls.Select(c => $"{c.Name}({c.Arguments.GetRawText()})"));
            Console.WriteLine($"Needle: call {calls}  [confidence {result.Confidence:0.00}]");
        }
        else if (result.SuppressedCalls.Count > 0)
        {
            string calls = string.Join(", ", result.SuppressedCalls.Select(c => $"{c.Name}({c.Arguments.GetRawText()})"));
            Console.WriteLine($"Needle: unsure, would call {calls}  [confidence {result.Confidence:0.00}] - confirm before running.");
        }
        else if (result.Type == NeedleResponseType.Call)
        {
            Console.WriteLine("Needle: (no tool fits this request)");
        }

        if (!string.IsNullOrWhiteSpace(result.Text))
        {
            Console.WriteLine($"        {result.Text}");
        }
    }

    private static string? LocateModel(string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            // Returned as-is so that a wrong path produces the engine's ModelNotFound error.
            return explicitPath;
        }

        string? fromEnvironment = Environment.GetEnvironmentVariable(ModelEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            return fromEnvironment;
        }

        foreach (string start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
        {
            for (DirectoryInfo? directory = new(start); directory is not null; directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "models", ModelFileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static string? GetOption(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}

/// <summary>Tools offered to the model. Their implementations are simulated and run by the application.</summary>
internal static class DemoTools
{
    public static readonly NeedleTool[] All =
    [
        new(
            "get_weather",
            "Gets weather information for a city",
            """{"type":"object","properties":{"city":{"type":"string","description":"The city name"}},"required":["city"]}"""),
        new(
            "set_timer",
            "Starts a countdown timer",
            """{"type":"object","properties":{"minutes":{"type":"integer","description":"Duration in minutes"},"label":{"type":"string"}},"required":["minutes"]}"""),
    ];

    public static JsonNode? Execute(NeedleFunctionCall call)
    {
        JsonElement arguments = call.Arguments;
        switch (call.Name)
        {
            case "get_weather":
                string city = arguments.TryGetProperty("city", out JsonElement c) ? c.GetString() ?? "unknown" : "unknown";
                int seed = city.Sum(ch => char.ToLowerInvariant(ch)) % 25;
                return new JsonObject { ["city"] = city, ["temp_c"] = 5 + seed, ["sky"] = seed % 2 == 0 ? "clear" : "cloudy" };

            case "set_timer":
                int minutes = arguments.TryGetProperty("minutes", out JsonElement m) && m.TryGetInt32(out int value) ? value : 0;
                return new JsonObject { ["started"] = true, ["minutes"] = minutes };

            default:
                return new JsonObject { ["error"] = $"unknown tool: {call.Name}" };
        }
    }
}
