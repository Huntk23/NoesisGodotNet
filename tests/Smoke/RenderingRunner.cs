using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Godot;

// Smoke scripts belong to the plugin assembly even though their resources live under tests/.
// ReSharper disable once CheckNamespace
namespace NoesisGodot.Smoke;

/// <summary>
/// Draws the page Rendering.xaml, where each cell shows one thing that a render backend has to support, and compares it with Rendering.png.
/// The arguments "-- --save=FILE" save the picture instead. The one in the repository comes from the OpenGL renderer that is part of Noesis.
/// </summary>
public partial class RenderingRunner : TestScene
{
    private const string ExpectedPicture = "res://tests/Smoke/UI/Rendering.png";
    private static readonly Vector2I PageSize = new(960, 512);

    // At this scale no edge runs exactly through the middle of a pixel. OpenGL gives such pixels to the shape on the other side of the edge.
    private const float Scale = 1.5f;

    // Graphics cards round colors and edges in their own way, so the pictures are never exactly equal.
    private const int ColorTolerance = 16; // of 255
    private const double MaxChangedPixels = 0.01;
    private const double MaxMeanDifference = 1.0; // of 255

    protected override string Title => "Rendering";

    protected override async Task RunAsync()
    {
        if (DisplayServer.GetName() == "headless")
        {
            GD.Print("[NoesisGUI Rendering] Nothing to compare: Godot does not keep textures up to date in headless mode.");
            return;
        }

        using var host = new NoesisViewHost();
        Require(host.Init("res://tests/Smoke/UI/Rendering.xaml", PageSize, "Rendering"), "The page did not load.");
        AddManyShapes((Noesis.Canvas) host.Root.FindName("ManyShapesCanvas"));
        await RenderAsync(host);
        host.Resize((Vector2I) ((Vector2) PageSize * Scale), Scale);
        await RenderAsync(host);

        Image picture = host.Texture.GetImage();
        if (host.OutputIsFlipped)
        {
            picture.FlipY();
        }

        string saveArgument = OS.GetCmdlineUserArgs().FirstOrDefault(argument => argument.StartsWith("--save="));
        if (saveArgument != null)
        {
            Require(picture.SavePng(saveArgument["--save=".Length..]) == Error.Ok, "The picture could not be saved.");
            return;
        }

        var expected = new Image();
        Require(expected.LoadPngFromBuffer(FileAccess.GetFileAsBytes(ExpectedPicture)) == Error.Ok, $"{ExpectedPicture} could not be read.");
        Require(picture.GetSize() == expected.GetSize(), $"The picture has the size {picture.GetSize()} instead of {expected.GetSize()}.");
        CompareCells(host, picture, expected);
    }

    /// <summary>More than the 512 KB of vertices that Noesis sends in one piece.</summary>
    private static void AddManyShapes(Noesis.Canvas canvas)
    {
        for (var row = 0; row < 26; row++)
        {
            var squares = new StringBuilder();
            for (var column = 0; column < 400; column++)
            {
                squares.Append(FormattableString.Invariant($"M{column * 2.4f},{row * 2.4f} h1.6 v1.6 h-1.6 z "));
            }

            canvas.Children.Add(new Noesis.Path { Data = Noesis.Geometry.Parse(squares.ToString()), Fill = Noesis.Brushes.Orange });
        }
    }

    private async Task RenderAsync(NoesisViewHost host)
    {
        // Fonts and images arrive after the first frame.
        for (var frame = 0; frame < 4; frame++)
        {
            Require(host.RenderFrame(), $"{host.RenderingStatus.BackendName} did not produce a frame.");
            await WaitForDrawnFrames(1);
        }
    }

    private void CompareCells(NoesisViewHost host, Image picture, Image expected)
    {
        byte[] pixels = picture.GetData();
        byte[] expectedPixels = expected.GetData();
        var cells = ((Noesis.Panel) host.Root.FindName("Cells")).Children.Cast<Noesis.FrameworkElement>().ToList();
        var results = cells.Select(cell => (cell.Name, Difference: Measure(GetPixelArea(cell, host.Root), picture.GetWidth(), pixels, expectedPixels))).ToList();
        foreach ((string name, CellDifference difference) in results)
        {
            Check(difference.IsSmall, $"The cell {name} looks different: {difference}.");
        }

        (string worst, CellDifference largest) = results.MaxBy(result => result.Difference.Mean);
        GD.Print($"[NoesisGUI Rendering] {host.RenderingStatus.BackendName}: compared {results.Count} cells. Largest difference in {worst}: {largest}.");
    }

    private static Rect2I GetPixelArea(Noesis.FrameworkElement cell, Noesis.UIElement root)
    {
        Noesis.Point corner = cell.TranslatePoint(new Noesis.Point(0, 0), root);
        return new Rect2I((int) (corner.X * Scale), (int) (corner.Y * Scale), (int) (cell.ActualWidth * Scale), (int) (cell.ActualHeight * Scale));
    }

    private static CellDifference Measure(Rect2I area, int stride, byte[] pixels, byte[] expectedPixels)
    {
        long total = 0;
        var changed = 0;
        for (int y = area.Position.Y; y < area.End.Y; y++)
        {
            for (int x = area.Position.X; x < area.End.X; x++)
            {
                var difference = 0;
                for (int index = (y * stride + x) * 4, end = index + 4; index < end; index++)
                {
                    difference = Math.Max(difference, Math.Abs(pixels[index] - expectedPixels[index]));
                }

                total += difference;
                changed += difference > ColorTolerance ? 1 : 0;
            }
        }

        return new CellDifference(total / (double) area.Area, changed / (double) area.Area);
    }

    private readonly record struct CellDifference(double Mean, double ChangedPixels)
    {
        public bool IsSmall => Mean <= MaxMeanDifference && ChangedPixels <= MaxChangedPixels;

        public override string ToString() => FormattableString.Invariant($"{Mean:F2}/255 on average, {ChangedPixels:P1} of the pixels by more than {ColorTolerance}/255");
    }
}
