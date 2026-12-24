using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

    // Hot reload watches this folder. Several tests can run at the same time, so each has its own.
    private static readonly string ResourceRoot = $"res://.godot/smoke-{OS.GetProcessId()}";

    protected override string Title => "Smoke";

    public override void _EnterTree()
    {
        base._EnterTree();
        if (OS.HasFeature("editor"))
        {
            ProjectSettings.SetSetting("noesis_gui/resources/root", ResourceRoot);
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(ResourceRoot));
        }
    }

    protected override async Task RunAsync()
    {
        CheckPaths();
        await CheckEmptyViewAsync(); // first, because later views use the buffers of the ones before them
        CheckImportedXaml();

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
        Require(view.Host.DrawnFrames > 0, "The initial frame was not drawn.");
        RequireTextureSize(view, InitialSize, "initial render");
        RequireReadyRenderingStatus(view, "initial render");
        RequireIntendedTransferMode(view);
        NoesisRenderBackendKind selectedBackend = view.RenderingStatus.Backend;
        NoesisRenderTransferMode selectedTransferMode = view.RenderingStatus.TransferMode;

        // Tweens and containers do this after the view has drawn its frame. The view must stay visible until it draws the next one.
        view.Size = ResizedSize;
        RequireTextureSize(view, InitialSize, "changing the size");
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

        if (DisplayServer.GetName() != "headless")
        {
            await CheckFirstFrameAsync();
        }

        await CheckClosingOtherViewsAsync();
        if (OS.HasFeature("editor"))
        {
            await CheckHotReloadAsync();
        }

        // The game must close although most of these tasks are still waiting for a free thread then. Otherwise this run never ends.
        for (var index = 0; index < 20; index++)
        {
            WorkerThreadPool.AddTask(Callable.From(() => OS.DelayMsec(50)));
        }
    }

    /// <summary>Noesis makes the first folder of a full path lower case.</summary>
    private static void CheckPaths()
    {
        string path = GodotResourceUtil.ToResPath("res://properties/AssemblyInfo.cs");
        Require(path == "res://Properties/AssemblyInfo.cs", $"The path of a file in 'Properties' became {path}.");
    }

    /// <summary>A UI can be empty at first, for example a HUD.</summary>
    private async Task CheckEmptyViewAsync()
    {
        NoesisView view = AddView("EmptyView");
        view.Root.Visibility = Noesis.Visibility.Hidden;
        await WaitForFrames(2);
        Require(view.Host.DrawnFrames > 0, "An empty UI was not drawn.");
        view.Free();
    }

    /// <summary>
    /// Exported games have only the imported XAML files. All of them must load, and stay loaded. When the garbage collector frees one while another
    /// one loads, Godot fails with "Could not create C# script", and a page is missing.
    /// </summary>
    private static void CheckImportedXaml()
    {
        const string folder = "res://tests/Smoke/UI";
        string[] files = DirAccess.GetFilesAt(folder).Select(file => file.TrimSuffix(".import")).Where(file => file.EndsWith(".xaml")).Distinct().ToArray();
        Require(files.Length > 1, $"There are {files.Length} XAML files in {folder}.");
        var provider = new GodotXamlProvider();
        foreach (string file in files)
        {
            Require(provider.OpenImported($"{folder}/{file}") is { Length: > 0 }, $"The imported {file} did not load.");
        }

        // Always wait after a collection. If another one starts while the objects of this one are still being freed, Godot sometimes damages the
        // memory of .NET (https://github.com/godotengine/godot/issues/125385).
        GC.Collect();
        GC.WaitForPendingFinalizers();
        string[] freed = files.Where(file => !ResourceLoader.HasCached($"{folder}/{file}")).ToArray();
        Require(freed.Length == 0, $"The garbage collector freed these imported files: {string.Join(", ", freed)}");
        GC.KeepAlive(provider);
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

    /// <summary>
    /// The first picture on the screen must show the page, also when the view starts after _Process, like in a new scene. Otherwise the game would
    /// flash through between two pages.
    /// </summary>
    private async Task CheckFirstFrameAsync()
    {
        await ToSignal(GetTree().CreateTimer(0.01), SceneTreeTimer.SignalName.Timeout); // timers run after _Process
        NoesisView view = AddView("LateView");
        var panel = new NoesisView3D { Name = "LatePanel", Xaml = view.Xaml };
        AddChild(panel);
        Require(await WaitForDrawnFrames(1), "Godot did not draw a new view.");
        Require(view.Host.DrawnFrames > 0, "A view was not drawn in its first frame.");
        Color color = GetViewport().GetTexture().GetImage().GetPixel(8, 8);
        Require(Math.Abs(color.G8 - 0x24) <= 2 && Math.Abs(color.B8 - 0x36) <= 2, $"The first frame of a view has the color #{color.ToHtml(false)} instead of #142436.");
        Require(panel.GetChild<MeshInstance3D>(0).Visible, "The first frame of a 3D panel is empty.");
        view.Free();
        panel.Free();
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

    /// <summary>A saved file must show up in every view that uses it, whatever the XAML of the view calls the file.</summary>
    private async Task CheckHotReloadAsync()
    {
        const string namespaces = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
        string folder = ProjectSettings.GlobalizePath(ResourceRoot);
        var views = new Dictionary<string, NoesisView>();
        SaveStyle(100);
        foreach (string source in new[] { "Style.xaml", "/Style.xaml", $"{ResourceRoot}/Style.xaml", "/Game;component/Style.xaml" })
        {
            string page = $"Page{views.Count}.xaml";
            File.WriteAllText($"{folder}/{page}",
                $"<Grid {namespaces} Background='Red'><Grid.Resources><ResourceDictionary Source='{source}' /></Grid.Resources><Border x:Name='Box' Style='{{StaticResource Box}}' /></Grid>");
            views[source] = new NoesisView { Xaml = page };
            AddChild(views[source]);
        }

        // A page can also have an error when the game starts.
        File.WriteAllText($"{folder}/Broken.xaml", $"<Broken {namespaces} />");
        var broken = new NoesisView { Xaml = "Broken.xaml" };
        AddChild(broken);
        string errors = string.Join(' ', TakeErrors("Broken.xaml"));
        Require(broken.Root == null && errors.Contains("failed to load 'Broken.xaml': Broken.xaml(1,1): Unknown element"), $"A page with an unknown element logged '{errors}'.");
        File.WriteAllText($"{folder}/Broken.xaml", $"<StillBroken {namespaces} />");
        await WaitUntilAsync(() => ShowsError(broken));
        Require(ShowsError(broken), "A page that still has an error after it was saved does not show the error.");
        TakeErrors("Broken.xaml");
        File.Copy($"{folder}/Page0.xaml", $"{folder}/Broken.xaml", true);
        views["Style.xaml, in a page that had an error,"] = broken;

        await RequireWidthAsync(100);
        Require(!ShowsError(broken), "The page that had an error still shows it after it was corrected.");
        SaveStyle(200);
        await RequireWidthAsync(200);
        foreach (NoesisView view in views.Values)
        {
            view.Free();
        }

        Directory.Delete(folder, true);

        void SaveStyle(int width) =>
            File.WriteAllText($"{folder}/Style.xaml", $"<ResourceDictionary {namespaces}><Style x:Key='Box' TargetType='Border'><Setter Property='Width' Value='{width}' /></Style></ResourceDictionary>");

        async Task RequireWidthAsync(float width)
        {
            await WaitUntilAsync(() => views.Values.All(view => GetWidth(view) == width));
            foreach ((string source, NoesisView view) in views)
            {
                Require(GetWidth(view) == width, $"The view with the style '{source}' has the width {GetWidth(view)} instead of {width}.");
            }
        }

        async Task WaitUntilAsync(Func<bool> condition)
        {
            for (var tries = 0; tries < 50 && !condition(); tries++)
            {
                await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
            }
        }

        static float? GetWidth(NoesisView view) => (view.Root?.FindName("Box") as Noesis.Border)?.ActualWidth;

        static bool ShowsError(NoesisView view) => view.GetChildren().OfType<Label>().Any(label => label.Visible);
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
