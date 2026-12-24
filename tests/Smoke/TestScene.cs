using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Godot;

// Smoke scripts belong to the plugin assembly even though their resources live under tests/.
// ReSharper disable once CheckNamespace
namespace NoesisGodot.Smoke;

/// <summary>
/// Runs one test in the engine and ends the process, with exit code 0 when everything passed. An error in the log fails the run as well,
/// because Noesis and Godot report most of their problems only there.
/// </summary>
public abstract partial class TestScene : Node
{
    private readonly List<string> _failures = [];
    private readonly ErrorLog _log = new();

    /// <summary>The arguments "-- --zero-copy=off" test the copy through the CPU, which is otherwise only the fallback.</summary>
    protected static bool ZeroCopy { get; } = !OS.GetCmdlineUserArgs().Contains("--zero-copy=off");

    private ulong _lastFrame;

    protected abstract string Title { get; }

    protected abstract Task RunAsync();

    // Runs before the views of the scene start.
    public override void _EnterTree() => ProjectSettings.SetSetting("noesis_gui/rendering/zero_copy", ZeroCopy);

    public override async void _Ready()
    {
        OS.AddLogger(_log);
        try
        {
            await RunAsync();
        }
        catch (Exception exception)
        {
            _failures.Add(exception.ToString());
        }

        OS.RemoveLogger(_log);
        _failures.AddRange(TakeErrors().Select(error => $"This error was logged: {error}"));
        foreach (string failure in _failures)
        {
            GD.PushError($"[NoesisGUI {Title}] FAIL: {failure}");
        }

        if (_failures.Count == 0)
        {
            GD.Print($"[NoesisGUI {Title}] PASS");
        }

        int exitCode = _failures.Count == 0 ? 0 : 1;
        if (DisplayServer.GetName() == "Wayland")
        {
            // Godot 4.8 sometimes waits forever for its Wayland thread when it closes, even in an empty project. Environment.Exit is no way
            // around that: with .NET 11 it crashes, because Godot still calls .NET while the process ends.
            EndProcess(exitCode);
        }

        GetTree().Quit(exitCode);
    }

    // Godot 4.8 waits only 2 seconds for Metal to finish a frame. Then it goes on and may change or free what the graphics card still uses, which
    // can crash the game (https://github.com/godotengine/godot/issues/119436). An exported game does not log that, so this shows it.
    public override void _Process(double delta)
    {
        ulong now = Time.GetTicksMsec();
        if (_lastFrame != 0 && now - _lastFrame >= 1900)
        {
            GD.Print($"[NoesisGUI {Title}] A frame took {now - _lastFrame} ms");
        }

        _lastFrame = now;
    }

    /// <summary>Ends the process at once, without the cleanup of Godot and .NET.</summary>
    [DllImport("libc", EntryPoint = "_exit")]
    private static extern void EndProcess(int exitCode);

    /// <summary>Records a failure and goes on.</summary>
    protected void Check(bool condition, string failure)
    {
        if (!condition)
        {
            _failures.Add(failure);
        }
    }

    /// <summary>Ends the test when the rest of it makes no sense without this condition.</summary>
    protected static void Require(bool condition, string failure)
    {
        if (!condition)
        {
            throw new InvalidOperationException(failure);
        }
    }

    /// <summary>Takes the errors with this text out of the log. A test that causes an error on purpose has to do that, or it fails the run.</summary>
    protected string[] TakeErrors(string text = "") => _log.TakeErrors(text);

    protected async Task WaitForFrames(int count)
    {
        for (var index = 0; index < count; index++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    /// <summary>
    /// Waits until Godot has drawn this many frames, and returns false when that does not happen within 5 seconds. Not every process frame draws
    /// one: on Wayland, Godot waits until the compositor wants a new picture.
    /// </summary>
    protected async Task<bool> WaitForDrawnFrames(int count)
    {
        int lastFrame = Engine.GetFramesDrawn() + count;
        ulong timeLimit = Time.GetTicksMsec() + 5000;
        while (Engine.GetFramesDrawn() < lastFrame && Time.GetTicksMsec() < timeLimit)
        {
            await WaitForFrames(1);
        }

        return Engine.GetFramesDrawn() >= lastFrame;
    }

    private sealed partial class ErrorLog : Logger
    {
        private readonly ConcurrentQueue<string> _errors = new(); // the engine logs from several threads

        public string[] TakeErrors(string text)
        {
            var errors = new List<string>();
            for (int count = _errors.Count; count > 0 && _errors.TryDequeue(out string error); count--)
            {
                if (error.Contains(text))
                {
                    errors.Add(error);
                }
                else
                {
                    _errors.Enqueue(error);
                }
            }

            return [.. errors];
        }

        public override void _LogError(string function, string file, int line, string code, string rationale, bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> scriptBacktraces)
        {
            if (errorType != (int) ErrorType.Warning)
            {
                _errors.Enqueue(string.IsNullOrEmpty(rationale) ? $"{code} ({function})" : rationale);
            }
        }
    }
}
