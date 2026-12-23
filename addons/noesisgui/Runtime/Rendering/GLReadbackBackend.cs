using Godot;

namespace NoesisGodot;

/// <summary>
/// Renders in a private OpenGL context and copies the pixels through the CPU into a Godot ImageTexture. This works under every Godot renderer
/// and keeps Noesis and Godot GL state apart, at the cost of one GPU-to-CPU copy and one upload per drawn frame.
/// </summary>
internal sealed class GLReadbackBackend(GLReadbackBackend.ContextProvider getContext) : GLBackend
{
    public delegate GLContext ContextProvider();

    private byte[] _pixels;
    private Image _image;

    protected override GLContext GetContext() => getContext();

    protected override uint CreateOutput(int width, int height)
    {
        // Godot keeps showing the previous frame until the next one is drawn.
        _pixels = new byte[width * height * 4];
        _image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, _pixels);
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
