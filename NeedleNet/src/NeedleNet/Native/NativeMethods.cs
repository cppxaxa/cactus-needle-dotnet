using System.Runtime.InteropServices;

namespace NeedleNet.Native;

/// <summary>
/// P/Invoke declarations for the Cactus engine C ABI.
/// </summary>
/// <remarks>
/// Every declaration mirrors <c>cactus.h</c> from the pinned engine release 4.2.2
/// (Hugging Face <c>Cactus-Compute/cactus</c>, revision <c>7a7cdaecce37d83bea9060a1b8be81daba02c00c</c>,
/// see <c>native/include/cactus.h</c>) and the <c>ctypes</c> signatures in the official Python client
/// (<c>cactus/agent/runtime.py</c>). Only the text functions this binding uses are declared.
/// <para>
/// The engine is a process-wide singleton with no handles and no unload function; it is not
/// thread-safe. All calls are issued from the single thread owned by <see cref="NativeRuntime"/>.
/// </para>
/// <para>
/// Strings are passed as null-terminated UTF-8 <see cref="byte"/> arrays and output buffers as
/// <see cref="NativeBuffer"/> handles, so no <c>unsafe</c> code is required. Blittable arrays are pinned
/// by the marshaller for the duration of each call.
/// </para>
/// </remarks>
internal static class NativeMethods
{
    /// <summary>The logical library name, resolved to a concrete path by <see cref="NativeRuntime"/>.</summary>
    internal const string LibraryName = "cactus";

    /// <summary>The exports this binding requires; checked when the library is loaded.</summary>
    internal static readonly string[] RequiredExports =
    [
        "cactus_load",
        "cactus_models",
        "cactus_last_error",
        "cactus_init",
        "cactus_complete",
        "cactus_set_threads",
        "cactus_reset",
        "cactus_embed",
    ];

    /// <summary>Model kinds reported by <see cref="cactus_models"/> (<c>CACTUS_TEXT</c>, <c>CACTUS_SPEECH</c>, <c>CACTUS_VISION</c>).</summary>
    internal const int CactusText = 1;

    // int cactus_load(const unsigned char* cact, unsigned long long n);
    // Returns 0 on success, negative on failure. The engine copies the archive; the buffer may be released after the call.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int cactus_load([In] byte[] cact, ulong n);

    // int cactus_models(void);  bit mask of loaded CACTUS_TEXT | CACTUS_SPEECH | CACTUS_VISION.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int cactus_models();

    // const char* cactus_last_error(void);  owned by the engine, must not be freed.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern IntPtr cactus_last_error();

    // int cactus_init(const char* system_prompt, const char* tools_json, const char* tool_index_path);
    // Returns the number of prefix tokens (>= 0) or a negative code.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int cactus_init([In] byte[]? systemPrompt, [In] byte[]? toolsJson, [In] byte[]? toolIndexPath);

    // int cactus_complete(const char* input, const float* pcm, int samples, int max_new_tokens, char* out, int out_capacity);
    // Returns the number of generated tokens (>= 0) or a negative code. Text-only: pcm = NULL, samples = 0.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int cactus_complete([In] byte[]? input, IntPtr pcm, int samples, int maxNewTokens, NativeBuffer output, int outputCapacity);

    // void cactus_set_threads(int threads);  applies to models loaded after the call; 0 = automatic.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void cactus_set_threads(int threads);

    // void cactus_reset(void);  clears the conversation, keeps system prompt and tools.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern void cactus_reset();

    // int cactus_embed(const char* input, const float* pcm, int samples, float* out, int out_capacity);
    // With out = NULL returns the embedding dimension; otherwise fills out and returns the dimension.
    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    internal static extern int cactus_embed([In] byte[]? input, IntPtr pcm, int samples, [Out] float[]? output, int outputCapacity);
}
