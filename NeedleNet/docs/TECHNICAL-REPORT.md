# Phase 1 technical report: the Cactus native engine

Inspected on 2026-12-20.

| Source | Revision |
|---|---|
| GitHub `cactus-compute/cactus` (`main`) | `6bd2eee99f0508c5092005e7c6486fd7f276c11b` |
| Hugging Face `Cactus-Compute/cactus` engine release **4.2.2** | `7a7cdaecce37d83bea9060a1b8be81daba02c00c` (pinned by `cactus/agent/fetch.py`) |
| Hugging Face `Cactus-Compute/needle3` (`needle3.cact`) | `d6c7d6a2e9655505e0f8e23339356dd1705900eb`, SHA-256 `c9d915ec…170c38` |

## 1. Where the native engine lives

* The GitHub repository's `main` branch contains **no C/C++ sources and no `cactus.h`**. It is the Python
  package `cactus-compute` (agent API, CLI, fine-tuning, MLX backend). Needle 2 lives on the `legacy` branch.
* The engine is distributed **prebuilt** from Hugging Face. `releases/4.2.2/manifest.json` (SHA-256 pinned in
  `fetch.py`) lists every artifact with its size and SHA-256. Per platform:

| Platform folder | Contents |
|---|---|
| `windows-x86_64`, `windows-arm64` | `cactus.h`, `libcactus.a`, `cactus.exe` (CLI runner) |
| `linux-x86_64`, `linux-arm64`, `linux-armv7`, `linux-riscv64`, `linux-mipsel` | `cactus.h`, `libcactus.a`, `cactus` (CLI runner) |
| `macos-arm64` | `cactus.h`, `libcactus.a`, `cactus` |
| `android-*`, `ios-*`, `tvos-arm64`, `watchos-arm64` | `cactus.h`, `libcactus.a` (+ CLI on Android) |
| `wasm`, `wasm-component` | `cactus.js` + `cactus.wasm`; WASI P2 component + `cactus.wit` |
| `python/` | `cactus_runtime-4.2.2-py3-none-<tag>.whl` for `win_amd64`, `win_arm64`, `manylinux2014_{x86_64,aarch64}`, `musllinux_1_2_{x86_64,aarch64}`, `macosx_11_0_{arm64,x86_64}` |

* **Shared libraries exist only inside the Python wheels** (`cactus/libcactus.dll|.so|.dylib`). A wheel is a
  zip file, so the library can be extracted without Python. These are the exact binaries the official Python
  client loads with `ctypes.CDLL`.
* `cactus.exe` / `cactus` are command-line runners, not embeddable libraries; they are not used.
* `cactus.h` is byte-identical across Windows, Linux and macOS (SHA-256 `79d1afac…ab1b`).

## 2. The C ABI (`cactus.h`, verbatim signatures)

```c
int  cactus_load(const unsigned char* cact, unsigned long long n);
int  cactus_models(void);                    /* bit mask: CACTUS_TEXT 1 | CACTUS_SPEECH 2 | CACTUS_VISION 4 */
const char* cactus_last_error(void);
int  cactus_init(const char* system_prompt, const char* tools_json, const char* tool_index_path);
int  cactus_render(const char* system_prompt, const char* tools_json, const char* calls_json, char* out, int out_capacity);
int  cactus_complete(const char* input, const float* pcm, int samples, int max_new_tokens, char* out, int out_capacity);
void cactus_set_audio(const char* language, const char* keywords, int word_timestamps);
void cactus_set_threads(int threads);
void cactus_reset(void);
int  cactus_transcribe(const float* pcm, int samples, const char* language, const char* keywords, int word_timestamps, char* out, int out_capacity);
int  cactus_stream_transcribe_process(const float* pcm, int samples, const char* language, const char* keywords, char* out, int out_capacity);
int  cactus_stream_transcribe_stop(char* out, int out_capacity);
int  cactus_describe(const unsigned char* rgb, int width, int height, const char* options, const char* language, const char* keywords, char* out, int out_capacity);
int  cactus_embed(const char* input, const float* pcm, int samples, float* out, int out_capacity);
```

The Windows DLL exports exactly these 14 functions (`dumpbin /exports`) and imports only `KERNEL32.dll` and
the Universal CRT (`api-ms-win-crt-*`). They match the `ctypes` signatures in `cactus/agent/runtime.py`.

## 3. Behaviour (verified by calling the library from C#)

