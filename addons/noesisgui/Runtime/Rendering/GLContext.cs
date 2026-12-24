#nullable disable
using System;

namespace NoesisGodot;

/// <summary>
/// A private OpenGL context and the Noesis render device in it, shared by all views that use the same backend.
///
/// Both live until the process ends, on purpose. Noesis deletes its GL objects when .NET collects their owners, which can be long after a view
/// is gone, and OpenGL deletes object names in whatever context is current at that moment. With a context per view, closing one view could
/// delete the textures of another view or crash the driver.
/// </summary>
internal abstract class GLContext
{
    /// <summary>
    /// Whether this context and Godot's one have the same textures and buffers. Framebuffers and vertex arrays belong to one context even then.
    /// </summary>
    public bool IsSharedWithGodot { get; protected init; }

    public GLFunctions Functions { get; private set; }

    public Noesis.RenderDeviceGL Device { get; private set; }

    public GLTextureImporter Importer { get; }

    private int _depth;

    protected GLContext() => Importer = new GLTextureImporter(this);

    /// <summary>Makes this context current and remembers the one the caller had. Can be nested, because the UI can open and close views itself.</summary>
    public void Begin()
    {
        if (_depth == 0)
        {
            MakeCurrent();
        }

        _depth++;
    }

    /// <summary>Gives the caller its context back.</summary>
    public void End()
    {
        _depth--;
        if (_depth == 0)
        {
            RestoreCaller();
        }
    }

    protected abstract void MakeCurrent();

    protected abstract void RestoreCaller();

    protected abstract IntPtr GetProcAddress(string name);

    protected void CreateDevice()
    {
        Begin();
        try
        {
            Functions = new GLFunctions(GetProcAddress);
            Device = new Noesis.RenderDeviceGL();
        }
        finally
        {
            End();
        }
    }
}
