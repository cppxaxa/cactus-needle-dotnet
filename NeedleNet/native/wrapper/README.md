# native/wrapper: no wrapper is built

The brief asks for a thin shared-library wrapper **only if the official distribution provides only static
libraries**. It does not: Cactus 4.2.2 ships `libcactus.dll`, `libcactus.so` and `libcactus.dylib` for every
priority platform (inside the per-platform `cactus_runtime` wheels; see
[report §1](../../docs/TECHNICAL-REPORT.md#1-where-the-native-engine-lives)). NeedleNet therefore P/Invokes the
official shared library directly, and this folder contains no code.

## Why not add a handle-based wrapper anyway

A wrapper that met the brief's contract (opaque handles, explicit create/destroy) would sit on top of an engine
that has no handles. `cactus.h` keeps **one model, one toolset and one conversation per process** and has **no
unload or free function**. A native `create`/`destroy` pair could not free the model weights, and two handles
could not be independent without re-initializing and replaying state on every switch, which the managed layer
already does. The handles would imply isolation and cleanup the engine cannot provide, and every user would need
a C toolchain to get them.

## How the wrapper requirements are met without a wrapper

| Requirement | Where it is met |
|---|---|
| Stable C ABI | The official `cactus.h`: 14 plain C functions, no C++ types (report §2). Exports are verified when the library loads (`NativeRuntime.FindMissingExports`). |
| No C++ classes across the ABI | Already true of `cactus.h`. |
| Opaque handles | `NeedleEngine` is the handle for one logical engine. Each one owns a `NativeSession` that `NativeRuntime` swaps into the process-wide engine. |
| Explicit create/destroy | `NeedleEngine.Load`/`LoadAsync` and `Dispose`/`DisposeAsync`. Disposal frees the output buffer and resets the native conversation. The weights stay loaded because the engine has no unload function. |
| Explicit error reporting | Negative return codes plus `cactus_last_error` are turned into `NeedleException` with a `NeedleErrorKind` and the native code. |
| Safe native memory | The engine never passes ownership to the caller. Output buffers are `NativeBuffer : SafeHandle` owned by .NET. Inputs are managed arrays pinned only during a call. `cactus_last_error` memory is copied, never freed. |

## Platforms without a shared library

Cactus publishes only `libcactus.a` for Linux ARMv7, RISC-V and MIPS, Android, iOS, tvOS and watchOS. These are
**not supported** by NeedleNet. A prototype of this proof of concept built a shared library from `libcactus.a`
and found:

* Each `libcactus.a` is compiled by clang against **libc++**, so it must be linked with clang and libc++.
  **MSVC cannot link it.**
* Windows x64 linked with llvm-mingw. Linux x64 needed **libc++ 21 or later**, because older versions lack
  `std::__1::__hash_memory`.

That prototype only re-exported the 14 `cactus_*` functions and did not meet the wrapper contract above, so it
was removed. Supporting a static-only platform would need that link setup plus a decision on whether to expose
handles over the singleton engine.
