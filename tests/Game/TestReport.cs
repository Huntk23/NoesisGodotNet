using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace TestGame;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;

    protected void Set<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        field = value;
        Notify(name);
    }

    protected void Notify(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>What the page shows, and what the person says about it.</summary>
public sealed class TestReport : Observable
{
    private bool _isRunning = true;
    private string _progress;
    private string _page;
    private string _gamepads;
    private int _panelClicks;
    private string _copyText = "Copy the report";
    private string _notes = "";

    public TestReport()
    {
        string command = OperatingSystem.IsMacOS() ? "Cmd" : "Ctrl";
        HandChecks =
        [
            new("Picture", "Text and pictures are sharp and have the right colors, on this page and on the 3D panel. The orange cube turns."),
            new("Mouse", "Buttons light up under the mouse, the pointer changes over text boxes, and the slider can be dragged."),
            new("Scrolling", "Scroll the lists slowly and fast, with the wheel or with two fingers on a trackpad, also on the 3D panel."),
            new("Typing", $"Type é, @ and a word in a language with an input method if you have one. Mark it and use {command}+C, {command}+X, {command}+V and {command}+A."),
            new("Window", "Change the size of the window, then try full screen and a second screen. The page follows and stays sharp."),
            new("Other programs", $"Switch to another program while you hold {(OperatingSystem.IsMacOS() ? "Cmd" : "Alt")}, and come back. Then a normal click and normal typing still work."),
            new("Gamepad", "The stick and the D-pad move the focus, and the slider when it has the focus. They go on while you hold them. The lower button (A) presses, and the right one (B) closes a drop-down."),
            new("Touch screen", "Tap a button, open the drop-down, and drag the list and the slider with a finger."),
        ];
        Skip = new Command(() => SkipRequested?.Invoke());
        ClickPanel = new Command(() => PanelClicks++);
        ShowFiles = new Command(() => FolderRequested?.Invoke());
        Copy = new Command(() =>
        {
            CopyRequested?.Invoke();
            CopyText = "Copied";
        });
        foreach (HandCheck check in HandChecks)
        {
            check.PropertyChanged += (_, _) =>
            {
                Notify(nameof(HandChecksTitle));
                Changed?.Invoke();
            };
        }
    }

    public event Action SkipRequested;
    public event Action CopyRequested;
    public event Action FolderRequested;

    /// <summary>The person has checked something or written a note.</summary>
    public event Action Changed;

    public string Computer { get; init; }
    public object Cube { get; init; }
    public object Photo { get; init; }
    public RendererTest[] RendererTests { get; init; }
    public HandCheck[] HandChecks { get; }
    public IEnumerable<string> Rows { get; } = Enumerable.Range(1, 200).Select(row => $"Row {row}").ToArray();
    public bool IsTrial { get; init; }

    public ICommand Skip { get; }
    public ICommand Copy { get; }
    public ICommand ShowFiles { get; }
    public ICommand ClickPanel { get; }

    public bool IsRunning { get => _isRunning; set => Set(ref _isRunning, value); }
    public string Progress { get => _progress; set => Set(ref _progress, value); }
    public string HandChecksTitle => $"2. What only you can check ({HandChecks.Count(check => check.IsRight || check.IsWrong)} of {HandChecks.Length} done)";
    public string Page { get => _page; set => Set(ref _page, value); }
    public string Gamepads { get => _gamepads; set => Set(ref _gamepads, value); }
    public int PanelClicks { get => _panelClicks; private set => Set(ref _panelClicks, value); }
    public string CopyText { get => _copyText; private set => Set(ref _copyText, value); }

    public string Notes
    {
        get => _notes;
        set
        {
            Set(ref _notes, value);
            Changed?.Invoke();
        }
    }

    public override string ToString() => string.Join('\n',
    [
        Computer,
        $"This page: {Page}",
        $"Gamepads: {(string.IsNullOrEmpty(Gamepads) ? "none" : Gamepads)}",
        "",
        .. RendererTests.Select(test => $"{test.Name}: {test.Result}{(test.Device == null ? "" : $" ({test.Device})")}\n{test.Failures}".TrimEnd()),
        "",
        .. HandChecks.Select(check => $"{check.Name}: {(check.IsRight ? "works" : check.IsWrong ? "PROBLEM" : "not checked")}"),
        "",
        $"Notes: {Notes}",
    ]);
}

/// <summary>The test scenes with one renderer.</summary>
public sealed class RendererTest(string name, params string[] arguments) : Observable
{
    private string _result = "not tested";
    private string _failures = "";

    public string Name { get; } = name;
    public string[] Arguments { get; } = arguments;
    public string Device { get; set; }
    public string Result { get => _result; set => Set(ref _result, value); }
    public string Failures { get => _failures; set => Set(ref _failures, value); }
}

/// <summary>Something that only a person can check.</summary>
public sealed class HandCheck(string name, string text) : Observable
{
    private bool _isRight;
    private bool _isWrong;

    public string Name { get; } = name;
    public string Text { get; } = text;

    public bool IsRight
    {
        get => _isRight;
        set
        {
            Set(ref _isRight, value);
            Set(ref _isWrong, _isWrong && !value, nameof(IsWrong));
        }
    }

    public bool IsWrong
    {
        get => _isWrong;
        set
        {
            Set(ref _isWrong, value);
            Set(ref _isRight, _isRight && !value, nameof(IsRight));
        }
    }
}

public sealed class Command(Action execute) : ICommand
{
    public event EventHandler CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object parameter) => true;

    public void Execute(object parameter) => execute();
}
