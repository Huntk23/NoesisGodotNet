using System;

namespace NoesisGodot;

/// <summary>
/// A rendering strategy for a Noesis view. Implementations, in selection order:
///  - SharedGLBackend: zero-copy via GL context sharing (Windows, Compatibility renderer)
///  - VkSharedGLBackend: zero-copy via Vulkan external memory (Windows, Forward+/Mobile;
///    requires VK_KHR_external_memory_win32 on Godot's device — engine-gated today)
///  - GLReadbackBackend: private WGL (Windows) or EGL (Linux) context + CPU readback (all renderers)
/// </summary>
internal interface INoesisRenderBackend : IDisposable
{
    Noesis.RenderDevice Device { get; }

    /// <summary>True if the output texture uses GL's bottom-up row order; the displaying node compensates while sampling.</summary>
    bool OutputIsFlipped { get; }

    void Init(int width, int height);

    void Resize(int width, int height);

    /// <summary>Make this backend's GL context current (renderer init/shutdown).</summary>
    void BeginContext();

    /// <summary>Restore the caller's GL context.</summary>
    void EndContext();

    /// <summary>The rendered frame, or null before the first one. The instance may change on resize.</summary>
    Godot.Texture2D Texture { get; }

    /// <summary>
    /// Ticks the view and draws it into <see cref="Texture"/>. Returns false without drawing when nothing changed since the last frame.
    /// Pass <paramref name="forceRender"/> when the target or the view is new, because its content has to be drawn either way.
    /// </summary>
    bool RenderFrame(Noesis.View view, double timeSeconds, bool forceRender);
}
