using System;
using System.Threading.Tasks;
using Godot;

// Smoke scripts belong to the plugin assembly even though their resources live under tests/.
// ReSharper disable once CheckNamespace
namespace NoesisGodot.Smoke;

/// <summary>
/// Opt-in engine smoke test for the complete NoesisView lifecycle. The process exit code makes it suitable for
/// platform runners once Godot and the native Noesis runtime are provisioned there.
/// </summary>
public partial class SmokeRunner : TestScene
{
    private static readonly Vector2I InitialSize = new(320, 180);
    private static readonly Vector2I ResizedSize = new(640, 360);

    protected override string Title => "Smoke";

    protected override async Task RunAsync()
    {
        var view = new NoesisView
        {
            Name = "SmokeView",
            Xaml = "res://tests/Smoke/UI/Smoke.xaml",
            AlwaysRender = false,
            Size = InitialSize,
        };

        AddChild(view);
        await WaitForFrames(2);

        Require(view.View != null, "Noesis view was not created.");
        Require(view.Root != null, "XAML root was not loaded.");
        Require(view.Texture != null, "Initial frame did not produce a Godot texture.");
        RequireTextureSize(view, InitialSize, "initial render");
        RequireReadyRenderingStatus(view, "initial render");
        RequireIntendedTransferMode(view);
        NoesisRenderBackendKind selectedBackend = view.RenderingStatus.Backend;
        NoesisRenderTransferMode selectedTransferMode = view.RenderingStatus.TransferMode;

        view.Size = ResizedSize;
        view.RequestRedraw();
        await WaitForFrames(2);
        RequireTextureSize(view, ResizedSize, "resize");
        RequireRenderingStatusUnchanged(view, selectedBackend, selectedTransferMode, "resize");

        var previousView = view.View;
        var previousRoot = view.Root;
        view.ReloadXaml();
        await WaitForFrames(2);

        Require(view.View != null, "Reload discarded the active view.");
        Require(view.Root != null, "Reload discarded the XAML root.");
        Require(!ReferenceEquals(previousView, view.View), "Reload did not replace the Noesis view.");
        Require(!ReferenceEquals(previousRoot, view.Root), "Reload did not replace the XAML root.");
        RequireTextureSize(view, ResizedSize, "reload");
        RequireRenderingStatusUnchanged(view, selectedBackend, selectedTransferMode, "reload");

        await CheckIdleFramesAsync(view);
        if (DisplayServer.GetName() != "headless")
        {
            await CheckChangesWhileMinimizedAsync(view);
            await CheckLowProcessorModeAsync(view);
            await CheckTexturesFromEventHandlerAsync(view);
        }

        RemoveChild(view);
        Require(view.View == null, "Removing the node did not dispose its Noesis view.");
        Require(view.Root == null, "Removing the node did not release its XAML root.");
        Require(view.Texture == null, "Removing the node did not release its render texture.");
        Require(!view.RenderingStatus.IsReady, "Removing the node left its rendering status ready.");
        Require(view.RenderingStatus.Backend == NoesisRenderBackendKind.None, "Removing the node retained its selected backend.");
        Require(view.RenderingStatus.TransferMode == NoesisRenderTransferMode.None, "Removing the node retained its transfer mode.");

        view.Free();
        Require(!IsInstanceValid(view), "Godot node was not freed.");

        await CheckClosingOtherViewsAsync();
    }

    /// <summary>A static UI must not be drawn again and again, and a change must still show up.</summary>
    private async Task CheckIdleFramesAsync(NoesisView view)
    {
        view.AlwaysRender = true;
        await WaitForFrames(10); // let animations that start with the view finish

        long drawnFrames = view.Host.DrawnFrames;
        await WaitForFrames(10);
        Require(view.Host.DrawnFrames == drawnFrames, $"A static view was drawn {view.Host.DrawnFrames - drawnFrames} times in 10 frames.");

        view.Root.Opacity = 0.5f;
        await WaitForFrames(2);
        Require(view.Host.DrawnFrames > drawnFrames, "Changing the UI did not draw a new frame.");

        drawnFrames = view.Host.DrawnFrames;
        view.RequestRedraw();
        await WaitForFrames(2);
        Require(view.Host.DrawnFrames == drawnFrames + 1, "RequestRedraw() did not draw exactly one new frame.");
    }

    /// <summary>Godot draws nothing while its window is minimized. What changed in the meantime must show up afterwards.</summary>
    private async Task CheckChangesWhileMinimizedAsync(NoesisView view)
    {
        view.AlwaysRender = false;
        RenderingServer.RenderLoopEnabled = false;
        foreach (float opacity in new[] { 0.75f, 1f })
        {
            view.Root.Opacity = opacity;
            view.RequestRedraw();
            await WaitForFrames(2);
        }

        RenderingServer.RenderLoopEnabled = true;
        Require(await WaitForDrawnFrames(3), "Godot did not draw again.");
        float alpha = view.Texture.GetImage().GetPixel(20, 20).A;
        Require(Mathf.IsEqualApprox(alpha, 1f), $"A change in a minimized window was lost: the opacity is {alpha} instead of 1.");
    }

