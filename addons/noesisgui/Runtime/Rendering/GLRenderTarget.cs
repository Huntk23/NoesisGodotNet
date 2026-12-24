#nullable disable
using System;
using static NoesisGodot.GLFunctions;

namespace NoesisGodot;

/// <summary>
/// An OpenGL framebuffer with the stencil buffer that Noesis needs. Colour goes into an existing texture, or into a renderbuffer when the
/// pixels are read back anyway. Create, use and delete it while its context is current.
/// </summary>
internal sealed class GLRenderTarget
{
    private readonly GLFunctions _gl;
    private readonly int _width;
    private readonly int _height;
    private uint _framebuffer;
    private uint _color;
    private uint _depthStencil;

    public GLRenderTarget(GLFunctions gl, int width, int height, uint colorTexture)
    {
        _gl = gl;
        _width = width;
        _height = height;

        _framebuffer = Gen(gl.GenFramebuffers);
        gl.BindFramebuffer(GL_FRAMEBUFFER, _framebuffer);
        if (colorTexture != 0)
        {
            gl.FramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, colorTexture, 0);
        }
        else
        {
            _color = CreateRenderbuffer(GL_COLOR_ATTACHMENT0, GL_RGBA8);
        }

        _depthStencil = CreateRenderbuffer(GL_DEPTH_STENCIL_ATTACHMENT, GL_DEPTH24_STENCIL8);

        uint status = gl.CheckFramebufferStatus(GL_FRAMEBUFFER);
        gl.BindFramebuffer(GL_FRAMEBUFFER, 0);
        if (status != GL_FRAMEBUFFER_COMPLETE)
        {
            Delete();
            throw new InvalidOperationException($"Framebuffer incomplete (0x{status:X}).");
        }
    }

    /// <summary>Binds the framebuffer and clears it to transparent, ready for Renderer.Render().</summary>
    public void Begin()
    {
        _gl.BindFramebuffer(GL_FRAMEBUFFER, _framebuffer);
        _gl.Viewport(0, 0, _width, _height);
        _gl.Disable(GL_SCISSOR_TEST);
        _gl.ColorMask(true, true, true, true);
        _gl.ClearColor(0f, 0f, 0f, 0f);
        _gl.ClearStencil(0);
        _gl.Clear(GL_COLOR_BUFFER_BIT | GL_STENCIL_BUFFER_BIT);
    }

    /// <summary>Reads the RGBA pixels of the bound framebuffer, bottom row first. Waits for the GPU.</summary>
    public void ReadPixels(byte[] pixels)
    {
        _gl.PixelStore(GL_PACK_ALIGNMENT, 1);
        _gl.ReadPixels(0, 0, _width, _height, GL_RGBA, GL_UNSIGNED_BYTE, pixels);
    }

    public void Delete()
    {
        GLFunctions.Delete(_gl.DeleteFramebuffers, ref _framebuffer);
        GLFunctions.Delete(_gl.DeleteRenderbuffers, ref _color);
        GLFunctions.Delete(_gl.DeleteRenderbuffers, ref _depthStencil);
    }

    private uint CreateRenderbuffer(uint attachment, uint format)
    {
        uint renderbuffer = Gen(_gl.GenRenderbuffers);
        _gl.BindRenderbuffer(GL_RENDERBUFFER, renderbuffer);
        _gl.RenderbufferStorage(GL_RENDERBUFFER, format, _width, _height);
        _gl.FramebufferRenderbuffer(GL_FRAMEBUFFER, attachment, GL_RENDERBUFFER, renderbuffer);
        return renderbuffer;
    }
}
