using System.Runtime.InteropServices;
using System.Text.Json;
using NeedleNet.Models;
using NeedleNet.Native;
using NeedleNet.Runtime;

namespace NeedleNet.Tests;

/// <summary>Tests that need neither the native library nor model weights.</summary>
public sealed class UnitTests
{
    private const string WeatherSchema = """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""";

    // A response captured from the real engine (Cactus 4.2.2, needle3.cact).
    private const string CallEnvelope =
        """{"type":"call","success":true,"error":null,"error_code":null,"reason":null,"function_calls":[{"name":"get_weather","arguments":{"city":"London"}}],"suppressed_calls":[],"reasoning":"Query asks for weather in London.","confidence":0.9454,"prefill_tps":466.2,"decode_tps":140.9,"peak_ram_mb":115.9,"validation":{"ungrounded":[],"negation":false,"rules":[]}}""";

    private const string TruncatedEnvelope =
        """{"type":"respond","success":false,"error":"token budget exhausted before the answer was complete","error_code":"truncated","reason":"runtime_failure","function_calls":[],"suppressed_calls":[],"reasoning":null,"confidence":0.6041}""";

    [Fact]
    public void Parse_CallEnvelope_ExposesCallsAndMetrics()
    {
        NeedleResult result = NeedleResult.Parse(CallEnvelope, 40);

        Assert.Equal(NeedleResponseType.Call, result.Type);
        Assert.True(result.Success);
        Assert.False(result.IsTruncated);
        NeedleFunctionCall call = Assert.Single(result.FunctionCalls);
        Assert.Equal("get_weather", call.Name);
        Assert.Equal("London", call.Arguments.GetProperty("city").GetString());
        Assert.Empty(result.SuppressedCalls);
        Assert.Equal(0.9454, result.Confidence);
        Assert.Equal("Query asks for weather in London.", result.Text);
        Assert.Equal(40, result.GeneratedTokens);
        Assert.NotNull(result.Validation);
    }

    [Fact]
    public void Parse_TruncatedEnvelope_ReportsFailureWithoutThrowing()
    {
        NeedleResult result = NeedleResult.Parse(TruncatedEnvelope, 3);

        Assert.Equal(NeedleResponseType.Respond, result.Type);
        Assert.False(result.Success);
        Assert.True(result.IsTruncated);
        Assert.Equal("runtime_failure", result.Reason);
        Assert.Equal(string.Empty, result.Text);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Parse_InvalidEnvelope_Throws(string json)
    {
        NeedleException ex = Assert.Throws<NeedleException>(() => NeedleResult.Parse(json, 0));
        Assert.Equal(NeedleErrorKind.InferenceFailed, ex.Kind);
    }

    [Fact]
    public void ToolJson_UsesRawSchemaForm()
    {
        NeedleTool tool = new("get_weather", "Gets weather", WeatherSchema, triggers: ["weather"]);

        using JsonDocument document = JsonDocument.Parse(NeedleTool.ToJson([tool]));
        JsonElement entry = Assert.Single(document.RootElement.EnumerateArray().ToArray());
        Assert.Equal("get_weather", entry.GetProperty("name").GetString());
        Assert.Equal("Gets weather", entry.GetProperty("description").GetString());
        Assert.Equal("object", entry.GetProperty("parameters").GetProperty("type").GetString());
        Assert.Equal("weather", entry.GetProperty("triggers")[0].GetString());
        Assert.Equal("[]", NeedleTool.ToJson([]));
    }

    [Fact]
    public void Tool_RejectsNonObjectSchema() =>
        Assert.Throws<ArgumentException>(() => new NeedleTool("t", "d", "[]"));

    [Fact]
    public void DateFact_IsPrependedOnlyWhenMissing()
    {
        DateTime now = new(2026, 7, 21, 14, 30, 0, DateTimeKind.Local);

        Assert.Equal("date: 2026-07-21 Tue 14:30", SystemFacts.WithDateFact(null, now));
        Assert.Equal("date: 2026-07-21 Tue 14:30; locale: en-US", SystemFacts.WithDateFact("locale: en-US", now));
        Assert.Equal("date: 2025-01-01", SystemFacts.WithDateFact("date: 2025-01-01", now));
        Assert.Equal("""{"date":"2026-07-21 Tue 14:30","device":"phone"}""", SystemFacts.WithDateFact("""{"device":"phone"}""", now));
        Assert.Equal("""{"Date":"x"}""", SystemFacts.WithDateFact("""{"Date":"x"}""", now));
    }

    [Fact]
    public void Utf8_IsNullTerminatedAndRejectsEmbeddedNulls()
    {
        Assert.Null(NativeMemoryManager.ToUtf8(null));
        Assert.Equal(new byte[] { 0xC3, 0xA9, 0 }, NativeMemoryManager.ToUtf8("é"));
        Assert.Throws<ArgumentException>(() => NativeMemoryManager.ToUtf8("a\0b"));
    }

    [Fact]
    public void NativeBuffer_ReadsWithinCapacityAndReleases()
    {
        NativeBuffer buffer = NativeBuffer.Allocate(4);
        Assert.Equal(string.Empty, NativeMemoryManager.ReadUtf8(buffer));

        Marshal.Copy("abcd"u8.ToArray(), 0, buffer.DangerousGetHandle(), 4);
        Assert.Equal("abcd", NativeMemoryManager.ReadUtf8(buffer)); // no terminator: bounded by capacity

        buffer.Dispose();
        Assert.True(buffer.IsClosed);
    }

    [Fact]
    public async Task Load_MissingModelPath_ThrowsArgumentException() =>
        await Assert.ThrowsAsync<ArgumentException>(() => NeedleEngine.LoadAsync(new NeedleOptions(), TestContext.Current.CancellationToken));

    [Fact]
    public async Task Load_NonexistentModel_ThrowsModelNotFound()
    {
        NeedleOptions options = new() { ModelPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".cact") };

        NeedleException ex = await Assert.ThrowsAsync<NeedleException>(() => NeedleEngine.LoadAsync(options, TestContext.Current.CancellationToken));
        Assert.Equal(NeedleErrorKind.ModelNotFound, ex.Kind);
    }

    [Fact]
    public async Task Load_NonexistentNativeLibrary_ThrowsNativeLibraryNotFound()
    {
        string model = Path.GetTempFileName();
        try
        {
            NeedleOptions options = new()
            {
                ModelPath = model,
                NativeLibraryPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), NativeRuntime.LibraryFileName),
            };

            NeedleException ex = await Assert.ThrowsAsync<NeedleException>(() => NeedleEngine.LoadAsync(options, TestContext.Current.CancellationToken));
            Assert.Equal(NeedleErrorKind.NativeLibraryNotFound, ex.Kind);
        }
        finally
        {
            File.Delete(model);
        }
    }

    [Fact]
    public void ExportCheck_RejectsLibraryWithoutCactusAbi()
    {
        string system = OperatingSystem.IsWindows() ? "kernel32.dll" : OperatingSystem.IsMacOS() ? "libSystem.dylib" : "libc.so.6";
        IntPtr handle = NativeLibrary.Load(system);
        try
        {
            Assert.Equal(NativeMethods.RequiredExports, NativeRuntime.FindMissingExports(handle));
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    [Fact]
    public void Options_ValidateRanges()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new NeedleOptions { ModelPath = "m", Threads = -1 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new NeedleOptions { ModelPath = "m", MaxNewTokens = 0 }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new NeedleOptions { ModelPath = "m", OutputBufferSize = 16 }.Validate());
    }
}