| Topic | Finding |
|---|---|
| Process model | **One global engine per process**: one model per modality, one system prompt/toolset, one conversation. No handles, no create/destroy, no unload. |
| Thread safety | None documented; the Python client serializes every call through a global `RLock`. The engine starts its own worker threads. |
| Loading | `cactus_load` returns 0 or negative (`"invalid .cact model"`). It **copies** the archive: the caller's buffer can be freed right after the call (verified; the Python client frees it too). Loading again replaces the model and invalidates `cactus_init` (`"cactus_init not called"`). About 40 ms for the 35 MB archive. |
| Init | `cactus_init` returns the prefix-token count (≥ 0). Fails before a load (`"no model loaded…"`) and on invalid tools JSON (`"cactus_init: tools_json is not valid JSON"`). `tool_index_path` may be NULL (Needle 3 has no retrieval head). |
| Completion | Synchronous and stateful (multi-turn). Returns the generated-token count or a negative code. Output is a JSON envelope written into the caller's buffer. No streaming, no callback, **no cancellation**. 70–350 ms per turn on the test machine. |
| Buffer too small | Returns −1 with `"output buffer is too small: N bytes needed"` **after** running inference. |
| Tool protocol | After a turn with calls, the next input must be a JSON array of results (one per call, in order) or the engine refuses (`"the calls of the last turn are waiting for their results…"`) and leaves the conversation unchanged. |
| Errors | `cactus_last_error()` returns an engine-owned string, never freed by the caller. |
| Threads | `cactus_set_threads(n)` applies to models loaded **after** the call; 0 = automatic. |
| Memory ownership | The engine never returns memory for the caller to free. All outputs go into caller-provided buffers. |
| Embeddings | `cactus_embed(text, NULL, 0, NULL, 0)` returns the dimension (3072 for `needle3.cact`); a second call fills the buffer. |

### Response envelope

```json
{"type":"call","success":true,"error":null,"error_code":null,"reason":null,
 "function_calls":[{"name":"get_weather","arguments":{"city":"London"}}],"suppressed_calls":[],
 "reasoning":"Query asks for weather in London. get_weather tool with city 'London'.",
 "confidence":0.9454,"prefill_tps":466.2,"decode_tps":140.9,"peak_ram_mb":115.9,
 "validation":{"ungrounded":[],"negation":false,"rules":[]}}
```

**Needle 3 is not a chat model.** It is a 29–121M-parameter tool-calling and extraction model with "no
free-text fallback" (`llms.txt`). With no tools declared, every turn returns an empty call
(`"reasoning":"no tools declared, returning the empty call"`); off-topic requests return an empty call (a
refusal). The only prose is the short `reasoning` field. A token budget that runs out yields
`success:false, error_code:"truncated"`.

## 4. Feature support in the C ABI

| Feature | Native support | Notes |
|---|---|---|
| Model loading and init | Yes | `cactus_load`, `cactus_init` |
| Text completion | Yes (tool-call envelopes) | `cactus_complete` |
| Tool calling | **Yes** | Tools JSON in `cactus_init`; results go back as the next input. The engine never executes tools. |
| Structured extraction | Indirectly | Python `extract()` declares the schema as the only tool and reads the call arguments. Same ABI. |
| Embeddings | Yes | `cactus_embed` |
| Speech and vision | Yes (Whistle and Mirage weights) | Out of scope for this proof of concept |
| Layer count at runtime | **No** | Depth is fixed when a `.cact` is exported (`cactus build --layers N`, 2–20). |
| Cancellation or streaming | **No** | |
| Multiple independent engines | **No** (process singleton) | Emulated by context switching (see README) |
| Unloading or freeing a model | **No** | Weights stay resident until the process exits |

## 5. Static libraries and the wrapper question

The brief calls for a wrapper only if Cactus ships static libraries alone. It ships shared libraries for every
priority platform, and they already expose a stable C ABI with no C++ types and no ownership transfer, so .NET
P/Invokes them directly and **no wrapper is built**. A wrapper with opaque handles and create/destroy could not
add real isolation or cleanup, because the engine is a process singleton with no unload function. The managed
layer provides those semantics instead. See [native/wrapper/README.md](../native/wrapper/README.md).

Findings from a removed prototype that linked `libcactus.a` into a shared library:

* Each `libcactus.a` is a single object (`cactus.cpp.o`) compiled by **clang against libc++** (Itanium C++
  ABI; Windows uses the MinGW target with `__gxx_personality_seh0`). **MSVC cannot link it.**
* Windows x64 linked with llvm-mingw (clang 23, `-static -stdlib=libc++`).
* Linux x64 needs **libc++ 21 or later** (`std::__1::__hash_memory`). clang 14 and 20 fail; clang 21 works.

Platforms that ship only `libcactus.a` are therefore unsupported by NeedleNet.

## 6. Licensing and redistribution

Apache License 2.0 for the repository **including the prebuilt runtime binaries** (README, and `LICENSE` in
the release). Redistribution is allowed with the license text and notices; the fetch scripts store
`LICENSE-cactus.txt` next to the binaries. The Needle 3 weights are published on Hugging Face by
Cactus-Compute; check that model card's terms before redistributing weights. The Python client sends
anonymous usage telemetry; calling the native engine directly does not run that code.

## 7. Platform support (as published)

Shared libraries: Windows x64 and ARM64, Linux x64 and ARM64 (glibc and musl), macOS ARM64 and x64.
Static only: Linux ARMv7, RISC-V and MIPS, Android, iOS, tvOS, watchOS. WebAssembly: JS and WASI component builds.
