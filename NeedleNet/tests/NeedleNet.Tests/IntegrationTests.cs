using System.Text.Json.Nodes;
using NeedleNet.Models;
using NeedleNet.Runtime;

namespace NeedleNet.Tests;

/// <summary>
/// End-to-end tests against the real Cactus engine and Needle 3 weights. Nothing is mocked.
/// They are skipped when models/needle3.cact or the native library is missing
/// (run native/fetch-runtime.ps1 or native/fetch-runtime.sh first).
/// Filter with <c>--filter-trait "Category=Integration"</c>.
/// </summary>
[Trait("Category", "Integration")]
public sealed class IntegrationTests
{
    private static readonly NeedleTool Weather = new(
        "get_weather",
        "Gets weather information for a city",
        """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""");

    private static readonly NeedleTool Timer = new(
        "set_timer",
        "Starts a countdown timer",
        """{"type":"object","properties":{"minutes":{"type":"integer"}},"required":["minutes"]}""");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Load_Succeeds()
    {
        await using NeedleEngine engine = await LoadAsync([Weather]);

        Assert.True(engine.PrefixTokens > 0);
        Assert.True(File.Exists(engine.NativeLibraryPath));
        Assert.Equal(1, await engine.GetLoadedModelKindsAsync(Token) & 1);
    }

    [Fact]
    public async Task Complete_ProposesToolCall()
    {
        await using NeedleEngine engine = await LoadAsync([Weather]);

        NeedleResult result = await engine.CompleteAsync("What is the weather in London?", Token);

        Assert.True(result.Success);
        Assert.Equal(NeedleResponseType.Call, result.Type);
        NeedleFunctionCall call = Assert.Single(result.FunctionCalls);
        Assert.Equal("get_weather", call.Name);
        Assert.Equal("London", call.Arguments.GetProperty("city").GetString());
        Assert.InRange(result.Confidence ?? -1, 0, 1);
        Assert.True(result.GeneratedTokens > 0);
    }

    [Fact]
    public async Task Complete_WithoutTools_ReturnsEmptyCall()
    {
        await using NeedleEngine engine = await LoadAsync([]);

        NeedleResult result = await engine.CompleteAsync("What is the capital of France?", Token);

        Assert.True(result.Success);
        Assert.Empty(result.FunctionCalls);
    }

    [Fact]
    public async Task Complete_RepeatedStatelessPrompts_AllSucceed()
    {
        await using NeedleEngine engine = await LoadAsync([Weather], stateless: true);

        foreach (string city in new[] { "Paris", "Tokyo", "Berlin", "Lagos" })
        {
            NeedleResult result = await engine.CompleteAsync($"What is the weather in {city}?", Token);
            Assert.Equal(city, Assert.Single(result.FunctionCalls).Arguments.GetProperty("city").GetString());
        }
    }

    [Fact]
    public async Task SubmitToolResults_CompletesTheLoop()
    {
        await using NeedleEngine engine = await LoadAsync([Weather]);

        NeedleResult call = await engine.CompleteAsync("What is the weather in London?", Token);
        Assert.Single(call.FunctionCalls);

        NeedleResult answer = await engine.SubmitToolResultsAsync(
            [new JsonObject { ["city"] = "London", ["temp_c"] = 12, ["sky"] = "rain" }],
            Token);

        Assert.True(answer.Success);
        Assert.Equal(NeedleResponseType.Respond, answer.Type);
        Assert.Empty(answer.FunctionCalls);
    }

    [Fact]
    public async Task Complete_WithDifferentTools_SwitchesToolset()
    {
        await using NeedleEngine engine = await LoadAsync([Weather]);

        NeedleResult result = await engine.CompleteAsync("Set a timer for 5 minutes", [Timer], Token);

        Assert.Equal("set_timer", Assert.Single(engine.Tools).Name);
        NeedleFunctionCall call = Assert.Single(result.FunctionCalls);
        Assert.Equal("set_timer", call.Name);
        Assert.Equal(5, call.Arguments.GetProperty("minutes").GetInt32());
    }

    [Fact]
    public async Task MultipleEngines_KeepSeparateToolsAndConversations()
    {
        await using NeedleEngine weather = await LoadAsync([Weather]);
        await using NeedleEngine timer = await LoadAsync([Timer]);

        NeedleResult weatherCall = await weather.CompleteAsync("What is the weather in Rome?", Token);
        NeedleResult timerCall = await timer.CompleteAsync("Set a timer for 15 minutes", Token);
        Assert.Equal("get_weather", Assert.Single(weatherCall.FunctionCalls).Name);
        Assert.Equal("set_timer", Assert.Single(timerCall.FunctionCalls).Name);

        // Each engine's pending call survives the other engine using the process-wide native engine.
        NeedleResult weatherAnswer = await weather.SubmitToolResultsAsync([new JsonObject { ["temp_c"] = 20 }], Token);
        NeedleResult timerAnswer = await timer.SubmitToolResultsAsync([new JsonObject { ["started"] = true }], Token);
        Assert.True(weatherAnswer.Success);
        Assert.True(timerAnswer.Success);
        Assert.Equal(NeedleResponseType.Respond, weatherAnswer.Type);
        Assert.Equal(NeedleResponseType.Respond, timerAnswer.Type);
    }