    /// <summary>In this mode Godot redraws the screen only after a change that it knows of, and it does not see what is drawn into a texture.</summary>
    private async Task CheckLowProcessorModeAsync(NoesisView view)
    {
        OS.LowProcessorUsageMode = true;
        await WaitForFrames(20);
        view.Root.Opacity = 0.5f;
        view.RequestRedraw();
        Require(await WaitForDrawnFrames(1), "In low processor mode, a change of the UI did not reach the screen.");
        OS.LowProcessorUsageMode = false;
    }

    /// <summary>
    /// Event handlers of the UI can create textures and viewports for the game, for example to show a character in a menu. Some run in the
    /// middle of the update.
    /// </summary>
    private async Task CheckTexturesFromEventHandlerAsync(NoesisView view)
    {
        ImageTexture picture = null;
        SubViewport viewport = null;
        view.View.Rendering += CreateTextures;
        view.RequestRedraw();
        await WaitForFrames(1);
        Require(await WaitForDrawnFrames(3), "Godot did not draw the viewport.");

        Require(picture != null, "The event handler did not run.");
        Color color = picture.GetImage().GetPixel(8, 8);
        Require(color == Colors.Red, $"A texture from an event handler has the color {color} instead of red.");
        color = viewport.GetTexture().GetImage().GetPixel(8, 8);
        Require(color == Colors.Blue, $"A viewport from an event handler has the color {color} instead of blue.");
        viewport.Free();

        void CreateTextures(object sender, Noesis.EventArgs e)
        {
            view.View.Rendering -= CreateTextures;
            var image = Image.CreateEmpty(16, 16, false, Image.Format.Rgba8);
            image.Fill(Colors.Red);
            picture = ImageTexture.CreateFromImage(image);
            viewport = new SubViewport { Size = new Vector2I(16, 16), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            viewport.AddChild(new ColorRect { Size = new Vector2(16, 16), Color = Colors.Blue });
            AddChild(viewport);
        }
    }

    /// <summary>Closing a view must not touch the GPU resources of the views that stay open.</summary>
    private async Task CheckClosingOtherViewsAsync()
    {
        NoesisView kept = AddView("KeptView");
        await WaitForFrames(3);
        byte[] expected = kept.Texture.GetImage().GetData();
        Require(expected.AsSpan().ContainsAnyExcept((byte) 0), "The view that stays open is blank.");

        for (var round = 1; round <= 5; round++)
        {
            NoesisView closed = AddView($"ClosedView{round}");
            await WaitForFrames(2);
            closed.Free();
            // Noesis releases its native objects after .NET collected the managed ones that own them.
            GC.Collect();
            GC.WaitForPendingFinalizers();

            kept.RequestRedraw();
            await WaitForFrames(2);
            Require(kept.Texture.GetImage().GetData().AsSpan().SequenceEqual(expected), $"Closing view {round} changed what another view shows.");
        }

        kept.Free();
    }

    private NoesisView AddView(string name)
    {
        var view = new NoesisView { Name = name, Xaml = "res://tests/Smoke/UI/Smoke.xaml", Size = InitialSize };
        AddChild(view);
        return view;
    }

    private static void RequireTextureSize(NoesisView view, Vector2I expected, string operation)
    {
        Require(view.Texture != null, $"{operation} did not produce a texture.");
        Require(view.Texture.GetSize() == expected, $"{operation} produced {view.Texture.GetSize()}, expected {expected}.");
    }

    private static void RequireReadyRenderingStatus(NoesisView view, string operation)
    {
        NoesisRenderingStatus status = view.RenderingStatus;
        Require(status.IsReady, $"{operation} did not report a ready rendering status: {status}");
        Require(status.Backend != NoesisRenderBackendKind.None, $"{operation} did not report a render backend.");
        Require(status.TransferMode != NoesisRenderTransferMode.None, $"{operation} did not report a transfer mode.");
        Require(status.IsZeroCopy == (status.TransferMode == NoesisRenderTransferMode.ZeroCopy), $"{operation} reported inconsistent zero-copy state.");
        Require(!string.IsNullOrWhiteSpace(status.BackendName), $"{operation} did not report a backend name.");
        Require(!string.IsNullOrWhiteSpace(status.ToString()), $"{operation} produced an empty rendering summary.");
    }

    /// <summary>A view that uses the fallback without need still looks right, so nobody would notice.</summary>
    private static void RequireIntendedTransferMode(NoesisView view)
    {
        bool canShare = RenderingServer.GetRenderingDevice() != null || RenderingServer.GetCurrentRenderingDriverName() == "opengl3";
        NoesisRenderTransferMode intended = ZeroCopy && canShare ? NoesisRenderTransferMode.ZeroCopy : NoesisRenderTransferMode.CpuReadback;
        Require(view.RenderingStatus.TransferMode == intended, $"The view should use {intended}: {view.RenderingStatus}");
    }

    private static void RequireRenderingStatusUnchanged(NoesisView view, NoesisRenderBackendKind expectedBackend, NoesisRenderTransferMode expectedTransferMode, string operation)
    {
        RequireReadyRenderingStatus(view, operation);
        Require(view.RenderingStatus.Backend == expectedBackend, $"{operation} changed the selected render backend.");
        Require(view.RenderingStatus.TransferMode == expectedTransferMode, $"{operation} changed the render transfer mode.");
    }
}
