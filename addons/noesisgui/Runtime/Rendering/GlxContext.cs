#nullable disable
using System;
using System.Runtime.InteropServices;
using Godot;

namespace NoesisGodot;

/// <summary>The OpenGL context on Linux with X11 and the Compatibility renderer, made like Godot's own one and shared with it.</summary>
internal sealed class GlxContext : GLContext
{
    private readonly IntPtr _display = GodotGL.GetHandle(DisplayServer.HandleType.DisplayHandle);
    private readonly IntPtr _window = GodotGL.GetHandle(DisplayServer.HandleType.WindowHandle); // a context needs one to become current
    private readonly IntPtr _context;

    private IntPtr _savedDrawable;
    private IntPtr _savedContext;

    public GlxContext()
    {
        IsSharedWithGodot = true;
        var createContext = Marshal.GetDelegateForFunctionPointer<CreateContextAttribsProc>(glXGetProcAddress("glXCreateContextAttribsARB"));
        int[] attributes = [GLX_CONTEXT_MAJOR_VERSION_ARB, 3, GLX_CONTEXT_MINOR_VERSION_ARB, 3, GLX_CONTEXT_PROFILE_MASK_ARB, GLX_CONTEXT_CORE_PROFILE_BIT_ARB, 0];
        _context = createContext(_display, GodotGL.GetHandle(DisplayServer.HandleType.GlxFbconfig), GodotGL.Context, true, attributes);
        if (_context == IntPtr.Zero)
        {
            throw new InvalidOperationException("glXCreateContextAttribsARB failed.");
        }

        try
        {
            CreateDevice();
        }
        catch
        {
            glXDestroyContext(_display, _context);
            throw;
        }
    }

    protected override void MakeCurrent()
    {
        _savedDrawable = glXGetCurrentDrawable();
        _savedContext = glXGetCurrentContext();
        if (!glXMakeCurrent(_display, _window, _context))
        {
            throw new InvalidOperationException("[NoesisGUI] glXMakeCurrent failed.");
        }
    }

    protected override void RestoreCaller() => glXMakeCurrent(_display, _savedDrawable, _savedContext);

    protected override IntPtr GetProcAddress(string name) => glXGetProcAddress(name);

    private const int GLX_CONTEXT_MAJOR_VERSION_ARB = 0x2091;
    private const int GLX_CONTEXT_MINOR_VERSION_ARB = 0x2092;
    private const int GLX_CONTEXT_PROFILE_MASK_ARB = 0x9126;
    private const int GLX_CONTEXT_CORE_PROFILE_BIT_ARB = 0x0001;

    private const string GlLib = "libGL.so.1";

    private delegate IntPtr CreateContextAttribsProc(IntPtr display, IntPtr config, IntPtr shareContext, bool direct, int[] attributes);

    [DllImport(GlLib)]
    private static extern void glXDestroyContext(IntPtr display, IntPtr context);

    [DllImport(GlLib)]
    private static extern bool glXMakeCurrent(IntPtr display, IntPtr drawable, IntPtr context);

    [DllImport(GlLib)]
    private static extern IntPtr glXGetCurrentContext();

    [DllImport(GlLib)]
    private static extern IntPtr glXGetCurrentDrawable();

    [DllImport(GlLib)]
    private static extern IntPtr glXGetProcAddress(string name);
}
