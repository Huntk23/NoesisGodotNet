#nullable disable
using System;
using Godot;

namespace NoesisGodot;

/// <summary>Godot's OpenGL context under the Compatibility renderer, and the context that Noesis uses next to it.</summary>
internal static class GodotGL
{
    private static string _failure; // why the shared context could not be created

    /// <summary>A context with the same textures and buffers as Godot's one. Available when Probe() succeeds.</summary>
    public static GLContext SharedContext { get; private set; }

    public static IntPtr Context => GetHandle(DisplayServer.HandleType.OpenglContext);

    /// <summary>Whether Godot draws with OpenGL on this thread. OpenGL ES and ANGLE do not count, because they cannot share anything with OpenGL.</summary>
    public static NoesisBackendProbe Probe()
    {
        if (RenderingServer.GetCurrentRenderingDriverName() != "opengl3" || !RenderingServer.IsOnRenderThread())
        {
            return NoesisBackendProbe.Unsupported("Godot does not draw with OpenGL on the main thread.");
        }

        if (SharedContext == null && _failure == null)
        {
            try
            {
                SharedContext = CreateSharedContext();
            }
            catch (Exception exception)
            {
                _failure = exception.Message; // it would fail for the next view too
            }
        }

        return _failure == null ? NoesisBackendProbe.Supported() : NoesisBackendProbe.Unsupported(_failure);
    }

    public static IntPtr GetHandle(DisplayServer.HandleType type) => (IntPtr) DisplayServer.WindowGetNativeHandle(type);

    private static GLContext CreateSharedContext()
    {
        if (OperatingSystem.IsWindows())
        {
            return WglContext.CreateSharedWithGodot();
        }

        // On Linux, Godot uses GLX with X11 and EGL with Wayland.
        return GetHandle(DisplayServer.HandleType.GlxFbconfig) != IntPtr.Zero ? new GlxContext() : EglContext.CreateSharedWithGodot();
    }
}
