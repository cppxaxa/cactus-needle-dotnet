# NeedleNet

Run [Cactus Needle 3](https://cactuscompute.com/needle) in-process from .NET 10 through the **official
Cactus native engine**. No Python, Python.NET, IronPython or sidecar process is involved: C# calls the
engine's C ABI with P/Invoke, and the engine does all inference.

```csharp
NeedleOptions options = new()
{
    ModelPath = "models/needle3.cact",
    Tools = [new NeedleTool("get_weather", "Gets weather information for a city", weatherSchema)],
};

using NeedleEngine engine = NeedleEngine.Load(options);

NeedleResult result = await engine.CompleteAsync("What is the weather in London?");
// result.FunctionCalls[0] => get_weather({"city":"London"}), result.Confidence => 0.97
```

> **Needle 3 is a tool-calling model, not a chat model.** It answers with proposed function calls plus a short
> `reasoning` string. Asked "What is the capital of France?" with no matching tool, it returns an empty call
> (a refusal). There is no free-text answer to print. See [What Needle 3 returns](#what-needle-3-returns).

## Status

| Definition of done | Status |
|---|---|
| .NET 10 console app loads Needle 3 | ✅ |
| Inference runs in the native Cactus engine | ✅ official `libcactus` 4.2.2 |
| No Python required | ✅ binaries are fetched and extracted by PowerShell/bash |
| C# receives the result | ✅ parsed `NeedleResult` + raw JSON |
| Native resources released | ✅ `SafeHandle` buffers, `Dispose`/`DisposeAsync`, tested |
| Solution builds | ✅ 0 warnings with warnings-as-errors |
| Setup documented | ✅ this file; Phase 1 findings in [docs/TECHNICAL-REPORT.md](docs/TECHNICAL-REPORT.md) |

| Platform | Official shared library | Tests (29: 14 unit + 15 integration) |
|---|---|---|
| Windows x64 | `libcactus.dll` | ✅ pass |
| Linux x64 (glibc) | `libcactus.so` | ✅ pass (Ubuntu 22.04, WSL2) |
| macOS ARM64 | `libcactus.dylib` | ⚠️ **not run** (no Mac available); same P/Invoke code and same `cactus.h` |
| Others with a shared library | see [report §7](docs/TECHNICAL-REPORT.md#7-platform-support-as-published) | not tested |
| Static-only platforms (Linux ARMv7/RISC-V/MIPS, mobile) | none | ❌ unsupported, see [native/wrapper](native/wrapper/README.md) |

## Setup

Prerequisites: .NET 10 SDK. Everything else is downloaded, pinned and SHA-256 verified.

```powershell
# Windows (PowerShell 7 or Windows PowerShell)
./native/fetch-runtime.ps1                         # engine for this machine + models/needle3.cact
./native/fetch-runtime.ps1 -Rid win-x64,linux-x64,osx-arm64   # several platforms
```

```bash
# Linux / macOS (needs curl, unzip, sha256sum or shasum)
bash native/fetch-runtime.sh                        # or: bash native/fetch-runtime.sh linux-x64 osx-arm64
```

The scripts download Cactus engine release **4.2.2** (the version pinned by the official Python client) from
Hugging Face, verify the release manifest against a pinned SHA-256 and every file against the manifest, then:

| Output | Source |
|---|---|
| `native/build/<rid>/libcactus.{dll,so,dylib}` | extracted from the official `cactus_runtime` wheel (a zip file) |
| `native/include/cactus.h` | official header |
| `native/build/LICENSE-cactus.txt` | Cactus license (Apache 2.0, covers the binaries) |
| `models/needle3.cact` | `Cactus-Compute/needle3`, pinned revision, 35 MB |

Build, test and run:

```powershell
dotnet build
dotnet test                                        # unit + integration (integration skips without model/runtime)
dotnet test --filter-trait "Category=Integration"
dotnet run --project src/NeedleNet.Console
```

Any `libcactus.*` in `native/build/<rid>/` is copied to `runtimes/<rid>/native/` in the output of every
project that references `NeedleNet` (and packed there by `dotnet pack`).

### Console demo

```text
Needle 3 .NET Demo

Loading native runtime...
Loading model...
Model loaded successfully.
  model:   ...\models\needle3.cact
  runtime: ...\runtimes\win-x64\native\libcactus.dll
  tools:   get_weather, set_timer

Enter prompt (or 'exit'):

You: What is the weather in London?
Needle: call get_weather({"city":"London"})  [confidence 0.97]
        Query asks for weather in London. get_weather tool with city 'London'.
  [app ran get_weather -> {"city":"London","temp_c":5,"sky":"clear"}]
        Result gives 5°C and clear sky. Respond.

You: What is the capital of France?
Needle: (no tool fits this request)
        No tool available for geography or factual queries.

You: exit

Shutting down...
```

Options: `--model <path>` (else `NEEDLE_MODEL_PATH`, else `models/needle3.cact` searched upward from the current
and application directories), `--lib <path>` (native library), `--no-tools`, `--raw` (print JSON envelopes;
`/raw` toggles it). The demo's tools return simulated data; the application, not the engine, runs them. Invalid
model paths, missing or unloadable native libraries and invalid model files are reported with their error kind
and exit code 1. Ctrl+C and `exit` dispose the engine before the process ends.

## API

| Member | Purpose |
|---|---|
| `NeedleEngine.Load(options)` / `LoadAsync(options, ct)` | Loads `libcactus` (once per process), the weights and calls `cactus_init`. |
| `CompleteAsync(prompt, ct)` | One turn with the current tools. |
| `CompleteAsync(prompt, tools, ct)` | One turn with `tools`. If they differ from the current toolset the engine is re-initialized and **the conversation is cleared** (Cactus binds one toolset per session). |
| `SubmitToolResultsAsync(results, ct)` | Sends one JSON result per proposed call, in call order, and returns the next response. |
| `EmbedAsync(text, ct)` | `cactus_embed` text embedding (3072 floats for `needle3.cact`). |
| `ResetAsync(ct)` | `cactus_reset`: clears the conversation, keeps facts and tools. |
| `GetLoadedModelKindsAsync(ct)` | `cactus_models` bit mask (1 text, 2 speech, 4 vision). |
| `Dispose()` / `DisposeAsync()` | Releases the engine (see [Resource management](#resource-management)). |

`NeedleOptions`: `ModelPath` (required), `NativeLibraryPath`, `SystemPrompt` (environment facts such as
`"locale: en-US; device: phone"`), `AddDateFact` (prepend a local `date:` fact like the Python client's
`auto_date`), `Tools`, `Threads` (0 = automatic), `MaxNewTokens` (512), `OutputBufferSize` (64 KiB, grows
automatically), `Stateless` (reset before every `CompleteAsync`).

`NeedleTool(name, description, parametersSchema, triggers?)` takes the schema as a JSON string or `JsonElement`
and is serialized in the raw form the engine consumes: `{"name","description","parameters","triggers"}`.

Errors are `NeedleException` with a `Kind`: `NativeLibraryNotFound`, `NativeLibraryLoadFailed`,
`IncompatibleNativeLibrary` (required `cactus_*` exports missing), `ModelNotFound`, `InvalidModel`,
`InitializationFailed`, `InferenceFailed`; plus `NativeErrorCode` and the engine's `cactus_last_error` text in
`Message`. Argument problems throw `ArgumentException`; use after dispose throws `ObjectDisposedException`.

### Tool calling (application-controlled)

```csharp
NeedleResult result = await engine.CompleteAsync("What is the weather in London?", tools);

while (result.Type == NeedleResponseType.Call && result.FunctionCalls.Count > 0)
{
    // Your code decides whether and how to run each call; the engine never executes anything.
    JsonNode?[] outputs = [.. result.FunctionCalls.Select(call => RunMyTool(call.Name, call.Arguments))];
    result = await engine.SubmitToolResultsAsync(outputs);
}
```

Check `Confidence` and `SuppressedCalls` (calls the engine withheld as doubtful) before acting, as the Cactus
documentation recommends.

### What Needle 3 returns

`NeedleResult` mirrors the engine's JSON envelope: `Type` (`Call` or `Respond`), `Success`, `Error`,
`ErrorCode` (`IsTruncated` when the token budget ran out), `Reason`, `FunctionCalls`, `SuppressedCalls`,
`Reasoning`, `Confidence`, throughput and memory metrics, `Validation`, `GeneratedTokens` and `RawJson`.
`Text` is `Reasoning`: the only prose the engine produces.

## Architecture

```mermaid
flowchart LR
    App[Console / your app] --> E[NeedleEngine<br/>per-instance tools, facts, history]
    E --> R[NativeRuntime<br/>single native thread + session switching]
    R --> M[NativeMethods<br/>DllImport, no unsafe]
    R --> B[NativeMemoryManager<br/>SafeHandle buffers, UTF-8]
    M --> L[libcactus.dll / .so / .dylib<br/>official Cactus 4.2.2 engine]
```

* **`Native/NativeMethods.cs`**: `DllImport` declarations copied from `cactus.h`; only the text functions used.
  Strings are null-terminated UTF-8 `byte[]`, outputs are `SafeHandle` buffers, so there is no `unsafe` code.
* **`Native/NativeRuntime.cs`**: resolves the library (`NativeLibraryPath`, then `CACTUS_LIB_PATH`, then
  `runtimes/<rid>/native/`, then the app directory), verifies the eight required exports, and runs **every
  native call on one dedicated background thread**. The engine is a non-thread-safe process singleton, so this
  serializes access and keeps blocking inference off the .NET thread pool.
* **Session switching**: each `NeedleEngine` owns a `NativeSession` (model path, threads, facts, tools,
  accepted turns). Before an engine runs, the runtime makes its session current: it reloads weights if another
  model is loaded, calls `cactus_init` and replays the session's turns. This is the same strategy the official
  Python client uses, and it is what makes several engines, even with different `.cact` files, safe to use.
* **Buffer growth**: when the engine reports `N bytes needed`, the turn has already run, so the runtime grows the
  buffer, rebuilds the conversation from history and runs the turn again.

## Resource management

* `Dispose`/`DisposeAsync` free the engine's unmanaged output buffer (`NativeBuffer : SafeHandle`) and, if the
  engine owns the native conversation, call `cactus_reset`. Queued operations that have not started fail with
  `ObjectDisposedException`. `DisposeAsync` waits until the release has run; `Dispose` schedules it.
* A buffer in use by a running native call is not freed early: the P/Invoke marshaller holds a reference to the
  `SafeHandle` for the duration of the call.
* Input strings and the model archive are managed arrays pinned only during each call. `cactus_load` copies the
  archive, so the 35 MB array is collectable immediately.
* `cactus_last_error` returns engine-owned memory; it is copied and never freed.
* **Limitation:** the C ABI has no unload/free function. Model weights (≈100–130 MB peak RSS for Needle 3) stay
  resident until the process exits, and the native library is never unloaded (the engine runs its own worker
  threads, so `FreeLibrary`/`dlclose` would be unsafe).

## Limitations

* **No cancellation of running inference.** `cactus_complete` is synchronous with no cancel hook. Cancellation
  tokens cancel work that is still queued; a started turn (typically 70–350 ms) always finishes.
* **No streaming.** Responses arrive as one JSON envelope.
* **One engine per process.** Calls from all `NeedleEngine` instances run one at a time; switching instances
  re-initializes and replays (cheap for short conversations, about 40 ms more when the model file differs).
* **Toolset changes clear the conversation** (one toolset per `cactus_init`).
* **No layer option.** The `Layers` setting suggested in the brief has no counterpart in the C ABI; depth is
  fixed when a `.cact` is exported (`cactus build --layers N`). Pick depth by picking the model file.
* **Not included:** speech (Whistle), vision (Mirage), `cactus_render`, tool-index files, structured-extraction
  helpers and grounding validation from the Python client. All of these are reachable through the same ABI
  (extraction is a single-tool call) but are not wrapped here.
* `AddDateFact` reproduces the Python client's date fact; other Python-only conveniences (pydantic schema
  generation, `run()` loop, telemetry) are intentionally absent.
* Windows Smart App Control may block the unsigned `libcactus.dll`; the error message says so
  (see [cactus#181](https://github.com/cactus-compute/cactus/issues/181)).
* The `cactus.exe`/`cactus` runners in the release are CLIs, not embeddable libraries, and are not used.

## Native wrapper: not needed

The brief asks for a shared-library wrapper only if Cactus ships static libraries alone. It ships official
shared libraries for all three priority platforms, and `cactus.h` is already a stable C ABI (plain C functions,
caller-owned buffers, no C++ types), so NeedleNet P/Invokes the official library directly and builds no native
code. A wrapper with opaque handles and create/destroy could not free the model or isolate two handles, because
the engine is a process-wide singleton with no unload function. `NeedleEngine` (create with `Load`, destroy with
`Dispose`), `NativeBuffer : SafeHandle` and `NeedleException` provide those guarantees on the managed side
instead. [native/wrapper/README.md](native/wrapper/README.md) maps each wrapper requirement to where it is met
and records the findings for static-only platforms, which are unsupported.

## Tests

`tests/NeedleNet.Tests` (xUnit v3, Microsoft.Testing.Platform):

* **Unit** (no native code): envelope parsing (captured from the real engine), tool JSON, date facts, UTF-8
  marshalling, `SafeHandle` buffers, option validation, invalid model path, missing native library, export
  verification against a system library without the Cactus ABI.
* **Integration** (`Category=Integration`, real engine and weights, nothing mocked): load, tool-call inference,
  empty call without tools, repeated stateless prompts, tool-result round trip, toolset switching, two engines
  with interleaved conversations, concurrent calls, output-buffer growth, truncation, embeddings, invalid weights
  followed by recovery, disposal (buffer released, further calls rejected, queued calls failed) and
  cancellation of queued calls. They skip, rather than fail, when `models/needle3.cact` or the native library is
  missing.

## Layout

```text
NeedleNet/
├── NeedleNet.sln, global.json, Directory.Build.props
├── src/NeedleNet/                  class library
│   ├── Models/                     NeedleOptions, NeedleResult, NeedleTool
│   ├── Runtime/                    INeedleEngine, NeedleEngine, SystemFacts
│   ├── Native/                     NativeMethods, NativeRuntime, NativeMemoryManager
│   └── NeedleException.cs
├── src/NeedleNet.Console/          interactive demo
├── tests/NeedleNet.Tests/          unit + integration tests
├── native/
│   ├── fetch-runtime.ps1 / .sh     pinned, verified download of engine + weights
│   ├── wrapper/README.md           why no wrapper is built
│   ├── include/                    cactus.h (fetched)
│   └── build/<rid>/                libcactus.* (fetched)
├── models/                         needle3.cact (fetched)
└── docs/TECHNICAL-REPORT.md        Phase 1 findings
```

## License

Cactus, including its prebuilt runtime binaries, is Apache License 2.0; the fetch scripts store its license
as `native/build/LICENSE-cactus.txt`. Review the Needle 3 model card on Hugging Face before redistributing the
weights.
