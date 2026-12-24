#nullable disable
using System;
using System.Runtime.InteropServices;

namespace NoesisGodot;

/// <summary>The OpenGL functions the backends call themselves, resolved at runtime so WGL and EGL contexts share the same code.</summary>
internal sealed class GLFunctions
{
    public const uint GL_FRAMEBUFFER = 0x8D40;
    public const uint GL_RENDERBUFFER = 0x8D41;
    public const uint GL_COLOR_ATTACHMENT0 = 0x8CE0;
    public const uint GL_DEPTH_STENCIL_ATTACHMENT = 0x821A;
    public const uint GL_DEPTH24_STENCIL8 = 0x88F0;
    public const uint GL_FRAMEBUFFER_COMPLETE = 0x8CD5;
    public const uint GL_TEXTURE_2D = 0x0DE1;
    public const uint GL_RGBA8 = 0x8058;
    public const uint GL_RGBA = 0x1908;
    public const uint GL_UNSIGNED_BYTE = 0x1401;
    public const uint GL_COLOR_BUFFER_BIT = 0x00004000;
    public const uint GL_STENCIL_BUFFER_BIT = 0x00000400;
    public const uint GL_SCISSOR_TEST = 0x0C11;
    public const uint GL_PACK_ALIGNMENT = 0x0D05;

    public delegate void GenProc(int count, uint[] names);

    public delegate void DeleteProc(int count, uint[] names);

    public delegate void BindProc(uint target, uint name);

    public delegate void FramebufferTexture2DProc(uint target, uint attachment, uint textureTarget, uint texture, int level);

    public delegate void FramebufferRenderbufferProc(uint target, uint attachment, uint renderbufferTarget, uint renderbuffer);

    public delegate void RenderbufferStorageProc(uint target, uint format, int width, int height);

    public delegate uint CheckFramebufferStatusProc(uint target);

    public delegate void TexParameterProc(uint target, uint name, int value);

    public delegate void ViewportProc(int x, int y, int width, int height);

    public delegate void EnumProc(uint value);

    public delegate void ColorMaskProc([MarshalAs(UnmanagedType.U1)] bool r, [MarshalAs(UnmanagedType.U1)] bool g, [MarshalAs(UnmanagedType.U1)] bool b, [MarshalAs(UnmanagedType.U1)] bool a);

    public delegate void ClearColorProc(float r, float g, float b, float a);

    public delegate void ClearStencilProc(int value);

    public delegate void PixelStoreProc(uint name, int value);

    public delegate void ReadPixelsProc(int x, int y, int width, int height, uint format, uint type, byte[] pixels);

    public delegate void VoidProc();

    public readonly GenProc GenFramebuffers;
    public readonly DeleteProc DeleteFramebuffers;
    public readonly BindProc BindFramebuffer;
    public readonly FramebufferTexture2DProc FramebufferTexture2D;
    public readonly FramebufferRenderbufferProc FramebufferRenderbuffer;
    public readonly CheckFramebufferStatusProc CheckFramebufferStatus;
    public readonly GenProc GenRenderbuffers;
    public readonly DeleteProc DeleteRenderbuffers;
    public readonly BindProc BindRenderbuffer;
    public readonly RenderbufferStorageProc RenderbufferStorage;
    public readonly GenProc GenTextures;
    public readonly DeleteProc DeleteTextures;
    public readonly BindProc BindTexture;
    public readonly TexParameterProc TexParameter;
    public readonly ViewportProc Viewport;
    public readonly EnumProc Disable;
    public readonly ColorMaskProc ColorMask;
    public readonly ClearColorProc ClearColor;
    public readonly ClearStencilProc ClearStencil;
    public readonly EnumProc Clear;
    public readonly PixelStoreProc PixelStore;
    public readonly ReadPixelsProc ReadPixels;
    public readonly VoidProc Flush;
    public readonly VoidProc Finish;

    private readonly Func<string, IntPtr> _getProcAddress;

    /// <summary>Loads the functions. The context they belong to must be current.</summary>
    public GLFunctions(Func<string, IntPtr> getProcAddress)
    {
        _getProcAddress = getProcAddress;

        GenFramebuffers = Load<GenProc>("glGenFramebuffers");
        DeleteFramebuffers = Load<DeleteProc>("glDeleteFramebuffers");
        BindFramebuffer = Load<BindProc>("glBindFramebuffer");
        FramebufferTexture2D = Load<FramebufferTexture2DProc>("glFramebufferTexture2D");
        FramebufferRenderbuffer = Load<FramebufferRenderbufferProc>("glFramebufferRenderbuffer");
        CheckFramebufferStatus = Load<CheckFramebufferStatusProc>("glCheckFramebufferStatus");
        GenRenderbuffers = Load<GenProc>("glGenRenderbuffers");
        DeleteRenderbuffers = Load<DeleteProc>("glDeleteRenderbuffers");
        BindRenderbuffer = Load<BindProc>("glBindRenderbuffer");
        RenderbufferStorage = Load<RenderbufferStorageProc>("glRenderbufferStorage");
        GenTextures = Load<GenProc>("glGenTextures");
        DeleteTextures = Load<DeleteProc>("glDeleteTextures");
        BindTexture = Load<BindProc>("glBindTexture");
        TexParameter = Load<TexParameterProc>("glTexParameteri");
        Viewport = Load<ViewportProc>("glViewport");
        Disable = Load<EnumProc>("glDisable");
        ColorMask = Load<ColorMaskProc>("glColorMask");
        ClearColor = Load<ClearColorProc>("glClearColor");
        ClearStencil = Load<ClearStencilProc>("glClearStencil");
        Clear = Load<EnumProc>("glClear");
        PixelStore = Load<PixelStoreProc>("glPixelStorei");
        ReadPixels = Load<ReadPixelsProc>("glReadPixels");
        Flush = Load<VoidProc>("glFlush");
        Finish = Load<VoidProc>("glFinish");
    }

    /// <summary>Loads a function that only some drivers have, for example from an extension. Throws if it is missing.</summary>
    public T Load<T>(string name) where T : Delegate
    {
        IntPtr address = _getProcAddress(name);
        if (address == IntPtr.Zero)
        {
            throw new InvalidOperationException($"Missing GL entry point '{name}'.");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    public static uint Gen(GenProc gen)
    {
        var names = new uint[1];
        gen(1, names);
        return names[0];
    }

    public static void Delete(DeleteProc delete, ref uint name)
    {
        if (name != 0)
        {
            delete(1, [name]);
            name = 0;
        }
    }
}
