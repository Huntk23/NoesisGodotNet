using System;
using System.Threading.Tasks;
using Godot;

// Smoke scripts belong to the plugin assembly even though their resources live under tests/.
// ReSharper disable once CheckNamespace
namespace NoesisGodot.Smoke;

/// <summary>Shows textures and viewports of the game in XAML, changes them, and checks that the view follows and that it rests in between.</summary>
public partial class TextureRunner : TestScene
{
    private sealed class ViewModel
    {
        public Noesis.ImageSource Drawing { get; init; }
        public Noesis.ImageSource Part { get; init; }
        public Noesis.ImageSource SmallPhoto { get; init; }
        public Noesis.ImageSource SmallIcon { get; init; }
        public Noesis.ImageSource Preview { get; init; }
    }

    private static readonly Color Background = new("808080");
    private static readonly Color HalfRed = new("ff000080");
    private static readonly Color HalfGreen = new("00ff0080");
    private static readonly Color HalfBlue = new("0000ff80");
    private static readonly Color[] AtlasColors = [Colors.Yellow, Colors.Cyan, Colors.Magenta];

    private NoesisView _view;

    protected override string Title => "Textures";

    protected override async Task RunAsync()
    {
        ImageTexture drawing = ImageTexture.CreateFromImage(CreatePicture(8, HalfRed));
        ImageTexture sheet = ImageTexture.CreateFromImage(CreatePicture(16, AtlasColors));
        var part = new AtlasTexture { Atlas = sheet, Region = new Rect2(16f, 0f, 16f, 16f) };
        var viewport = new SubViewport { Size = new Vector2I(32, 32), TransparentBg = true };
        var content = new ColorRect { Color = HalfGreen, Size = new Vector2(64f, 64f) };
        viewport.AddChild(content);
        AddChild(viewport);

        var viewModel = new ViewModel
        {
            Drawing = drawing.ToImageSource(),
            Part = part.ToImageSource(),
            SmallPhoto = CreateStripes(Image.Format.Rgb8).ToImageSource(),
            SmallIcon = CreateStripes(Image.Format.Rgba8).ToImageSource(),
            Preview = viewport.ToImageSource(),
        };
        Check(ReferenceEquals(drawing.ToImageSource(), viewModel.Drawing), "The same texture has two image sources.");
        _view = new NoesisView { Xaml = "res://tests/Smoke/UI/Textures.xaml", ViewModel = viewModel, Size = new Vector2(200f, 100f) };
        AddChild(_view);
        if (DisplayServer.GetName() == "headless")
        {
            await WaitForFrames(5);
            GD.Print("[NoesisGUI Textures] No colors to check: Godot does not keep textures up to date in headless mode.");
            return;
        }

        await CheckColorAsync(20, 20, HalfRed, "A drawing");
        await CheckColorAsync(58, 8, Colors.Cyan, "A part of an atlas");
        await CheckColorAsync(4, 54, Colors.White.Darkened(0.25f), "A picture that is drawn small and has mipmaps");
        await CheckColorAsync(54, 54, Colors.White.Darkened(0.25f), "An icon that is drawn small and has mipmaps");
        await CheckColorAsync(110, 10, HalfGreen, "A viewport");
        await CheckColorAsync(140, 10, Colors.Transparent, "The place next to the viewport");
        await CheckRestAsync(viewport);

        // New content
        drawing.Update(CreatePicture(8, HalfBlue));
        await CheckColorAsync(20, 20, HalfBlue, "A changed drawing");
        drawing.SetImage(CreatePicture(4, Colors.White, HalfRed));
        Check(((Noesis.BitmapSource) viewModel.Drawing).PixelWidth == 8, "A drawing with a new size keeps the previous one in XAML.");
        await CheckColorAsync(5, 20, Colors.White, "The left half of a new drawing");
        await CheckColorAsync(35, 20, HalfRed, "The right half of a new drawing");
        part.Region = new Rect2(32f, 0f, 16f, 16f);
        await CheckColorAsync(58, 8, Colors.Magenta, "Another part of the atlas");
        sheet.SetImage(CreatePicture(16, Colors.Black, Colors.White, HalfRed));
        await CheckColorAsync(58, 8, HalfRed, "A part of a changed atlas");
        content.Color = HalfBlue;
        await CheckColorAsync(110, 10, HalfBlue, "A changed viewport");
        viewport.Size = new Vector2I(64, 64);
        await CheckColorAsync(150, 50, HalfBlue, "A larger viewport");
        await CheckViewportModesAsync(viewport, content);
        await CheckReleaseAsync();

        viewport.Free();
        await CheckColorAsync(110, 10, Colors.Transparent, "A viewport that is gone");
    }

