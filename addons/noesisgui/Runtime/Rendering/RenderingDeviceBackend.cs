#nullable disable
using Godot;

namespace NoesisGodot;

/// <summary>
/// Zero-copy render backend for Godot's Forward+ and Mobile renderers, on every platform and graphics API that they support. Noesis draws with
/// Godot's own graphics device into a texture that Godot shows in the same frame.
/// </summary>
internal sealed class RenderingDeviceBackend : INoesisRenderBackend
{
    private GodotRenderDevice _device;
    private GodotRenderDevice.ViewTarget _target;
    private int _lastFrame = -1;

    public Noesis.RenderDevice Device => _device;

    public IGodotTextureImporter Importer => _device;

    public bool OutputIsFlipped => false;

    public Texture2D Texture => _target?.Texture;

    /// <summary>
    /// Once for each frame that Godot draws. While its window is minimized it draws nothing, and the GPU commands of our frames would pile up.
    /// </summary>
    public bool CanDraw => Engine.GetFramesDrawn() != _lastFrame;

    public void Init(int width, int height)
    {
        _device = GodotRenderDevice.GetShared();
        _target = _device.CreateViewTarget(width, height);
    }

    public void Resize(int width, int height) => _device.ResizeViewTarget(_target, width, height);

    public void BeginContext()
    {
        // Godot's device has no context to switch.
    }

    public void EndContext()
    {
    }

    public bool Update(Noesis.View view, double time) => view.Update(time);

    public bool HasOldTexture => _target.HasOldTexture;

    public void MarkVisible() => _target.MarkVisible();

    public void Draw(Noesis.Renderer renderer)
    {
        _lastFrame = Engine.GetFramesDrawn();
        _device.BeginFrame(_target);
        renderer.RenderOffscreen();
        renderer.Render();
        _device.EndFrame();
    }

    /// <summary>Godot does not notice that the texture has new content. In low processor mode it would not redraw the screen.</summary>
    public void Publish() => RenderingServer.TextureSetForceRedrawIfVisible(_target.Texture.GetRid(), true);

    public void Dispose()
    {
        if (_target != null)
        {
            _device.FreeViewTarget(_target);
            _target = null;
        }
    }
}
