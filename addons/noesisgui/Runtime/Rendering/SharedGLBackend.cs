using System;
using Godot;

namespace NoesisGodot;

/// <summary>
/// Zero-copy render backend for Godot's Compatibility (OpenGL) renderer on Windows.
///
/// How it works:
///  1. Our OpenGL context shares the objects of Godot's one.
///  2. A blank Godot ImageTexture is created; RenderingServer exposes the GL texture id behind it (TextureGetNativeHandle).
///  3. In our context, that texture is attached to a framebuffer and Noesis renders straight into it.
///  4. Godot draws its own texture: no glReadPixels, no CPU upload.
///
/// Forward+, Mobile and rendering on a separate thread are not supported; the factory falls back to readback.
/// </summary>
internal sealed class SharedGLBackend : GLBackend
{
    /// <summary>Inexpensive, side-effect-free capability check.</summary>
    public static NoesisBackendProbe Probe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return NoesisBackendProbe.Unsupported("WGL context sharing requires Windows.");
        }

        return WglContext.GodotContext != IntPtr.Zero
            ? NoesisBackendProbe.Supported()
            : NoesisBackendProbe.Unsupported("Godot does not draw with OpenGL on this thread (Forward+, Mobile, or a separate render thread).");
    }

    protected override GLContext GetContext() => WglContext.GetSharedWithGodot();

    protected override uint CreateOutput(int width, int height)
    {
        // Godot-owned texture; its GL id is valid in our context via sharing.
        using var blank = Image.CreateFromData(width, height, false, Image.Format.Rgba8, new byte[width * height * 4]);
        Output.SetImage(blank);

        ulong glTextureId = RenderingServer.TextureGetNativeHandle(Output.GetRid());
        if (glTextureId == 0)
        {
            throw new InvalidOperationException("TextureGetNativeHandle returned 0.");
        }

        return (uint) glTextureId;
    }

    // Godot's context samples the texture later in the same thread's frame; a flush orders the commands across the contexts.
    protected override void FinishFrame(GLFunctions gl, GLRenderTarget target) => gl.Flush();

    /// <summary>Godot does not notice that the texture has new content. In low processor mode it would not redraw the screen.</summary>
    public override void Publish() => RenderingServer.TextureSetForceRedrawIfVisible(Output.GetRid(), true);
}