    /// <summary>A view must not draw while nothing changes. A viewport with "When Visible" changes in every frame.</summary>
    private async Task CheckRestAsync(SubViewport viewport)
    {
        viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        await WaitForDrawnFrames(3);
        long frames = _view.Host.DrawnFrames;
        await WaitForDrawnFrames(5);
        Check(_view.Host.DrawnFrames == frames, "The view draws although no texture changes.");
        viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible;
    }

    private async Task CheckViewportModesAsync(SubViewport viewport, ColorRect content)
    {
        var image = (Noesis.Image) _view.Root.FindName("Preview");
        Check(IsRendered(viewport), "Godot does not render the viewport although the view shows it.");
        image.Visibility = Noesis.Visibility.Collapsed;
        await WaitForDrawnFrames(3);
        Check(!IsRendered(viewport) || _view.RenderingStatus.Backend != NoesisRenderBackendKind.Native, "Godot renders the viewport although the view does not show it.");
        Noesis.ImageSource source = image.Source;
        image.Source = null;
        await WaitForDrawnFrames(3);
        Check(!IsRendered(viewport), "Godot renders the viewport although no page has it.");
        image.Source = source;
        image.Visibility = Noesis.Visibility.Visible;
        content.Color = HalfGreen;
        await CheckColorAsync(110, 10, HalfGreen, "A viewport that is shown again");
        _view.Visible = false;
        await WaitForDrawnFrames(3);
        Check(!IsRendered(viewport), "Godot renders the viewport although the view is hidden.");
        _view.Visible = true;

        viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        content.Color = HalfRed;
        await WaitForDrawnFrames(3);
        viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        await CheckColorAsync(110, 10, HalfRed, "A viewport that renders once");
        viewport.UseHdr2D = true;
        viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        content.Color = new Color(0.25f, 0.5f, 0.75f, ZeroCopy ? 0.5f : 1f); // the copy through the CPU loses some precision in half transparent parts
        await CheckColorAsync(110, 10, content.Color, "A viewport with HDR 2D");
    }

    private static bool IsRendered(SubViewport viewport) => RenderingServer.ViewportGetUpdateMode(viewport.GetViewportRid()) == RenderingServer.ViewportUpdateMode.Always;

    /// <summary>What no page and no code uses any more must not stay in memory.</summary>
    private async Task CheckReleaseAsync()
    {
        WeakReference texture = ShowForAMoment();
        await WaitForDrawnFrames(3);
        ((Noesis.Image) _view.Root.FindName("Preview")).Tag = null;
        for (var attempt = 0; attempt < 20 && texture.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await WaitForDrawnFrames(10);
        }

        Check(!texture.IsAlive, "A texture stays in memory after nobody shows it any more.");
    }

    private WeakReference ShowForAMoment()
    {
        ImageTexture texture = ImageTexture.CreateFromImage(CreatePicture(8, Colors.White));
        ((Noesis.Image) _view.Root.FindName("Preview")).Tag = texture.ToImageSource();
        return new WeakReference(texture);
    }

    /// <summary>Squares next to each other, each with one color.</summary>
    private static Image CreatePicture(int size, params Color[] colors)
    {
        Image picture = Image.CreateEmpty(size * colors.Length, size, false, Image.Format.Rgba8);
        for (var index = 0; index < colors.Length; index++)
        {
            picture.FillRect(new Rect2I(index * size, 0, size, size), colors[index]);
        }

        return picture;
    }

    /// <summary>Of 16 columns, 12 are white and 4 are black. Without mipmaps, a small copy would be only white.</summary>
    private static ImageTexture CreateStripes(Image.Format format)
    {
        Image picture = Image.CreateEmpty(128, 128, false, format);
        picture.Fill(Colors.White);
        for (var x = 12; x < 128; x += 16)
        {
            picture.FillRect(new Rect2I(x, 0, 4, 128), Colors.Black);
        }

        picture.GenerateMipmaps();
        return ImageTexture.CreateFromImage(picture);
    }

    private async Task CheckColorAsync(int x, int y, Color color, string what)
    {
        await WaitForDrawnFrames(3);
        Image picture = _view.Texture.GetImage();
        if (_view.FlipV)
        {
            picture.FlipY();
        }

        Color expected = Background.Blend(color);
        Color difference = picture.GetPixel(x, y) - expected;
        Check(Mathf.Max(Mathf.Abs(difference.R), Mathf.Max(Mathf.Abs(difference.G), Mathf.Abs(difference.B))) < 0.015f, $"{what} has the color {picture.GetPixel(x, y)} instead of {expected}.");
    }
}