    [Fact]
    public async Task ConcurrentCalls_AreSerializedAndCorrect()
    {
        await using NeedleEngine weather = await LoadAsync([Weather], stateless: true);
        await using NeedleEngine timer = await LoadAsync([Timer], stateless: true);

        Task<NeedleResult>[] calls =
        [
            weather.CompleteAsync("What is the weather in Oslo?", Token),
            timer.CompleteAsync("Set a timer for 3 minutes", Token),
            weather.CompleteAsync("What is the weather in Cairo?", Token),
            timer.CompleteAsync("Set a timer for 20 minutes", Token),
        ];
        NeedleResult[] results = await Task.WhenAll(calls);

        Assert.Equal("Oslo", Assert.Single(results[0].FunctionCalls).Arguments.GetProperty("city").GetString());
        Assert.Equal(3, Assert.Single(results[1].FunctionCalls).Arguments.GetProperty("minutes").GetInt32());
        Assert.Equal("Cairo", Assert.Single(results[2].FunctionCalls).Arguments.GetProperty("city").GetString());
        Assert.Equal(20, Assert.Single(results[3].FunctionCalls).Arguments.GetProperty("minutes").GetInt32());
    }

    [Fact]
    public async Task SmallOutputBuffer_GrowsAndRetries()
    {
        await using NeedleEngine engine = await LoadAsync([Weather], outputBufferSize: 256);

        NeedleResult result = await engine.CompleteAsync("What is the weather in Madrid?", Token);

        Assert.Equal("Madrid", Assert.Single(result.FunctionCalls).Arguments.GetProperty("city").GetString());
        Assert.True(engine.Session.Buffer.Capacity > 256);
    }

    [Fact]
    public async Task TokenBudget_ReportsTruncation()
    {
        await using NeedleEngine engine = await LoadAsync([Weather], maxNewTokens: 3);

        NeedleResult result = await engine.CompleteAsync("What is the weather in Lima?", Token);

        Assert.False(result.Success);
        Assert.True(result.IsTruncated);
    }

    [Fact]
    public async Task Embed_ReturnsDeterministicVector()
    {
        await using NeedleEngine engine = await LoadAsync([Weather]);

        float[] first = await engine.EmbedAsync("hello world", Token);
        float[] second = await engine.EmbedAsync("hello world", Token);

        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task InvalidWeights_ThrowInvalidModel_AndEngineRecovers()
    {
        string garbage = Path.GetTempFileName();
        await File.WriteAllBytesAsync(garbage, [1, 2, 3, 4, 5, 6, 7, 8], Token);
        try
        {
            NeedleException ex = await Assert.ThrowsAsync<NeedleException>(
                () => NeedleEngine.LoadAsync(new NeedleOptions { ModelPath = garbage }, Token));
            Assert.Equal(NeedleErrorKind.InvalidModel, ex.Kind);
            Assert.Contains("invalid .cact model", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(garbage);
        }

        await using NeedleEngine engine = await LoadAsync([Weather]);
        Assert.Single((await engine.CompleteAsync("Weather in Dublin?", Token)).FunctionCalls);
    }

    [Fact]
    public async Task DisposeAsync_ReleasesNativeBuffer_AndRejectsFurtherCalls()
    {
        NeedleEngine engine = await LoadAsync([Weather]);
        await engine.CompleteAsync("What is the weather in Vienna?", Token);

        await engine.DisposeAsync();

        Assert.True(engine.Session.Buffer.IsClosed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => engine.CompleteAsync("again", Token));
        engine.Dispose(); // idempotent
    }

    [Fact]
    public async Task Dispose_FailsQueuedCalls()
    {
        NeedleEngine engine = await LoadAsync([Weather]);
        Task<NeedleResult> running = engine.CompleteAsync("What is the weather in Prague?", Token);
        Task<NeedleResult> queued = engine.CompleteAsync("What is the weather in Warsaw?", Token);

        engine.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => queued);
        await Task.WhenAny(running); // either finished or failed as disposed; must not hang
    }

    [Fact]
    public async Task Cancellation_CancelsQueuedCalls()
    {
        await using NeedleEngine engine = await LoadAsync([Weather], stateless: true);
        using CancellationTokenSource cts = new();

        Task<NeedleResult> running = engine.CompleteAsync("What is the weather in Quito?", Token);
        Task<NeedleResult> queued = engine.CompleteAsync("What is the weather in Lima?", cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued);
        Assert.Single((await running).FunctionCalls);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.CompleteAsync("x", cts.Token));
    }

    private static async Task<NeedleEngine> LoadAsync(
        NeedleTool[] tools,
        bool stateless = false,
        int maxNewTokens = NeedleOptions.DefaultMaxNewTokens,
        int outputBufferSize = NeedleOptions.DefaultOutputBufferSize)
    {
        string model = TestAssets.RequireModel();
        TestAssets.RequireNativeLibrary();
        return await NeedleEngine.LoadAsync(
            new NeedleOptions
            {
                ModelPath = model,
                Tools = tools,
                Stateless = stateless,
                MaxNewTokens = maxNewTokens,
                OutputBufferSize = outputBufferSize,
            },
            Token);
    }
}
