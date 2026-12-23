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
    public GLFunctions Functions { get; private set; }

    public Noesis.RenderDeviceGL Device { get; private set; }

    /// <summary>Makes this context current and remembers the one the caller had.</summary>
    public abstract void Begin();

    /// <summary>Gives the caller its context back.</summary>
    public abstract void End();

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
