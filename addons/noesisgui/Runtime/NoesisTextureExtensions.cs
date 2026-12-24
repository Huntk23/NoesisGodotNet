#nullable disable
using Godot;

namespace NoesisGodot;

/// <summary>Shows textures and viewports of the game in XAML.</summary>
public static class NoesisTextureExtensions
{
    /// <summary>
    /// Returns an image for XAML that shows this texture, for example an icon, a part of an atlas, a picture that your code draws, or a video.
    /// It follows every change of the texture. Use it on the main thread.
    /// </summary>
    public static Noesis.ImageSource ToImageSource(this Texture2D texture) => GodotImage.GetSource(texture);

    /// <summary>
    /// Returns an image for XAML that shows what this viewport renders, for example a minimap or a 3D character. With the update mode
    /// "When Visible", which is the default, the viewport renders while a view shows it. Use it on the main thread.
    /// </summary>
    public static Noesis.ImageSource ToImageSource(this SubViewport viewport) => GodotImage.GetSource(viewport);
}
