using System;
using Godot;

namespace NoesisGodot;

/// <summary>The part all OpenGL backends have in common: drawing a view into a framebuffer of a shared private context.</summary>
internal abstract class GLBackend : INoesisRenderBackend
{
    private GLContext _context;
    private GLRenderTarget _target;
    private int _width;
    private int _height;

    public Noesis.RenderDevice Device => _context.Device;

    public Texture2D Texture => Output;

    /// <summary>The texture that Godot shows. It stays the same object when the size changes.</summary>
    protected ImageTexture Output { get; } = new();

    /// <summary>OpenGL renders bottom-up. The displaying node flips texture sampling instead of copying rows.</summary>
    public bool OutputIsFlipped => true;

    public void Init(int width, int height)
    {
        _context = GetContext();
        _width = Math.Max(width, 1);
        _height = Math.Max(height, 1);
        CreateTarget();
    }

    public void Resize(int width, int height)
    {
        width = Math.Max(width, 1);
        height = Math.Max(height, 1);
        if (width == _width && height == _height)
        {
            return;
        }

        _width = width;
        _height = height;
        DestroyTarget();
        CreateTarget();
    }

    public void BeginContext() => _context.Begin();

    public void EndContext() => _context.End();

    public bool CanDraw => _target != null;

    public void Draw(Noesis.Renderer renderer)
    {
        renderer.RenderOffscreen(); // opacity groups and effects; Noesis binds its own framebuffers here
        _target.Begin();
        renderer.Render();
        FinishFrame(_context.Functions, _target);
    }

    public virtual void Publish()
    {
    }

    public void Dispose()
    {
        if (_context != null)
        {
            DestroyTarget();
        }

        Output.Dispose(); // frees the GPU texture now, or when the last node stops showing it
    }

    protected abstract GLContext GetContext();

    /// <summary>Creates the output for the given size. Returns the GL texture to draw into, or 0 to draw into a renderbuffer.</summary>
    protected abstract uint CreateOutput(int width, int height);

    /// <summary>Called after drawing, with the context still current.</summary>
    protected abstract void FinishFrame(GLFunctions gl, GLRenderTarget target);

    private void CreateTarget()
    {
        BeginContext();
        try
        {
            uint texture = CreateOutput(_width, _height);
            _target = new GLRenderTarget(_context.Functions, _width, _height, texture);
        }
        finally
        {
            EndContext();
        }
    }

    private void DestroyTarget()
    {
        BeginContext();
        try
        {
            _target?.Delete();
            _target = null;
        }
        finally
        {
            EndContext();
        }
    }
}
