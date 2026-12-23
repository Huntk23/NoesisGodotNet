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
    private ImageTexture _texture;

    public override Texture2D Texture => _texture;

    protected override GLContext GetContext() => getContext();

    protected override uint CreateOutput(GLFunctions gl, int width, int height)
    {
        _pixels = new byte[width * height * 4];
        _image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, _pixels);
        return 0;
    }

    protected override void DestroyOutput(GLFunctions gl)
    {
        // Godot keeps showing the previous frame until the next one is drawn.
    }

    protected override void FinishFrame(GLFunctions gl, GLRenderTarget target) => target.ReadPixels(_pixels);

    protected override void PublishFrame()
    {
        _image.SetData(_image.GetWidth(), _image.GetHeight(), false, Image.Format.Rgba8, _pixels);
        if (_texture == null || _texture.GetSize() != _image.GetSize())
        {
            _texture = ImageTexture.CreateFromImage(_image);
        }
        else
        {
            _texture.Update(_image);
        }
    }
}
