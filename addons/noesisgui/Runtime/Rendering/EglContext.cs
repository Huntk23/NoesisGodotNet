using System;
using System.Runtime.InteropServices;

namespace NoesisGodot;

/// <summary>
/// The private OpenGL context on Linux: headless EGL with a tiny pbuffer, so it works on X11, on Wayland and without a display.
///
/// Godot's Compatibility renderer may hold its own context via GLX (X11) or EGL (Wayland). Making ours current displaces either, so it
/// saves and restores whichever was active. GLX entry points may not exist on pure-Wayland systems, so those calls are guarded.
/// </summary>
internal sealed class EglContext : GLContext
{
    private static EglContext _instance;

    private readonly IntPtr _display; // the default display; never terminated because Godot may use it too (Wayland)
    private readonly IntPtr _context;
    private readonly IntPtr _surface;

    // The caller's context (either API)
    private IntPtr _savedEglDisplay, _savedEglDraw, _savedEglRead, _savedEglCtx;
    private IntPtr _savedGlxDisplay, _savedGlxDrawable, _savedGlxCtx;

    public static EglContext Get() => _instance ??= new EglContext();

    private EglContext()
    {
        _display = eglGetDisplay(IntPtr.Zero /* EGL_DEFAULT_DISPLAY */);
        if (_display == IntPtr.Zero)
        {
            throw new InvalidOperationException("eglGetDisplay failed.");
        }

        if (!eglInitialize(_display, out _, out _))
        {
            throw new InvalidOperationException($"eglInitialize failed (0x{eglGetError():X}).");
        }

        if (!eglBindAPI(EGL_OPENGL_API))
        {
            throw new InvalidOperationException("eglBindAPI(EGL_OPENGL_API) failed: desktop GL unavailable.");
        }

        int[] configAttribs =
        [
            EGL_SURFACE_TYPE, EGL_PBUFFER_BIT,
            EGL_RENDERABLE_TYPE, EGL_OPENGL_BIT,
            EGL_RED_SIZE, 8,
            EGL_GREEN_SIZE, 8,
            EGL_BLUE_SIZE, 8,
            EGL_ALPHA_SIZE, 8,
            EGL_NONE
        ];
        var configs = new IntPtr[1];
        if (!eglChooseConfig(_display, configAttribs, configs, 1, out int numConfigs) || numConfigs < 1)
        {
            throw new InvalidOperationException("eglChooseConfig found no RGBA8 pbuffer config.");
        }

        _context = eglCreateContext(_display, configs[0], IntPtr.Zero /* EGL_NO_CONTEXT */, null);
        if (_context == IntPtr.Zero)
        {
            throw new InvalidOperationException($"eglCreateContext failed (0x{eglGetError():X}).");
        }

        try
        {
            // Views draw into framebuffer objects; the surface only exists because a context needs one to become current.
            _surface = eglCreatePbufferSurface(_display, configs[0], [EGL_WIDTH, 4, EGL_HEIGHT, 4, EGL_NONE]);
            if (_surface == IntPtr.Zero)
            {
                throw new InvalidOperationException($"eglCreatePbufferSurface failed (0x{eglGetError():X}).");
            }

            CreateDevice();
        }
        catch
        {
            if (_surface != IntPtr.Zero)
            {
                eglDestroySurface(_display, _surface);
            }

            eglDestroyContext(_display, _context);
            throw;
        }
    }

    protected override void MakeCurrent()
    {
        // Save whichever GL binding is current (EGL on Wayland, GLX on X11).
        _savedEglDisplay = eglGetCurrentDisplay();
        _savedEglCtx = eglGetCurrentContext();
        _savedEglDraw = eglGetCurrentSurface(EGL_DRAW);
        _savedEglRead = eglGetCurrentSurface(EGL_READ);

        _savedGlxCtx = IntPtr.Zero;
        try
        {
            _savedGlxCtx = glXGetCurrentContext();
            if (_savedGlxCtx != IntPtr.Zero)
            {
                _savedGlxDisplay = glXGetCurrentDisplay();
                _savedGlxDrawable = glXGetCurrentDrawable();
                // libglvnd refuses eglMakeCurrent (EGL_BAD_ACCESS) while a GLX context is current on this thread, so release it first.
                glXMakeCurrent(_savedGlxDisplay, IntPtr.Zero, IntPtr.Zero);
            }
        }
        catch (DllNotFoundException)
        {
        } // pure-Wayland system without GLX
        catch (EntryPointNotFoundException)
        {
        }

        if (!eglMakeCurrent(_display, _surface, _surface, _context))
        {
            int error = eglGetError();
            RestoreCallerContext();
            throw new InvalidOperationException($"[NoesisGUI] eglMakeCurrent failed (0x{error:X}).");
        }
    }

