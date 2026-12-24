#nullable disable
using Godot;

namespace NoesisGodot;

/// <summary>
/// Copies the pixels through the CPU into a Godot ImageTexture. This works under every Godot renderer, at the cost of one GPU-to-CPU copy and
/// one upload per drawn frame.
/// </summary>
internal sealed class GLReadbackBackend(GLReadbackBackend.ContextProvider getIsolatedContext) : GLBackend
{
    public delegate GLContext ContextProvider();

    private byte[] _pixels;
    private Image _image;

    // Nothing here needs a shared context, but the event handlers of the UI do (see GLBackend.Update).
    protected override GLContext GetContext() => GodotGL.Probe().IsSupported ? GodotGL.SharedContext : getIsolatedContext();

    protected override uint CreateOutput(int width, int height)
    {
        _pixels = new byte[width * height * 4];
        _image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, _pixels);
        if (Output.GetSize() == Vector2.Zero && DisplayServer.GetName() != "headless")
        {
            // Godot does not draw a texture without a size, so the first frame would come too late. In headless mode it draws nothing, and a
            // texture keeps its first image there.
            using var blank = Image.CreateEmpty(1, 1, false, Image.Format.Rgba8);
            Output.SetImage(blank);
        }

        // Godot keeps showing the previous frame until the next one is drawn.
        return 0;
    }

    protected override void FinishFrame(GLFunctions gl, GLRenderTarget target) => target.ReadPixels(_pixels);

    public override void Publish()
    {
        _image.SetData(_image.GetWidth(), _image.GetHeight(), false, Image.Format.Rgba8, _pixels);
        if (Output.GetSize() != _image.GetSize())
        {
            Output.SetImage(_image);
        }
        else
        {
            Output.Update(_image);
        }
    }
}
