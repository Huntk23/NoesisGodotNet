using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using NoesisGodot;

namespace TestGame;

/// <summary>
/// For a person with a real computer, for example a Mac. The game runs the test scenes with every renderer, each in a window of its own. Then
/// the page asks about what only a person can see or touch, and makes a report of both.
/// </summary>
public partial class TestPage : Node3D
{
    private static readonly string[] Scenes = ["SmokeRunner", "ViewInputRunner", "RenderingRunner", "TextureRunner"];
    private static readonly string LogFolder = Path.Combine(OS.GetUserDataDir(), "tests", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));

    private readonly CancellationTokenSource _skip = new();
    private TestReport _report;
    private Node3D _cube;
    private Vector2I _windowPosition; // of the test scenes
    private double _timeToNextUpdate;

    public override async void _Ready()
    {
        // Godot measures windows in pixels, so without this the window would be tiny on the screen of a MacBook.
        Window window = GetWindow();
        float scale = DisplayServer.ScreenGetScale(window.CurrentScreen);
        window.ContentScaleFactor = scale;
        window.Size = (Vector2I) ((Vector2) window.Size * scale).Min(DisplayServer.ScreenGetUsableRect(window.CurrentScreen).Size);
        window.MoveToCenter();
        _windowPosition = window.Position + new Vector2I((int) (610 * scale), 0); // next to the text of the page

        _cube = GetNode<Node3D>("CubeViewport/Cube");
        _report = new TestReport
        {
            Computer = DescribeComputer(),
            IsTrial = !NoesisLicense.Find().IsComplete,
            Cube = GetNode<SubViewport>("CubeViewport").ToImageSource(),
            Photo = GD.Load<Texture2D>("res://tests/Smoke/UI/Photo.png").ToImageSource(),
            RendererTests = OS.GetName() switch
            {
                "macOS" =>
                [
                    new("Metal, Forward+", "--rendering-driver", "metal", "--rendering-method", "forward_plus"),
                    new("Metal, Mobile", "--rendering-driver", "metal", "--rendering-method", "mobile"),
                    new("Vulkan (MoltenVK), Forward+", "--rendering-driver", "vulkan", "--rendering-method", "forward_plus"),
                ],
                "Windows" =>
                [
                    new("Direct3D 12, Forward+", "--rendering-driver", "d3d12", "--rendering-method", "forward_plus"),
                    new("Vulkan, Forward+", "--rendering-driver", "vulkan", "--rendering-method", "forward_plus"),
                    new("Vulkan, Mobile", "--rendering-driver", "vulkan", "--rendering-method", "mobile"),
                    new("OpenGL, Compatibility", "--rendering-method", "gl_compatibility"),
                ],
                _ =>
                [
                    new("Vulkan, Forward+", "--rendering-method", "forward_plus"),
                    new("Vulkan, Mobile", "--rendering-method", "mobile"),
                    new("OpenGL, Compatibility", "--rendering-method", "gl_compatibility"),
                ],
            },
        };
        _report.SkipRequested += _skip.Cancel;
        _report.CopyRequested += () => DisplayServer.ClipboardSet(_report.ToString());
        _report.FolderRequested += () => OS.ShellShowInFileManager(LogFolder);
        _report.Changed += SaveReport;
        GetNode<NoesisView>("View").ViewModel = _report;
        GetNode<NoesisView3D>("Panel").ViewModel = _report;

        Directory.CreateDirectory(LogFolder);
        try
        {
            // This starts without a click, so that there is a report even if the page does not work.
            for (int seconds = 10; seconds > 0; seconds--)
            {
                _report.Progress = $"In {seconds} seconds, windows begin to open and close by themselves. Please do not use the mouse and the keyboard then.";
                await Task.Delay(1000, _skip.Token);
            }

            _report.Progress = "This takes one or two minutes. Please do not use the mouse and the keyboard.";
            foreach (RendererTest test in _report.RendererTests)
            {
                await RunAsync(test);
            }
        }
        catch (OperationCanceledException)
        {
            // The person wants to go on with the second part, or closes the window.
        }

        _report.IsRunning = false;
        SaveReport(); // also in case the page itself does not work
        GetWindow()?.GrabFocus();
    }

    private void SaveReport() => File.WriteAllText(Path.Combine(LogFolder, "report.txt"), _report.ToString());

    public override void _ExitTree() => _skip.Cancel();

    public override void _Process(double delta)
    {
        _cube.Rotate(new Vector3(0.4f, 1f, 0f).Normalized(), (float) delta);
        _timeToNextUpdate -= delta;
        if (_timeToNextUpdate <= 0.0)
        {
            _timeToNextUpdate = 1.0;
            _report.Page = $"{GetNode<NoesisView>("View").RenderingStatus}, {Engine.GetFramesPerSecond():0} frames per second";
            _report.Gamepads = string.Join(", ", Input.GetConnectedJoypads().Select(id => Input.GetJoyName(id)));
        }
    }

    private async Task RunAsync(RendererTest test)
    {
        foreach (string scene in Scenes)
        {
            _skip.Token.ThrowIfCancellationRequested();
            test.Result = $"running {scene} ...";
            string log = Path.Combine(LogFolder, $"{test.Name} {scene}.log".Replace(' ', '-'));
            File.Delete(log);
            string[] project = OS.HasFeature("editor") ? ["--path", ProjectSettings.GlobalizePath("res://")] : [];
            string position = $"{_windowPosition.X},{_windowPosition.Y}";
            using Process game = Process.Start(OS.GetExecutablePath(),
                [.. project, "--log-file", log, "--position", position, .. test.Arguments, "--", $"--scene={scene}"]);
            using var timeLimit = CancellationTokenSource.CreateLinkedTokenSource(_skip.Token);
            timeLimit.CancelAfter(TimeSpan.FromMinutes(1));
            try
            {
                await game.WaitForExitAsync(timeLimit.Token);
            }
            catch (OperationCanceledException)
            {
                game.Kill();
                test.Result = "skipped";
                _skip.Token.ThrowIfCancellationRequested();
            }

            string[] lines = File.Exists(log) ? File.ReadAllLines(log) : [];
            test.Device ??= lines.FirstOrDefault(line => line.Contains(" - ") && line.Contains("Device"));
            if (!game.HasExited || game.ExitCode != 0)
            {
                string[] failures = lines.Where(line => line.Contains("FAIL: ")).Take(5).ToArray();
                test.Failures += failures.Length > 0 ? string.Join('\n', failures) + "\n" : $"{scene} ended without a result.\n";
            }
        }

        test.Result = test.Failures == "" ? "passed" : "FAILED";
    }

    private static string DescribeComputer()
    {
        var addon = new ConfigFile();
        addon.Load("res://addons/noesisgui/plugin.cfg");
        int screen = DisplayServer.WindowGetCurrentScreen();
        return $"Addon {addon.GetValue("plugin", "version", "?")}, Noesis {Noesis.GUI.GetBuildVersion()}, Godot {Engine.GetVersionInfo()["string"]}\n" +
            $"{OS.GetName()} {OS.GetVersion()}, {Engine.GetArchitectureName()}, {OS.GetProcessorName()}, {RenderingServer.GetVideoAdapterName()}\n" +
            $"Screen {DisplayServer.ScreenGetSize(screen)}, scale {DisplayServer.ScreenGetScale(screen)}, {DisplayServer.ScreenGetRefreshRate(screen):0} Hz";
    }
}
