#nullable disable
using System;
using Godot;

namespace NoesisGodot;

/// <summary>
/// Zero-copy render backend for Godot's Compatibility (OpenGL) renderer.
///
/// How it works:
///  1. Our OpenGL context shares the objects of Godot's one.
///  2. A blank Godot ImageTexture is created; RenderingServer exposes the GL texture id behind it (TextureGetNativeHandle).
///  3. In our context, that texture is attached to a framebuffer and Noesis renders straight into it.
///  4. Godot draws its own texture: no glReadPixels, no CPU upload.
/// </summary>
internal sealed class SharedGLBackend : GLBackend
{
    protected override GLContext GetContext() => GodotGL.SharedContext;

    protected override uint CreateOutput(int width, int height)
    {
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
