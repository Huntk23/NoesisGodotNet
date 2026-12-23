using System;
using Godot;

namespace NoesisGodot;

/// <summary>
/// Zero-copy render backend for Godot's Compatibility (OpenGL) renderer on Windows.
///
/// How it works:
///  1. Godot's GL context is current on the main thread under Compatibility (single-threaded rendering). Our context shares its GL objects.
///  2. A blank Godot ImageTexture is created; RenderingServer exposes the GL texture id behind it (TextureGetNativeHandle).
///  3. In our context, that texture is attached to a framebuffer and Noesis renders straight into it.
///  4. Godot draws its own texture: no glReadPixels, no CPU upload.
///
/// Unsupported configurations (Forward+, threaded Compatibility rendering) throw from Init; the factory falls back to readback.
/// </summary>
internal sealed class SharedGLBackend : GLBackend
{
    private ImageTexture _texture;

    public override Texture2D Texture => _texture;

    /// <summary>Inexpensive, side-effect-free capability check.</summary>
    public static NoesisBackendProbe Probe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return NoesisBackendProbe.Unsupported("WGL context sharing requires Windows.");
        }

        return WglContext.IsGodotContextCurrent ? NoesisBackendProbe.Supported() : NoesisBackendProbe.Unsupported("Godot does not have a current OpenGL context on this thread (Forward+/Mobile or threaded Compatibility).");
    }

    protected override GLContext GetContext() => WglContext.GetSharedWithGodot();

    protected override uint CreateOutput(GLFunctions gl, int width, int height)
    {
        // Godot-owned texture; its GL id is valid in our context via sharing.
        var blank = Image.CreateFromData(width, height, false, Image.Format.Rgba8, new byte[width * height * 4]);
        _texture = ImageTexture.CreateFromImage(blank);

        ulong glTextureId = RenderingServer.TextureGetNativeHandle(_texture.GetRid());
        if (glTextureId == 0)
        {
            throw new InvalidOperationException("TextureGetNativeHandle returned 0.");
        }

        return (uint) glTextureId;
    }

    protected override void DestroyOutput(GLFunctions gl)
    {
        _texture = null; // Godot frees the GPU texture with the resource
    }

    // Godot's context samples the texture later in the same thread's frame; a flush orders the commands across the contexts.
    protected override void FinishFrame(GLFunctions gl, GLRenderTarget target) => gl.Flush();
}
