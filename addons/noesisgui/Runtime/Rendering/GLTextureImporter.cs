#nullable disable
using System;
using System.Runtime.InteropServices;
using Godot;
using static NoesisGodot.GLFunctions;

namespace NoesisGodot;

/// <summary>
/// Lets Noesis draw textures of the game with OpenGL. Its device is not ours, so a view notices new content only if it comes as a new texture.
/// If Godot shares its textures, viewports and pictures without transparency need no copy.
/// </summary>
internal sealed class GLTextureImporter(GLContext context) : IGodotTextureImporter
{
    private delegate void GetTexLevelParameterProc(uint target, int level, uint name, out int value);

    private GetTexLevelParameterProc _getTexLevelParameter;
    private ulong _visibleFrame;

    public Noesis.Texture Import(GodotPicture picture, Noesis.Texture previous)
    {
        if (!picture.Rid.IsValid)
        {
            return CreateBlank(picture.Size);
        }

        if (context.IsSharedWithGodot && !picture.IsLinear && (picture.IsViewport || IsOpaque(RenderingServer.TextureGetFormat(picture.Rid))))
        {
            var name = (uint) RenderingServer.TextureGetNativeHandle(picture.Rid);
            if (name != 0)
            {
                int levels = picture.IsViewport ? 1 : GetLevelCount(name, picture.Size);
                return Noesis.RenderDeviceGL.WrapTexture(this, (IntPtr) name, picture.Size.X, picture.Size.Y, levels, isInverted: picture.IsViewport, hasAlpha: picture.IsViewport);
            }
        }

        return Copy(picture) ?? CreateBlank(picture.Size);
    }

    /// <summary>Not later, in the garbage collector: it does not know how much memory these need, and the wrong context could be current.</summary>
    public void Release(Noesis.Texture texture)
    {
        context.Begin();
        try
        {
            texture.Dispose();
        }
        finally
        {
            context.End();
        }
    }

    public bool IsVisible(Noesis.Texture texture) => _visibleFrame == Engine.GetProcessFrames();

    /// <summary>Call this in every frame in which the player sees a view.</summary>
    public void MarkVisible() => _visibleFrame = Engine.GetProcessFrames();

    private static bool IsOpaque(Image.Format format) => format is Image.Format.L8 or Image.Format.R8 or Image.Format.Rg8 or Image.Format.Rgb8 or Image.Format.Rgb565
        or Image.Format.Rf or Image.Format.Rgf or Image.Format.Rgbf or Image.Format.Rh or Image.Format.Rgh or Image.Format.Rgbh or Image.Format.Rgbe9995
        or Image.Format.Dxt1 or Image.Format.RgtcR or Image.Format.RgtcRg or Image.Format.BptcRgbf or Image.Format.BptcRgbfu
        or Image.Format.Etc or Image.Format.Etc2R11 or Image.Format.Etc2R11S or Image.Format.Etc2Rg11 or Image.Format.Etc2Rg11S or Image.Format.Etc2Rgb8;

    /// <summary>Godot does not tell whether a texture has mipmaps, and OpenGL draws it black if it does not have all that a sampler expects.</summary>
    private int GetLevelCount(uint name, Vector2I size)
    {
        const uint width = 0x1000; // GL_TEXTURE_WIDTH
        context.Begin();
        try
        {
            GLFunctions gl = context.Functions;
            _getTexLevelParameter ??= gl.Load<GetTexLevelParameterProc>("glGetTexLevelParameteriv");
            gl.BindTexture(GL_TEXTURE_2D, name);
            _getTexLevelParameter(GL_TEXTURE_2D, 1, width, out int secondWidth);
            gl.BindTexture(GL_TEXTURE_2D, 0);
            return secondWidth > 0 ? 1 + (int) Math.Log2(Math.Max(size.X, size.Y)) : 1;
        }
        finally
        {
            context.End();
        }
    }

    /// <summary>Returns null if Godot cannot read the pixels.</summary>
    private Noesis.Texture Copy(GodotPicture picture)
    {
        using Image original = RenderingServer.Texture2DGet(picture.Rid);
        if (original == null || original.IsEmpty())
        {
            return null;
        }

        using var image = (Image) original.Duplicate(); // in the editor and in headless mode, the original belongs to the texture
        if (image.IsCompressed() && image.Decompress() != Error.Ok)
        {
            GD.PushWarning($"[NoesisGUI] A texture has the format {image.GetFormat()}, which the Compatibility renderer cannot show in XAML.");
            return null;
        }

        image.Convert(Image.Format.Rgba8);
        if (picture.IsLinear)
        {
            image.LinearToSrgb();
        }

        if (!picture.IsViewport)
        {
            image.PremultiplyAlpha();
        }

        return Create(image.GetSize(), image.GetMipmapCount() + 1, image.GetData());
    }

    private Noesis.Texture CreateBlank(Vector2I size) => Create(size, 1, new byte[size.X * size.Y * 4]);

    /// <param name="size">In pixels.</param>
    /// <param name="levels">The number of mipmaps, with the picture itself.</param>
    /// <param name="pixels">RGBA. The mipmaps follow each other.</param>
    private Noesis.Texture Create(Vector2I size, int levels, byte[] pixels)
    {
        context.Begin();
        GCHandle handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            Noesis.Texture texture = context.Device.CreateTexture("Godot", (uint) size.X, (uint) size.Y, (uint) levels, Noesis.TextureFormat.RGBA8, IntPtr.Zero);
            IntPtr data = handle.AddrOfPinnedObject();
            for (var level = 0; level < levels; level++)
            {
                int width = Math.Max(size.X >> level, 1);
                int height = Math.Max(size.Y >> level, 1);
                context.Device.UpdateTexture(texture, (uint) level, 0, 0, (uint) width, (uint) height, data);
                data += width * height * 4;
            }

            return texture;
        }
        finally
        {
            handle.Free();
            context.End();
        }
    }
}
