using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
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

    protected abstract string Title { get; }

    protected abstract Task RunAsync();

    public override async void _Ready()
    {
        var log = new ErrorLog();
        OS.AddLogger(log);
        try
        {
            await RunAsync();
        }
        catch (Exception exception)
        {
            _failures.Add(exception.ToString());
        }

        OS.RemoveLogger(log);
        _failures.AddRange(log.Errors.Select(error => $"This error was logged: {error}"));
        foreach (string failure in _failures)
        {
            GD.PushError($"[NoesisGUI {Title}] FAIL: {failure}");
        }

        if (_failures.Count == 0)
        {
            GD.Print($"[NoesisGUI {Title}] PASS");
        }

        GetTree().Quit(_failures.Count == 0 ? 0 : 1);
    }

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

    protected async Task WaitForFrames(int count)
    {
        for (var index = 0; index < count; index++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private sealed partial class ErrorLog : Logger
    {
        private readonly ConcurrentQueue<string> _errors = new(); // the engine logs from several threads

        public IEnumerable<string> Errors => _errors;

        public override void _LogError(string function, string file, int line, string code, string rationale, bool editorNotify, int errorType, Godot.Collections.Array<ScriptBacktrace> scriptBacktraces)
        {
            if (errorType != (int) ErrorType.Warning)
            {
                _errors.Enqueue(string.IsNullOrEmpty(rationale) ? $"{code} ({function})" : rationale);
            }
        }
    }
}
