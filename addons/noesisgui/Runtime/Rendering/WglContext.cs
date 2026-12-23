using System;
using System.Runtime.InteropServices;
using Godot;

namespace NoesisGodot;

/// <summary>
/// The private OpenGL context on Windows, owned by a hidden window. Follows the pattern of NoesisApp's RenderContextWGL
/// (https://github.com/Noesis/Managed).
/// </summary>
internal sealed class WglContext : GLContext
{
    private static WglContext _isolated;
    private static WglContext _sharedWithGodot;

    private readonly IntPtr _hwnd;
    private readonly IntPtr _hdc;
    private readonly IntPtr _hglrc;

    // The caller's context, which is Godot's own one under the Compatibility renderer.
    private IntPtr _savedDc;
    private IntPtr _savedRc;

    /// <summary>A context of its own, usable under every Godot renderer.</summary>
    public static WglContext GetIsolated() => _isolated ??= new WglContext(IntPtr.Zero);

    /// <summary>A context that can use the textures of <see cref="GodotContext"/>, which must not be 0.</summary>
    public static WglContext GetSharedWithGodot() => _sharedWithGodot ??= new WglContext(GodotContext);

    /// <summary>
    /// The context that Godot draws with, or 0 when it uses another graphics API or another thread. This is not always the current one: when a UI
    /// event opens a view, that is ours.
    /// </summary>
    public static IntPtr GodotContext => RenderingServer.GetCurrentRenderingDriverName() == "opengl3" && RenderingServer.IsOnRenderThread()
        ? (IntPtr) DisplayServer.WindowGetNativeHandle(DisplayServer.HandleType.OpenglContext)
        : IntPtr.Zero;

    private WglContext(IntPtr shareWith)
    {
        // Hidden window purely to own a DC for our context. "STATIC" is a predefined class, so no RegisterClass dance is needed.
        _hwnd = CreateWindowExW(0, "STATIC", "NoesisGL", WS_POPUP, 0, 0, 4, 4, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero)
        {
            throw new InvalidOperationException("CreateWindowExW failed.");
        }

        try
        {
            _hdc = GetDC(_hwnd);

            var pfd = new PIXELFORMATDESCRIPTOR
            {
                nSize = (ushort) Marshal.SizeOf<PIXELFORMATDESCRIPTOR>(),
                nVersion = 1,
                dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER,
                iPixelType = PFD_TYPE_RGBA,
                cColorBits = 32,
                cAlphaBits = 8,
                cStencilBits = 8,
            };
            int pf = ChoosePixelFormat(_hdc, ref pfd);
            if (pf == 0 || !SetPixelFormat(_hdc, pf, ref pfd))
            {
                throw new InvalidOperationException("SetPixelFormat failed.");
            }

            _hglrc = wglCreateContext(_hdc);
            if (_hglrc == IntPtr.Zero)
            {
                throw new InvalidOperationException("wglCreateContext failed.");
            }

            // Share textures/buffers with Godot's context BEFORE ours owns objects.
            if (shareWith != IntPtr.Zero && !wglShareLists(shareWith, _hglrc))
            {
                throw new InvalidOperationException("wglShareLists with Godot's GL context failed.");
            }

            CreateDevice();
        }
        catch
        {
            if (_hglrc != IntPtr.Zero)
            {
                wglDeleteContext(_hglrc);
            }

            if (_hdc != IntPtr.Zero)
            {
                ReleaseDC(_hwnd, _hdc);
            }

            DestroyWindow(_hwnd);
            throw;
        }
    }

    protected override void MakeCurrent()
    {
        _savedDc = wglGetCurrentDC();
        _savedRc = wglGetCurrentContext();
        if (!wglMakeCurrent(_hdc, _hglrc))
        {
            throw new InvalidOperationException("[NoesisGUI] wglMakeCurrent failed.");
        }
    }

    protected override void RestoreCaller()
    {
        wglMakeCurrent(_savedDc, _savedRc);
        _savedDc = IntPtr.Zero;
        _savedRc = IntPtr.Zero;
    }

    protected override IntPtr GetProcAddress(string name)
    {
        IntPtr address = wglGetProcAddress(name);
        // It only knows functions newer than OpenGL 1.1 (some drivers return small numbers or -1 for the rest). Those are exports of opengl32.dll.
        if ((long) address is >= -1 and <= 3)
        {
            NativeLibrary.TryGetExport(NativeLibrary.Load("opengl32.dll"), name, out address);
        }

        return address;
    }

    private const uint WS_POPUP = 0x80000000;
    private const uint PFD_DRAW_TO_WINDOW = 0x00000004;
    private const uint PFD_SUPPORT_OPENGL = 0x00000020;
    private const uint PFD_DOUBLEBUFFER = 0x00000001;
    private const byte PFD_TYPE_RGBA = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct PIXELFORMATDESCRIPTOR
    {
        public ushort nSize;
        public ushort nVersion;
        public uint dwFlags;
        public byte iPixelType;
        public byte cColorBits;
        public byte cRedBits, cRedShift, cGreenBits, cGreenShift, cBlueBits, cBlueShift;
        public byte cAlphaBits, cAlphaShift;
        public byte cAccumBits, cAccumRedBits, cAccumGreenBits, cAccumBlueBits, cAccumAlphaBits;
        public byte cDepthBits;
        public byte cStencilBits;
        public byte cAuxBuffers;
        public byte iLayerType;
        public byte bReserved;
        public uint dwLayerMask, dwVisibleMask, dwDamageMask;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent,
        IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern int ChoosePixelFormat(IntPtr hdc, ref PIXELFORMATDESCRIPTOR pfd);

    [DllImport("gdi32.dll")]
    private static extern bool SetPixelFormat(IntPtr hdc, int format, ref PIXELFORMATDESCRIPTOR pfd);

    [DllImport("opengl32.dll")]
    private static extern IntPtr wglCreateContext(IntPtr hdc);

    [DllImport("opengl32.dll")]
    private static extern bool wglDeleteContext(IntPtr hglrc);

    [DllImport("opengl32.dll")]
    private static extern bool wglMakeCurrent(IntPtr hdc, IntPtr hglrc);

    [DllImport("opengl32.dll")]
    private static extern IntPtr wglGetCurrentDC();

    [DllImport("opengl32.dll")]
    private static extern IntPtr wglGetCurrentContext();

    [DllImport("opengl32.dll")]
    private static extern bool wglShareLists(IntPtr hglrcSrc, IntPtr hglrcDst);

    [DllImport("opengl32.dll")]
    private static extern IntPtr wglGetProcAddress(string name);
}
