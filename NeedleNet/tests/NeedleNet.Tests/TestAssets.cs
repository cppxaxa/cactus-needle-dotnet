using NeedleNet.Native;

namespace NeedleNet.Tests;

/// <summary>Locates the Needle 3 weights and the native library, or skips the calling test.</summary>
internal static class TestAssets
{
    public static string RequireModel()
    {
        string? fromEnvironment = Environment.GetEnvironmentVariable("NEEDLE_MODEL_PATH");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && File.Exists(fromEnvironment))
        {
            return fromEnvironment;
        }

        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "models", "needle3.cact");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        Assert.Skip("models/needle3.cact not found; run native/fetch-runtime.ps1 (or .sh) or set NEEDLE_MODEL_PATH.");
        return string.Empty;
    }

    public static void RequireNativeLibrary()
    {
        string? fromEnvironment = Environment.GetEnvironmentVariable("CACTUS_LIB_PATH");
        string[] candidates =
        [
            .. string.IsNullOrWhiteSpace(fromEnvironment) ? Array.Empty<string>() : [fromEnvironment],
            Path.Combine(AppContext.BaseDirectory, "runtimes", System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, "native", NativeRuntime.LibraryFileName),
            Path.Combine(AppContext.BaseDirectory, NativeRuntime.LibraryFileName),
        ];

        if (!candidates.Any(File.Exists))
        {
            Assert.Skip($"{NativeRuntime.LibraryFileName} not found; run native/fetch-runtime.ps1 (or .sh) or set CACTUS_LIB_PATH.");
        }
    }
}