    protected override void RestoreCaller()
    {
        // Release ours, then restore whichever binding the caller had.
        eglMakeCurrent(_display, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        RestoreCallerContext();
    }

    private void RestoreCallerContext()
    {
        if (_savedEglCtx != IntPtr.Zero)
        {
            eglMakeCurrent(_savedEglDisplay, _savedEglDraw, _savedEglRead, _savedEglCtx);
        }
        else if (_savedGlxCtx != IntPtr.Zero)
        {
            glXMakeCurrent(_savedGlxDisplay, _savedGlxDrawable, _savedGlxCtx);
        }
    }

    protected override IntPtr GetProcAddress(string name)
    {
        IntPtr address = eglGetProcAddress(name);
        if (address == IntPtr.Zero)
        {
            // Drivers without EGL_KHR_get_all_proc_addresses leave out the core functions, which are plain exports of libGL.
            NativeLibrary.TryGetExport(NativeLibrary.Load(GlLib), name, out address);
        }

        return address;
    }

    private const int EGL_SURFACE_TYPE = 0x3033;
    private const int EGL_PBUFFER_BIT = 0x0001;
    private const int EGL_RENDERABLE_TYPE = 0x3040;
    private const int EGL_OPENGL_BIT = 0x0008;
    private const int EGL_ALPHA_SIZE = 0x3021;
    private const int EGL_BLUE_SIZE = 0x3022;
    private const int EGL_GREEN_SIZE = 0x3023;
    private const int EGL_RED_SIZE = 0x3024;
    private const int EGL_NONE = 0x3038;
    private const int EGL_WIDTH = 0x3057;
    private const int EGL_HEIGHT = 0x3056;
    private const uint EGL_OPENGL_API = 0x30A2;
    private const int EGL_DRAW = 0x3059;
    private const int EGL_READ = 0x305A;

    private const string EglLib = "libEGL.so.1";
    private const string GlLib = "libGL.so.1"; // glvnd: core GL + GLX entry points

    [DllImport(EglLib)]
    private static extern IntPtr eglGetDisplay(IntPtr nativeDisplay);

    [DllImport(EglLib)]
    private static extern bool eglInitialize(IntPtr display, out int major, out int minor);

    [DllImport(EglLib)]
    private static extern bool eglBindAPI(uint api);

    [DllImport(EglLib)]
    private static extern bool eglChooseConfig(IntPtr display, int[] attribs, IntPtr[] configs, int configSize, out int numConfig);

    [DllImport(EglLib)]
    private static extern IntPtr eglCreateContext(IntPtr display, IntPtr config, IntPtr shareContext, int[] attribs);

    [DllImport(EglLib)]
    private static extern bool eglDestroyContext(IntPtr display, IntPtr context);

    [DllImport(EglLib)]
    private static extern IntPtr eglCreatePbufferSurface(IntPtr display, IntPtr config, int[] attribs);

    [DllImport(EglLib)]
    private static extern bool eglDestroySurface(IntPtr display, IntPtr surface);

    [DllImport(EglLib)]
    private static extern bool eglMakeCurrent(IntPtr display, IntPtr draw, IntPtr read, IntPtr context);

    [DllImport(EglLib)]
    private static extern IntPtr eglGetCurrentContext();

    [DllImport(EglLib)]
    private static extern IntPtr eglGetCurrentDisplay();

    [DllImport(EglLib)]
    private static extern IntPtr eglGetCurrentSurface(int readDraw);

    [DllImport(EglLib)]
    private static extern IntPtr eglGetProcAddress(string name);

    [DllImport(EglLib)]
    private static extern int eglGetError();

    [DllImport(GlLib)]
    private static extern IntPtr glXGetCurrentContext();

    [DllImport(GlLib)]
    private static extern IntPtr glXGetCurrentDisplay();

    [DllImport(GlLib)]
    private static extern IntPtr glXGetCurrentDrawable();

    [DllImport(GlLib)]
    private static extern bool glXMakeCurrent(IntPtr display, IntPtr drawable, IntPtr context);
}
