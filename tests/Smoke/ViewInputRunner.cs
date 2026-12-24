using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

// Smoke scripts belong to the plugin assembly even though their resources live under tests/.
// ReSharper disable once CheckNamespace
namespace NoesisGodot.Smoke;

/// <summary>
/// Opt-in engine test for how NoesisView shares input with the rest of the game, follows the window scale, and survives leaving the scene
/// tree. The process exit code is 0 when everything passes.
/// </summary>
public partial class ViewInputRunner : TestScene
{
    private const string Xaml = "res://tests/Smoke/UI/ViewInput.xaml";
    private const string OtherXaml = "res://tests/Smoke/UI/Smoke.xaml";

    // Points in view units, see ViewInput.xaml.
    private static readonly Vector2 OnFirst = new(60, 15);
    private static readonly Vector2 OnInput = new(60, 75);
    private static readonly Vector2 OnChoice = new(60, 105);
    private static readonly Vector2 OnEmptyArea = new(200, 200);
    private static readonly Vector2 OnScroller = new(340, 50);

    private SubViewport _viewport;
    private NoesisView _view;
    private Button _buttonBehind;
    private GameInputRecorder _game;
    private int _clicksBehind;

    protected override string Title => "ViewInput";

    protected override async Task RunAsync()
    {
        CheckNodeSettings();
        await CreateViewAsync();
        await CheckMouseAsync();
        await CheckTouchAsync();
        await CheckKeyboardAsync();
        await CheckClipboardAsync();
        await CheckMacShortcutsAsync();
        await CheckInputMethodAsync();
        await CheckMissingReleaseAsync("The window lost the focus", () => _viewport.PropagateNotification((int) NotificationWMWindowFocusOut), () => _viewport.PropagateNotification((int) NotificationWMWindowFocusIn));
        await CheckMissingReleaseAsync("The game was paused", () => GetTree().Paused = true, () => GetTree().Paused = false);
        await CheckMissingReleaseAsync("The view was hidden", _view.Hide, _view.Show);
        await CheckMissingReleaseAsync("The UI paused the game", () => GetTree().Paused = true, () => GetTree().Paused = false, true);
        await CheckGamepadAsync();
        await CheckHeldDirectionsAsync();
        await CheckScaleAsync();
        await CheckPauseAsync();
        await CheckReturningToTheTreeAsync();
        await CheckClosingFromTheUiAsync();
        await CheckClosingWithInputAsync();
        await CheckChangingPropertiesAsync();
        await CheckPageLoadedAsync();
        await CheckPanelAsync();
        await CheckChangingPanelPropertiesAsync();
        await CheckTypingIntoPanelAsync();
    }

    private void CheckNodeSettings()
    {
        var sceneView = GetNode<NoesisView>("SceneView");
        Check(sceneView.MouseFilter == Control.MouseFilterEnum.Ignore, $"The scene's mouse filter became {sceneView.MouseFilter}.");
        Check(sceneView.FocusMode == Control.FocusModeEnum.None, $"Focusable = false left the focus mode at {sceneView.FocusMode}.");

        var defaultView = GetNode<NoesisView>("DefaultView");
        Check(defaultView.MouseFilter == Control.MouseFilterEnum.Stop, $"The default mouse filter is {defaultView.MouseFilter}.");
        Check(defaultView.FocusMode == Control.FocusModeEnum.All, $"The default focus mode is {defaultView.FocusMode}.");

        var codeView = new NoesisView { Xaml = Xaml, MouseFilter = Control.MouseFilterEnum.Pass, FocusMode = Control.FocusModeEnum.None };
        AddChild(codeView);
        Check(codeView.MouseFilter == Control.MouseFilterEnum.Pass, $"A mouse filter set from code became {codeView.MouseFilter}.");
        Check(codeView.FocusMode == Control.FocusModeEnum.None, $"A focus mode set from code became {codeView.FocusMode}.");

        sceneView.Free();
        defaultView.Free();
        codeView.Free();
    }

    /// <summary>
    /// A Godot button fills the viewport, with the view on top of it. The window around them stays closed. It keeps the real mouse and focus of
    /// the computer away from the test, because Godot ends a click when the window loses the focus.
    /// </summary>
    private async Task CreateViewAsync()
    {
        var window = new Window { Visible = false };
        AddChild(window);
        _viewport = new SubViewport { Size = new Vector2I(400, 300) };
        window.AddChild(_viewport);
        _viewport.Notification((int) NotificationVpMouseEnter); // without the real mouse in it, Godot would drop every mouse motion
        var hud = new Control { Size = new Vector2(400, 300) };
        _viewport.AddChild(hud);

        _buttonBehind = new Button { Name = "Behind", Size = hud.Size };
        _buttonBehind.Pressed += () => _clicksBehind++;
        hud.AddChild(_buttonBehind);

        _view = new NoesisView { Name = "View", Xaml = Xaml, ViewModel = "from the view model" };
        hud.AddChild(_view);
        _view.Size = hud.Size; // after the start, like a container
        Check(!Find<Noesis.Button>("Center").IsMouseOver, "The XAML button in the center was highlighted before the mouse had moved.");
        _game = new GameInputRecorder();
        _viewport.AddChild(_game);
        await WaitForFrames(3);
    }

    private async Task CheckMouseAsync()
    {
        int clicks = 0;
        Find<Noesis.Button>("First").Click += (_, _) => clicks++;

        await ClickAsync(OnFirst);
        Check(clicks == 1 && _clicksBehind == 0, $"A click on the XAML button arrived {clicks} times there and {_clicksBehind} times behind it.");

        Move(OnFirst);
        await WaitForFrames(2);
        Check(Find<Noesis.Button>("First").IsMouseOver, "Hovering the XAML button did not highlight it.");
        Move(OnEmptyArea);
        await WaitForFrames(2);
        Check(!Find<Noesis.Button>("First").IsMouseOver, "The XAML button stayed highlighted after the mouse left it.");

        await ClickAsync(OnEmptyArea);
        Check(clicks == 1 && _clicksBehind == 1, $"A click on an empty area arrived {_clicksBehind} times at the control behind the view.");

        // Drag off the button: the view keeps the mouse until the release and then lets go of it.
        Press(OnFirst, true);
        Move(OnEmptyArea);
        Press(OnEmptyArea, false);
        await WaitForFrames(2);
        Check(clicks == 1 && _clicksBehind == 1, "Releasing the mouse outside the pressed XAML button clicked something.");
        Check(!Find<Noesis.Button>("First").IsMouseOver, "The XAML button stayed highlighted after a drag ended outside of it.");

        // An open drop-down closes on the next click anywhere, and that click belongs to the UI.
        var choice = Find<Noesis.ComboBox>("Choice");
        await ClickAsync(OnChoice);
        await WaitForFrames(5);
        Check(choice.IsDropDownOpen, "Clicking the combo box did not open it.");
        await ClickAsync(OnEmptyArea);
        await WaitForFrames(5);
        Check(!choice.IsDropDownOpen && _clicksBehind == 1, $"Clicking beside an open drop-down: open={choice.IsDropDownOpen}, clicks behind the view={_clicksBehind}.");

        _buttonBehind.GrabFocus();
        long drawnFrames = _view.Host.DrawnFrames;
        foreach (bool pressed in new[] { true, false, true, false })
        {
            Push(new InputEventMouseButton { Position = OnScroller, ButtonIndex = MouseButton.WheelDown, Pressed = pressed, Factor = 1f });
        }

        float offset = await WaitForScrollingAsync(Find<Noesis.ScrollViewer>("Scroller"));
        Check(Mathf.IsEqualApprox(offset, 96f, 0.5f), $"Two notches of the mouse wheel in one frame scrolled {offset} units instead of 96 (six lines).");
        Check(_view.Host.DrawnFrames > drawnFrames, "The view did not draw what it had scrolled.");
        Check(_buttonBehind.HasFocus(), "The mouse wheel took the focus from another control.");

        Push(new InputEventPanGesture { Position = OnScroller, Delta = new Vector2(0f, 10f) });
        Push(new InputEventPanGesture { Position = OnScroller, Delta = new Vector2(0f, 10f) });
        offset = await WaitForScrollingAsync(Find<Noesis.ScrollViewer>("Scroller")) - offset;
        Check(Mathf.IsEqualApprox(offset, 20f, 0.5f), $"Two fingers that moved 20 units on a trackpad scrolled {offset} units.");
    }

    /// <summary>Godot reports a finger twice, as a touch and as the left mouse button. For the UI it must be one finger.</summary>
    private async Task CheckTouchAsync()
    {
        int clicks = 0;
        Find<Noesis.Button>("First").Click += (_, _) => clicks++;
        await TouchAsync(OnFirst);
        Check(clicks == 1, $"A tap clicked the XAML button {clicks} times.");

        var choice = Find<Noesis.ComboBox>("Choice");
        await TouchAsync(OnChoice);
        await WaitForFrames(5);
        Check(choice.IsDropDownOpen, "A tap on the combo box did not leave it open.");
        await TouchAsync(OnChoice);
        await WaitForFrames(5);
        Check(!choice.IsDropDownOpen, "A second tap on the combo box did not close it.");

        // A project setting that tests touch input with the mouse. Here the mouse event is the real one, and all of it happens in one frame.
        _view.ReleaseFocus();
        await WaitForFrames(2);
        Input.EmulateTouchFromMouse = true;
        foreach (bool pressed in new[] { true, false })
        {
            Push(new InputEventScreenTouch { Device = (int) InputEvent.DeviceIdEmulation, Position = OnChoice, Pressed = pressed });
            Press(OnChoice, pressed);
        }

        Input.EmulateTouchFromMouse = false;
        await WaitForFrames(5);
        Check(choice.IsDropDownOpen, "A mouse click that stands for a tap did not leave the combo box open.");
        choice.IsDropDownOpen = false;
        await WaitForFrames(5);

        // Another project setting stops the mouse events for touches.
        _view.ReleaseFocus();
        await WaitForFrames(2);
        Push(new InputEventScreenTouch { Position = OnInput, Pressed = true });
        Push(new InputEventScreenTouch { Position = OnInput, Pressed = false });
        await WaitForFrames(2);
        Check(_view.HasFocus() && Find<Noesis.TextBox>("Input").IsKeyboardFocused, "A tap on the text box did not give it the keyboard.");

        var scroller = Find<Noesis.ScrollViewer>("Scroller");
        scroller.PanningMode = Noesis.PanningMode.VerticalOnly;
        scroller.ScrollToVerticalOffset(0f);
        Touch(OnScroller, true);
        for (var step = 1; step <= 5; step++)
        {
            await WaitForFrames(1);
            Vector2 position = OnScroller - new Vector2(0f, step * 8f);
            Push(new InputEventMouseMotion { Device = (int) InputEvent.DeviceIdEmulation, Position = position, GlobalPosition = position, ButtonMask = MouseButtonMask.Left });
            Push(new InputEventScreenDrag { Position = position });
        }

        await WaitForFrames(2);
        Check(scroller.VerticalOffset is > 10f and <= 40f, $"A finger that moved 40 units scrolled the content by {scroller.VerticalOffset}.");
        Touch(OnScroller - new Vector2(0f, 40f), false);
        await WaitForScrollingAsync(scroller); // a tap would only stop it
    }

    /// <summary>Returns where the content comes to rest. Noesis 4 scrolls smoothly, and how many frames that takes depends on the computer.</summary>
    private async Task<float> WaitForScrollingAsync(Noesis.ScrollViewer scroller)
    {
        var offset = 0f;
        var framesAtRest = 0;
        ulong timeLimit = Time.GetTicksMsec() + 5000;
        while (framesAtRest < 10 && Time.GetTicksMsec() < timeLimit)
        {
            await WaitForFrames(1);
            framesAtRest = offset > 0f && scroller.VerticalOffset == offset ? framesAtRest + 1 : 0;
            offset = scroller.VerticalOffset;
        }

        return offset;
    }

    private async Task CheckKeyboardAsync()
    {
        var first = Find<Noesis.Button>("First");
        var input = Find<Noesis.TextBox>("Input");
        int clicks = 0;
        first.Click += (_, _) => clicks++;

        _view.GrabFocus();
        first.Focus();
        await WaitForFrames(2);

        await TapAsync(Key.J, 'j');
        Check(_game.TakeKeys() == "J down, J up", "A key that the focused XAML button does not use did not reach the game.");
        await TapAsync(Key.Space, ' ');
        string seen = _game.TakeKeys();
        Check(clicks == 1 && seen == "", $"Space on a XAML button: {clicks} clicks, and the game saw '{seen}'.");
        await TapAsync(Key.Tab, 0);
        seen = _game.TakeKeys();
        Check(Find<Noesis.Button>("Second").IsKeyboardFocused && seen == "", $"Tab did not move the XAML focus to the next button, or the game saw it ('{seen}').");

        input.Focus();
        await WaitForFrames(2);
        await TapAsync(Key.J, 'j');
        seen = _game.TakeKeys();
        Check(input.Text == "j" && seen == "", $"Typing in a text box gave '{input.Text}', and the game saw '{seen}'.");
        await TapAsync(Key.F8, 0);
        Check(_game.TakeKeys() == "F8 down, F8 up", "A function key did not reach the game while a text box had focus.");
    }

    /// <summary>On Linux and macOS, the shortcuts in text boxes come from the addon.</summary>
    private async Task CheckClipboardAsync()
    {
        if (OperatingSystem.IsWindows() || !DisplayServer.HasFeature(DisplayServer.Feature.Clipboard))
        {
            return;
        }

        string previous = DisplayServer.ClipboardGet();
        DisplayServer.ClipboardSet("test");
        if (DisplayServer.ClipboardGet() != "test")
        {
            GD.Print("[NoesisGUI ViewInput] The virtual display has no clipboard.");
            return;
        }

        var input = Find<Noesis.TextBox>("Input");
        input.Text = "some text";
        input.Focus();
        input.Select(5, 4);
        await TapAsync(Key.C, 0, true);
        Check(DisplayServer.ClipboardGet() == "text" && input.Text == "some text", $"Ctrl+C copied '{DisplayServer.ClipboardGet()}' and left '{input.Text}'.");
        await TapAsync(Key.X, 0, true);
        Check(DisplayServer.ClipboardGet() == "text" && input.Text == "some ", $"Ctrl+X copied '{DisplayServer.ClipboardGet()}' and left '{input.Text}'.");

        DisplayServer.ClipboardSet("first line\r\nsecond line");
        await TapAsync(Key.V, 0, true);
        await TapAsync(Key.J, 'j');
        Check(input.Text == "some first linej", $"Ctrl+V and another key gave '{input.Text}'.");

        string seen = _game.TakeKeys();
        Check(seen == "", $"The game saw keys that copied or pasted text: '{seen}'.");
        input.Text = "";
        DisplayServer.ClipboardSet(previous);
    }

    /// <summary>The keys that a Mac has for text. The events look like those that Godot sends there, so this runs on every system.</summary>
    private async Task CheckMacShortcutsAsync()
    {
        var input = Find<Noesis.TextBox>("Input");
        input.Text = "one two three";
        input.Focus();
        input.Select(0, 0);
        input.CaretIndex = 13;
        NoesisInputMapper.HasMacKeyboard = true;

        await CheckAsync("Option+Left", Key.Left, "one two three", 8, option: true);
        await CheckAsync("Option+Shift+Left", Key.Left, "one two three", 4, 4, option: true, shift: true);
        await CheckAsync("Cmd+Right", Key.Right, "one two three", 13, cmd: true);
        await CheckAsync("Option+Backspace", Key.Backspace, "one two ", 8, option: true);
        await CheckAsync("Cmd+Left", Key.Left, "one two ", 0, cmd: true);
        await CheckAsync("Cmd+Shift+Right", Key.Right, "one two ", 0, 8, cmd: true, shift: true);
        await CheckAsync("Right", Key.Right, "one two ", 8);
        await CheckAsync("Cmd+A", Key.A, "one two ", 0, 8, cmd: true);
        await CheckAsync("Cmd+J", Key.J, "one two ", 0, 8, cmd: true, isUsed: false);
        await CheckAsync("J", Key.J, "j", 1);
        if (typeof(Noesis.TextBox).GetMethod("Undo") != null) // since Noesis 4
        {
            await CheckAsync("Cmd+Z", Key.Z, "one two ", 0, 8, cmd: true);
            await CheckAsync("Cmd+Shift+Z", Key.Z, "j", 1, cmd: true, shift: true);
        }

        NoesisInputMapper.HasMacKeyboard = OperatingSystem.IsMacOS();
        input.Text = "";
        return;

        async Task CheckAsync(string shortcut, Key key, string text, int start, int length = 0, bool cmd = false, bool option = false, bool shift = false, bool isUsed = true)
        {
            List<Key> modifiers = [.. cmd ? [Key.Meta] : Array.Empty<Key>(), .. option ? [Key.Alt] : Array.Empty<Key>(), .. shift ? [Key.Shift] : Array.Empty<Key>()];
            modifiers.ForEach(modifier => Push(new InputEventKey { Keycode = modifier, Pressed = true }));
            uint character = key is >= Key.A and <= Key.Z ? (uint) key + 32 : 0; // Godot sends one with Cmd+A, too
            Push(new InputEventKey { Keycode = key, Unicode = character, Pressed = true, MetaPressed = cmd, AltPressed = option, ShiftPressed = shift });
            Push(new InputEventKey { Keycode = key, Pressed = false, MetaPressed = cmd, AltPressed = option, ShiftPressed = shift });
            modifiers.ForEach(modifier => Push(new InputEventKey { Keycode = modifier, Pressed = false }));
            await WaitForFrames(1);

            Check((input.Text, input.SelectionStart, input.SelectionLength) == (text, start, length),
                $"{shortcut} on a Mac gave '{input.Text}' with a selection of {input.SelectionLength} at {input.SelectionStart} instead of '{text}' with {length} at {start}.");
            Check(input.Keyboard.Modifiers == Noesis.ModifierKeys.None, $"After {shortcut} on a Mac, the UI thinks that {input.Keyboard.Modifiers} is still held.");
            string seen = _game.TakeKeys();
            Check(seen.Contains($"{key} ") != isUsed, $"The game saw '{seen}' of {shortcut} on a Mac, which the text box {(isUsed ? "used" : "did not use")}.");
        }
    }

    /// <summary>
    /// Types Chinese and Korean. An input method needs a real person, so the test says what the system would report: the word that is being
    /// composed, and the characters of the finished one. Depending on the system, either of them comes first.
    /// </summary>
    private async Task CheckInputMethodAsync()
    {
        var input = Find<Noesis.TextBox>("Input");
        string word = "";
        _view.InputMethod.ReadWord = () => word;
        _view.GrabFocus();
        input.Focus();
        input.Text = "some text";
        input.Select(5, 4);
        await WaitForFrames(2);
        Check(_view.InputMethod.IsOpen, "The input method is not on while a text box has the focus.");
        input.TextChanged += ChangeSceneTree;

        await ComposeAsync("n");
        await ComposeAsync("ni");
        CheckText("some [ni]", "The word that is being composed");
        await ComposeAsync("");
        CheckText("some [text]", "The word that was canceled");

        await ComposeAsync("ni");
        await ComposeAsync("");
        await TypeAsync("你好");
        CheckText("some 你好[]", "The word that was finished before its characters came");
        if (typeof(Noesis.TextBox).GetMethod("Undo") is { } undo) // since Noesis 4.0
        {
            undo.Invoke(input, null);
            CheckText("some [text]", "Undo after a whole word");
            await TypeAsync("你好");
        }

        await ComposeAsync("한");
        word = "";
        await TypeAsync("한");
        await ComposeAsync("");
        CheckText("some 你好한[]", "The word whose characters came before it was finished");
        await ComposeAsync("한");
        await ComposeAsync("ㄱ");
        await TypeAsync("한");
        CheckText("some 你好한한[ㄱ]", "The next word that came before the characters of the last one");
        await ComposeAsync("글");
        word = "";
        await TypeAsync("글");
        CheckText("some 你好한한글[]", "The last word");
        string seen = _game.TakeKeys();
        Check(seen == "", $"The game saw keys of the input method: '{seen}'.");

        await ComposeAsync("ni");
        await ClickAsync(OnFirst);
        Check(!_view.InputMethod.IsOpen, "The input method stayed on after a click on a button.");
        await ComposeAsync("nih");
        CheckText("some 你好한한글ni[]", "The word that was not finished before a click on a button");

        input.Focus();
        input.CaretIndex = 4;
        await WaitForFrames(2);
        await ComposeAsync("h");
        input.CaretIndex = 0;
        await ComposeAsync("ha");
        CheckText("[]someh 你好한한글ni", "The word that was not finished before the caret moved");

        await WaitForFrames(1);
        Check(_view.InputMethod.IsOpen, "The input method stayed off after the caret had moved.");
        input.IsReadOnly = true;
        await WaitForFrames(1);
        Check(!_view.InputMethod.IsOpen, "The input method is on for a text box that is read-only.");
        input.IsReadOnly = false;
        await WaitForFrames(1);
        _viewport.PropagateNotification((int) NotificationWMWindowFocusOut);
        await WaitForFrames(2);
        Check(!_view.InputMethod.IsOpen, "The input method stayed on while the window did not have the focus.");
        _viewport.PropagateNotification((int) NotificationWMWindowFocusIn);
        await WaitForFrames(2);
        Check(_view.InputMethod.IsOpen, "The input method stayed off after the window got the focus back.");

        var password = new Noesis.PasswordBox { Height = 30 };
        var boxes = (Noesis.Panel) input.Parent;
        boxes.Children.Add(password);
        password.Focus();
        await WaitForFrames(2);
        Check(_view.InputMethod.IsOpen != OperatingSystem.IsWindows(), $"The input method is {(_view.InputMethod.IsOpen ? "on" : "off")} for a password.");
        await ComposeAsync("´");
        word = "";
        await TypeAsync("é");
        await ComposeAsync("");
        Check(password.Password == "é", $"A password with an accent became '{password.Password}'.");
        boxes.Children.Remove(password);

        input.TextChanged -= ChangeSceneTree;
        input.Text = "";
        _view.InputMethod.ReadWord = () => "";
        return;

        async Task ComposeAsync(string text)
        {
            word = text;
            _viewport.PropagateNotification((int) MainLoop.NotificationOsImeUpdate);
            await WaitForFrames(1);
        }

        void CheckText(string expected, string what)
        {
            string text = input.Text.Insert(input.SelectionStart + input.SelectionLength, "]").Insert(input.SelectionStart, "[");
            Check(text == expected, $"{what} gave '{text}' instead of '{expected}'.");
        }

        // Games do that in their event handlers.
        void ChangeSceneTree(object sender, Noesis.RoutedEventArgs args)
        {
            var node = new Node();
            _viewport.AddChild(node);
            node.Free();
        }
    }

    private async Task TypeAsync(string text)
    {
        foreach (char character in text)
        {
            Push(new InputEventKey { Unicode = character, Pressed = true });
        }

        await WaitForFrames(1);
    }

    /// <summary>The view stops receiving input while a mouse button and keys are down, so it never sees their release.</summary>
    private async Task CheckMissingReleaseAsync(string reason, Action interrupt, Action resume, bool byEventHandler = false)
    {
        var first = Find<Noesis.Button>("First");
        int clicks = 0;
        Noesis.RoutedEventHandler countClick = (_, _) => clicks++;
        Noesis.MouseButtonEventHandler interruptPress = (_, _) => interrupt();
        first.Click += countClick;
        if (byEventHandler)
        {
            first.PreviewMouseLeftButtonDown += interruptPress;
        }

        _view.GrabFocus();
        Find<Noesis.TextBox>("Input").Focus();
        Push(new InputEventKey { Keycode = Key.J, PhysicalKeycode = Key.J, Unicode = 'j', Pressed = true });
        Push(new InputEventKey { Keycode = Key.Alt, PhysicalKeycode = Key.Alt, Pressed = true });
        Move(OnFirst);
        Press(OnFirst, true);
        Check(first.IsPressed, "The mouse did not press the XAML button.");
        await WaitForFrames(1);
        if (!byEventHandler)
        {
            interrupt();
            await WaitForFrames(1);
        }

        resume();
        await WaitForFrames(1);
        Check(!first.IsPressed && clicks == 0, $"{reason} during a click: pressed={first.IsPressed}, clicks={clicks}.");

        _view.GrabFocus();
        first.Focus();
        _game.TakeKeys();
        await TapAsync(Key.J, 'j');
        string seen = _game.TakeKeys();
        Check(seen == "J down, J up", $"{reason} while a text box used the key J. Then the game saw '{seen}' instead of the whole key press.");
        await TapAsync(Key.Space, ' ');
        Check(clicks == 1, $"{reason} while Alt was down. Then the space bar clicked the XAML button {clicks} times.");

        int before = _clicksBehind;
        await ClickAsync(OnEmptyArea);
        Check(_clicksBehind == before + 1, $"{reason} during a click, and then the view kept the mouse.");
        first.Click -= countClick;
        first.PreviewMouseLeftButtonDown -= interruptPress;
    }

    private async Task CheckGamepadAsync()
    {
        var first = Find<Noesis.Button>("First");
        var second = Find<Noesis.Button>("Second");
        // A Godot control below the view is where Godot would move the focus.
        var below = new Button { Position = new Vector2(0, 260), Size = new Vector2(100, 40) };
        _view.GetParent().AddChild(below);
        _view.Size = new Vector2(400, 250);

        _view.GrabFocus();
        first.Focus();
        await WaitForFrames(2);
        await TapAsync(JoyButton.DpadDown);
        Check(second.IsKeyboardFocused && _view.HasFocus(), $"D-pad down: second XAML button focused={second.IsKeyboardFocused}, view focused={_view.HasFocus()}.");

        int clicks = 0;
        second.Click += (_, _) => clicks++;
        await TapAsync(JoyButton.A);
        Check(clicks == 1 && _game.TakeKeys() == "", $"The A button clicked the XAML button {clicks} times.");
        await TapAsync(JoyButton.B);
        Check(_game.TakeKeys() == "B down, B up", "The B button did not reach the game although the UI had nothing to cancel.");

        first.Focus();
        await WaitForFrames(2);
        int keysDown = 0;
        Noesis.KeyEventHandler countDown = (_, _) => keysDown++;
        Noesis.KeyEventHandler countUp = (_, _) => keysDown--;
        _view.Root.PreviewKeyDown += countDown;
        _view.Root.PreviewKeyUp += countUp;
        await PushStickAsync(JoyAxis.LeftX, -1f); // the UI does not use this one
        await PushStickAsync(JoyAxis.LeftY, 0.7f, 1f); // some gamepads send several positions per frame
        Check(second.IsKeyboardFocused && _view.HasFocus(), $"Left stick down: second XAML button focused={second.IsKeyboardFocused}, view focused={_view.HasFocus()}.");
        Check(keysDown == 0, $"The left stick returned to its center, but {keysDown} keys stayed down.");
        _view.Root.PreviewKeyDown -= countDown;
        _view.Root.PreviewKeyUp -= countUp;

        below.Free();
        _view.Size = new Vector2(400, 300);
        await WaitForFrames(2);
        return;

        async Task PushStickAsync(JoyAxis axis, params float[] positions)
        {
            foreach (float position in positions)
            {
                PushThroughInput(new InputEventJoypadMotion { Axis = axis, AxisValue = position });
            }

            await WaitForFrames(2);
            PushThroughInput(new InputEventJoypadMotion { Axis = axis, AxisValue = 0f });
            await WaitForFrames(2);
        }
    }

    /// <summary>A direction that is held on a gamepad goes on. The system does that only for the keys of a keyboard.</summary>
    private async Task CheckHeldDirectionsAsync()
    {
        var volume = Find<Noesis.Slider>("Volume");
        _view.GrabFocus();
        await HoldAsync(volume, "D-pad", PushDpad, "it was released", () => PushDpad(false));
        await HoldAsync(volume, "stick", PushStick, "it was released", () => PushStick(false));
        // Input knows that nothing is held then, but there is no event.
        await HoldAsync(volume, "D-pad", PushDpad, "the gamepad was unplugged", () => Input.ParseInputEvent(CreateDpad(false)));
        await HoldAsync(volume, "D-pad", PushDpad, "the view lost the focus", _view.ReleaseFocus);
        PushDpad(false);
    }

    /// <summary>Holds a gamepad to the right until the slider has made four steps, and then stop() has to end that.</summary>
    private async Task HoldAsync(Noesis.Slider slider, string name, Action<bool> push, string reason, Action stop)
    {
        slider.Focus();
        slider.Value = 0f;
        await WaitForFrames(2);
        ulong start = Time.GetTicksMsec();
        push(true);
        await WaitForFrames(2);
        Check(slider.Value == 1f, $"One push of the {name} moved the slider by {slider.Value} steps.");
        while (slider.Value < 4f && Time.GetTicksMsec() < start + 5000)
        {
            await WaitForFrames(1);
        }

        ulong time = Time.GetTicksMsec() - start;
        Check(slider.Value == 4f && time >= 600, $"The {name} was held for {time} ms and moved the slider by {slider.Value} steps.");
        stop();
        await WaitForFrames(2);
        float end = slider.Value;
        await WaitForMilliseconds(200);
        Check(slider.Value == end, $"The {name} still moved the slider from {end} to {slider.Value} after {reason}.");
    }

    /// <summary>The same stretch a window applies with the "canvas_items" mode: 400x300 units shown on 800x600 pixels.</summary>
    private async Task CheckScaleAsync()
    {
        int clicks = 0;
        Find<Noesis.Button>("First").Click += (_, _) => clicks++;

        _viewport.Size2DOverride = new Vector2I(400, 300);
        _viewport.Size2DOverrideStretch = true;
        _viewport.Size = new Vector2I(800, 600);
        await WaitForFrames(3);
        Check(_view.Texture.GetSize() == new Vector2(800, 600), $"A 400x300 view at scale 2 was rendered at {_view.Texture.GetSize()}.");
        Check(Mathf.IsEqualApprox(_view.Root.ActualWidth, 400f), $"The UI was laid out {_view.Root.ActualWidth} units wide instead of 400.");
        await ClickAsync(OnFirst);
        Check(clicks == 1, $"At scale 2, a click on the XAML button arrived {clicks} times.");
        int before = _clicksBehind;
        await ClickAsync(OnEmptyArea);
        Check(_clicksBehind == before + 1, "At scale 2, a click on an empty area did not reach the control behind the view.");

        var input = Find<Noesis.TextBox>("Input");
        input.Text = "text";
        _view.GrabFocus();
        input.Focus();
        input.CaretIndex = 0;
        await WaitForFrames(2);
        Rect2I start = _view.InputMethod.Line;
        input.CaretIndex = 4;
        await WaitForFrames(2);
        Rect2I end = _view.InputMethod.Line;
        var box = new Rect2I(0, 120, 240, 60);
        Check(box.Encloses(start) && box.Encloses(end) && start.Size.Y > 20 && end.Position.X > start.Position.X + 20, $"The caret in the text box {box} moved from {start} to {end}.");
        input.Text = "";
    }

    /// <summary>
    /// In a paused game the UI stands still, and then it goes on where it was. It still shows changes, or a button that pauses the game would look
    /// pressed until the end of the pause.
    /// </summary>
    private async Task CheckPauseAsync()
    {
        (NoesisView view, NoesisView3D panel) = AddViews();
        CreateFadeOut(view.Root, 10).Begin(view.Root);
        CreateFadeOut(panel.Root, 10).Begin(panel.Root);
        await WaitForFrames(3);
        GetTree().Paused = true;
        await WaitForFrames(2);
        long drawnFrames = view.Host.DrawnFrames;
        float viewOpacity = view.Root.Opacity;
        float panelOpacity = panel.Root.Opacity;
        ((Noesis.Panel) view.Root).Background = Noesis.Brushes.Red;
        (NoesisView lateView, NoesisView3D latePanel) = AddViews();
        await ToSignal(GetTree().CreateTimer(0.5), SceneTreeTimer.SignalName.Timeout);
        Check(view.Host.DrawnFrames > drawnFrames, "The view does not show a change in a paused game.");
        Check(lateView.Host.DrawnFrames > 0, "A view that starts in a paused game stays empty.");
        Check(latePanel.GetChild<MeshInstance3D>(0).Visible, "A 3D panel that starts in a paused game stays empty.");

        GetTree().Paused = false;
        ulong resumed = Time.GetTicksMsec();
        await WaitForFrames(3);
        float seconds = (Time.GetTicksMsec() - resumed) / 1000f;
        CheckFading("The view", (viewOpacity - view.Root.Opacity) * 10, seconds);
        CheckFading("The 3D panel", (panelOpacity - panel.Root.Opacity) * 10, seconds);
        foreach (Node node in new Node[] { view, panel, lateView, latePanel })
        {
            node.Free();
        }
    }

    private (NoesisView View, NoesisView3D Panel) AddViews()
    {
        var view = new NoesisView { Xaml = OtherXaml, Size = new Vector2(100, 100) };
        var panel = new NoesisView3D { Xaml = OtherXaml };
        AddChild(view);
        AddChild(panel);
        return (view, panel);
    }

    private void CheckFading(string what, float animated, float seconds) =>
        Check(animated > 0 && animated < seconds + 0.01f, $"{what} went on {seconds:F2} seconds ago after a pause, but its animation is {animated:F2} seconds further.");

    private static Noesis.Storyboard CreateFadeOut(Noesis.FrameworkElement element, double seconds)
    {
        var fadeOut = new Noesis.DoubleAnimation { From = 1f, To = 0f, Duration = new Noesis.Duration(TimeSpan.FromSeconds(seconds)) };
        Noesis.Storyboard.SetTarget(fadeOut, element);
        Noesis.Storyboard.SetTargetProperty(fadeOut, new Noesis.PropertyPath(Noesis.UIElement.OpacityProperty));
        var storyboard = new Noesis.Storyboard();
        storyboard.Children.Add(fadeOut);
        return storyboard;
    }

    private async Task CheckReturningToTheTreeAsync()
    {
        Node parent = _view.GetParent();
        for (var round = 1; round <= 2; round++)
        {
            parent.RemoveChild(_view);
            Check(_view.View == null && _view.Texture == null, "A view outside the tree kept its resources.");
            await WaitForFrames(1);
            parent.AddChild(_view);
            await WaitForFrames(3);
            Check(_view.View != null && _view.Host.DrawnFrames > 0, $"The view did not come back after {round} trips out of the tree.");
            Check(Find<Noesis.TextBlock>("Bound").Text == "from the view model", "The view model was lost.");
            int clicks = 0;
            Find<Noesis.Button>("First").Click += (_, _) => clicks++;
            await ClickAsync(OnFirst);
            Check(clicks == 1, $"After {round} trips out of the tree, a click arrived {clicks} times.");
        }
    }

    /// <summary>A page that fades out and then opens the next one. Noesis reports the end of the animation in the middle of its update.</summary>
    private async Task CheckClosingFromTheUiAsync()
    {
        NoesisView closing = _view;
        NoesisRenderBackendKind backend = closing.RenderingStatus.Backend;
        Node parent = closing.GetParent();
        Noesis.Storyboard storyboard = CreateFadeOut(closing.Root, 0.02);
        storyboard.Completed += (_, _) =>
        {
            parent.RemoveChild(closing);
            _view = new NoesisView { Name = "Next", Xaml = Xaml, Size = closing.Size, ViewModel = "from the next view model" };
            parent.AddChild(_view);
        };
        storyboard.Begin(closing.Root);
        for (var frame = 0; frame < 600 && _view == closing; frame++)
        {
            await WaitForFrames(1);
        }

        await WaitForFrames(3);
        Check(_view != closing && closing.View == null, "The end of an animation did not close the view.");
        Check(_view.View != null && _view.Host.DrawnFrames > 0, "The view that the UI opened shows no frame.");
        Check(_view.RenderingStatus.Backend == backend, $"The view that the UI opened uses another backend than the one before: {_view.RenderingStatus}");
        Check(Find<Noesis.TextBlock>("Bound").Text == "from the next view model", "The view that the UI opened has the wrong view model.");
        closing.Free();
    }

    /// <summary>The game must not get the key that closes a UI, or its menu would open again.</summary>
    private async Task CheckClosingWithInputAsync()
    {
        Node parent = _view.GetParent();
        _view.GrabFocus();
        Find<Noesis.Button>("First").Focus();
        CloseWithAnyKey(_view.Root, _view);
        _game.TakeKeys();
        Push(new InputEventKey { Keycode = Key.Escape, Pressed = true });
        string seen = _game.TakeKeys();
        Check(_view.View == null && seen == "", $"The game received '{seen}' although the UI used that key to close itself.");
        parent.AddChild(_view);
        await WaitForFrames(3);

        Find<Noesis.ScrollViewer>("Scroller").PreviewMouseWheel += (_, _) => parent.RemoveChild(_view);
        Push(new InputEventMouseButton { Position = OnScroller, ButtonIndex = MouseButton.WheelDown, Pressed = true, Factor = 1f });
        Check(_view.View == null, "The mouse wheel did not close the UI.");
        parent.AddChild(_view);
        await WaitForFrames(3);

        Find<Noesis.Button>("First").PreviewMouseLeftButtonDown += (_, _) => parent.RemoveChild(_view);
        await ClickAsync(OnFirst);
        Check(_view.View == null, "The XAML button did not close its view.");
        parent.AddChild(_view);
        await WaitForFrames(3);
    }

    private static void CloseWithAnyKey(Noesis.UIElement root, Node view) => root.PreviewKeyDown += (_, args) =>
    {
        args.Handled = true;
        view.GetParent().RemoveChild(view);
    };

    /// <summary>What a scene can set can also change while the view runs.</summary>
    private async Task CheckChangingPropertiesAsync()
    {
        _view.GrabFocus();
        Move(OnInput);
        await WaitForFrames(2);
        Check(_view.MouseDefaultCursorShape == Control.CursorShape.Ibeam, $"The mouse cursor over the XAML text box is {_view.MouseDefaultCursorShape}.");
        _view.Xaml = OtherXaml;
        Check(_view.Root.FindName("First") == null, "Another XAML file did not change the page.");
        Check(_view.Host.DrawnFrames > 0, "The view was blank while its page changed.");
        Check(_view.MouseDefaultCursorShape == Control.CursorShape.Arrow, $"The new page has the mouse cursor {_view.MouseDefaultCursorShape} from the page before it.");
        await WaitForFrames(2);

        _view.Xaml = Xaml;
        Check(_view.Root.DataContext == null, "The new page was bound to the view model of the page before it.");
        int clicks = 0;
        Find<Noesis.Button>("First").Click += (_, _) =>
        {
            clicks++;
            _view.Xaml = OtherXaml;
        };
        await WaitForFrames(2);
        Check(Find<Noesis.TextBlock>("Bound").Text == "from the next view model", "Changing the page lost the view model.");
        Find<Noesis.TextBox>("Input").Focus();
        await TapAsync(Key.A, 'a');
        Check(Find<Noesis.TextBox>("Input").Text == "a", "The new page did not receive the keyboard.");
        await ClickAsync(OnFirst);
        Check(clicks == 1 && _view.Root.FindName("First") == null, $"The XAML button that changes the page was clicked {clicks} times.");

        Noesis.FrameworkElement root = _view.Root;
        _view.Xaml = "res://tests/Smoke/UI/Missing.xaml";
        Check(TakeErrors("Missing.xaml").Length > 0, "A missing page did not log an error.");
        Check(_view.Root == root, "A missing page closed the page before it.");

        _view.Xaml = "";
        Check(_view.View == null && _view.Texture == null, "An empty path did not close the page.");
        _view.Xaml = Xaml;
        await WaitForFrames(2);
        Check(_view.View != null && _view.Host.DrawnFrames > 0, "The view did not come back after its path was empty.");

        _view.Focusable = false;
        Check(!_view.HasFocus() && _view.FocusMode == Control.FocusModeEnum.None, "Focusable = false did not take the focus from the view.");
        _view.Focusable = true;
        _view.GrabFocus();
        Check(_view.HasFocus(), "The view cannot take the focus after Focusable = true.");
    }

    /// <summary>Games connect the elements of a page when it was loaded, so every page has to be reported, and only once.</summary>
    private async Task CheckPageLoadedAsync()
    {
        var view = new NoesisView { Xaml = Xaml, ViewModel = "from the last page" };
        var roots = new List<Noesis.FrameworkElement>();
        object viewModelAtFirst = null;
        _viewport.AddChild(view);
        view.PageLoaded += () => // after the start, like a parent in its _Ready
        {
            roots.Add(view.Root);
            viewModelAtFirst = view.Root.DataContext;
            view.ViewModel = "from the handler";
        };
        Check(roots.Count == 0, "The page was reported before the code that creates the view was done.");
        await WaitForFrames(2);
        CheckReported(1, "The first page");

        view.Xaml = OtherXaml;
        view.Xaml = Xaml;
        view._Process(0.01); // draws the page
        CheckReported(2, "The last of two pages");
        Check(viewModelAtFirst == null && view.Root.DataContext is "from the handler", $"The new page had the view model '{viewModelAtFirst}' before it was reported, and then '{view.Root.DataContext}'.");
        view.ReloadXaml();
        await WaitForFrames(2);
        CheckReported(3, "A page that was loaded again");
        view.Xaml = "res://tests/Smoke/UI/Missing.xaml";
        TakeErrors("Missing.xaml");
        view.Xaml = "";
        await WaitForFrames(2);
        CheckReported(3, "A page that is missing, then none");
        view.Xaml = Xaml;
        _viewport.RemoveChild(view);
        await WaitForFrames(2);
        CheckReported(3, "A page that was closed at once");
        _viewport.AddChild(view);
        await WaitForFrames(2);
        CheckReported(4, "The page of a view that came back into the scene tree");
        view.Free();

        var panel = new NoesisView3D { Xaml = Xaml };
        AddChild(panel);
        int reported = 0;
        panel.PageLoaded += () => reported++;
        await WaitForFrames(2);
        panel.Xaml = OtherXaml;
        await WaitForFrames(2);
        Check(reported == 2, $"Two pages of a 3D panel were reported {reported} times.");
        panel.Free();
        return;

        void CheckReported(int count, string what) => Check(roots.Count == count && (view.Root == null || roots[^1] == view.Root), $"{what}: {roots.Count} pages were reported so far instead of {count}.");
    }

    private async Task CheckPanelAsync()
    {
        var panel = new NoesisView3D { Name = "Panel", Xaml = Xaml, ViewModel = "from the view model" };
        AddChild(panel);
        await WaitForFrames(3);
        int children = panel.GetChildCount();
        RemoveChild(panel);
        await WaitForFrames(1);
        AddChild(panel);
        await WaitForFrames(3);
        Check(panel.View != null && panel.RenderingStatus.IsReady, "The 3D panel did not come back after leaving the tree.");
        Check(panel.GetChildCount() == children, $"The 3D panel has {panel.GetChildCount()} children after returning to the tree instead of {children}.");
        var material = (ShaderMaterial) panel.GetChild<MeshInstance3D>(0).MaterialOverride;
        Check(panel.GetChild<MeshInstance3D>(0).Visible && material.GetShaderParameter(NoesisViewMaterial.Picture).AsGodotObject() != null, "The 3D panel shows no frame after returning to the tree.");

        int clicks = 0;
        var first = (Noesis.Button) panel.Root.FindName("First");
        first.Click += (_, _) => clicks++;
        Vector3 onFirst = panel.ToGlobal(new Vector3(-0.68f, 0.42f, 0f));
        PressPanel(panel, onFirst, true);
        Check(first.IsPressed, "The mouse did not press the XAML button on the 3D panel.");
        panel.Notification((int) NotificationWMWindowFocusOut);
        await WaitForFrames(2);
        Check(!first.IsPressed && clicks == 0, $"The window lost the focus during a click on the 3D panel: pressed={first.IsPressed}, clicks={clicks}.");

        PressPanel(panel, onFirst, true);
        RemoveChild(panel);
        Check(clicks == 0, "The game closed the 3D panel while the mouse button was down, and that clicked the XAML button.");
        AddChild(panel);
        await WaitForFrames(3);

        ((Noesis.Button) panel.Root.FindName("First")).Click += (_, _) =>
        {
            clicks++;
            RemoveChild(panel);
        };
        PressPanel(panel, onFirst, true);
        PressPanel(panel, onFirst, false);
        Check(panel.View == null && clicks == 1, $"The XAML button that closes its 3D panel was clicked {clicks} times.");
        AddChild(panel);
        await WaitForFrames(3);

        PressPanel(panel, onFirst, true); // gives the panel the keyboard
        PressPanel(panel, onFirst, false);
        CloseWithAnyKey(panel.Root, panel);
        GetViewport().PushInput(new InputEventKey { Keycode = Key.Escape, Pressed = true });
        Check(panel.View == null, "The keyboard did not close the 3D panel.");
        panel.Free();
    }

    private async Task CheckChangingPanelPropertiesAsync()
    {
        var panel = new NoesisView3D { Xaml = Xaml };
        AddChild(panel);
        await WaitForFrames(3);
        int clicks = 0;
        ((Noesis.Button) panel.Root.FindName("First")).Click += (_, _) => clicks++;

        panel.PanelSize = new Vector2(3.2f, 0.9f);
        panel.PixelsPerMeter = 100;
        panel.Unshaded = false;
        panel.DoubleSided = true;
        await WaitForFrames(3);
        var material = (ShaderMaterial) panel.GetChild<MeshInstance3D>(0).MaterialOverride;
        var picture = (Texture2D) material.GetShaderParameter(NoesisViewMaterial.Picture);
        Check(picture.GetSize() == new Vector2(320f, 90f), $"The picture of the 3D panel has {picture.GetSize()} pixels after its size changed.");
        Check(material.Shader.Code.Contains("cull_disabled") && !material.Shader.Code.Contains("unshaded"), "The 3D panel kept its material.");

        Vector3 onFirst = panel.ToGlobal(new Vector3(-1f, 0.35f, 0f));
        PressPanel(panel, onFirst, true);
        PressPanel(panel, onFirst, false);
        Check(clicks == 1, $"A click on the 3D panel arrived {clicks} times after its size changed.");

        panel.Xaml = OtherXaml;
        Check(panel.Root.FindName("First") == null, "Another XAML file did not change the page of the 3D panel.");
        panel.Root.DataContext = "from the page";
        await WaitForFrames(2);
        Check(panel.ViewModel is "from the page", $"The new page of the 3D panel has the view model '{panel.ViewModel}' instead of its own.");
        panel.Xaml = "";
        Check(panel.View == null && !panel.GetChild<MeshInstance3D>(0).Visible, "An empty path did not close the page of the 3D panel.");
        panel.Free();
    }

    /// <summary>The player clicks into a text box on a 3D panel while a control has the focus.</summary>
    private async Task CheckTypingIntoPanelAsync()
    {
        var camera = new Camera3D { Position = new Vector3(0.3f, 0.2f, 1.5f) };
        _viewport.AddChild(camera);
        var panel = new NoesisView3D { Xaml = Xaml };
        _viewport.AddChild(panel);
        var edit = new LineEdit();
        _viewport.AddChild(edit);
        edit.GrabFocus();
        await WaitForFrames(3);

        var onInput = new Vector2(60f, 75f);
        PressPanel(panel, ToWorld(onInput), true);
        PressPanel(panel, ToWorld(onInput), false);
        await WaitForFrames(2);
        await TypeAsync("text");
        var input = (Noesis.TextBox) panel.Root.FindName("Input");
        Check(input.Text == "text" && edit.Text == "", $"A click on the 3D panel, then typing: its text box has '{input.Text}', and the control that had the focus has '{edit.Text}'.");

        Vector2 caret = ToPixels(camera, _viewport.GetFinalTransform().AffineInverse() * (Vector2) panel.InputMethod.Line.GetCenter());
        Check(panel.InputMethod.IsOpen && caret.X is > 5f and < 120f && caret.Y is > 60f and < 90f, $"The caret of the 3D panel is at {caret} in its picture (open: {panel.InputMethod.IsOpen}).");
        panel.InputMethod.ReadWord = () => "ni";
        _viewport.PropagateNotification((int) MainLoop.NotificationOsImeUpdate);
        await WaitForFrames(1);
        Check(input.Text == "textni" && input.SelectedText == "ni", $"A word that is being composed on the 3D panel gave '{input.Text}' and selected '{input.SelectedText}'.");
        edit.GrabFocus();
        await WaitForFrames(1);
        Check(!panel.InputMethod.IsOpen, "The input method stayed on for the 3D panel after a text field had taken the focus.");
        Check(!input.IsKeyboardFocused, "The caret of the 3D panel still blinks after a text field has taken the focus.");
        edit.ReleaseFocus();
        await WaitForFrames(1);
        Check(input.IsKeyboardFocused, "The 3D panel did not get the keyboard back after a text field had lost the focus.");
        await HoldAsync((Noesis.Slider) panel.Root.FindName("Volume"), "stick", PushStick, "a text field had taken the focus from the 3D panel", edit.GrabFocus);
        PushStick(false);
        _view.GrabFocus();
        await TypeAsync("x"); // the UI does not use this key
        Check(input.Text == "textni" && !input.IsKeyboardFocused, $"Typing while the UI had the focus gave '{input.Text}' on the 3D panel.");

        var scroller = (Noesis.ScrollViewer) panel.Root.FindName("Scroller");
        panel._InputEvent(null, new InputEventMouseMotion(), ToWorld(new Vector2(760f, 50f)), Vector3.Back, 0);
        Push(new InputEventPanGesture { Delta = new Vector2(0f, 10f) });
        await WaitForFrames(3);
        float offset = scroller.VerticalOffset;
        panel.EmitSignal(CollisionObject3D.SignalName.MouseEntered);
        Push(new InputEventPanGesture { Delta = new Vector2(0f, 10f) });
        await WaitForScrollingAsync(scroller);
        Check(offset == 0f && Mathf.IsEqualApprox(scroller.VerticalOffset, 10f, 0.5f), $"Scrolling on a trackpad moved the page of the 3D panel by {offset} beside the panel and by {scroller.VerticalOffset} on it.");

        panel.Free();
        edit.Free();
        camera.Free();
        return;

        Vector3 ToWorld(Vector2 pixels) => new((pixels.X / 819f - 0.5f) * 1.6f, (0.5f - pixels.Y / 460f) * 0.9f, 0f);

        static Vector2 ToPixels(Camera3D camera, Vector2 position)
        {
            Vector3 hit = Plane.PlaneXY.IntersectsRay(camera.ProjectRayOrigin(position), camera.ProjectRayNormal(position)) ?? Vector3.Inf;
            return new Vector2((hit.X / 1.6f + 0.5f) * 819f, (0.5f - hit.Y / 0.9f) * 460f);
        }
    }

    private static void PressPanel(NoesisView3D panel, Vector3 position, bool pressed) =>
        panel._InputEvent(null, new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed }, position, Vector3.Back, 0);

    private T Find<T>(string name) where T : class => (T) (object) _view.Root.FindName(name);

    private void Push(InputEvent @event) => _viewport.PushInput(@event, true);

    private void Move(Vector2 position) => Push(new InputEventMouseMotion { Position = position, GlobalPosition = position });

    private void Press(Vector2 position, bool pressed) => Push(new InputEventMouseButton
    {
        Position = position,
        GlobalPosition = position,
        ButtonIndex = MouseButton.Left,
        ButtonMask = pressed ? MouseButtonMask.Left : 0,
        Pressed = pressed,
    });

    private void Touch(Vector2 position, bool pressed)
    {
        Push(new InputEventMouseButton
        {
            Device = (int) InputEvent.DeviceIdEmulation,
            Position = position,
            GlobalPosition = position,
            ButtonIndex = MouseButton.Left,
            ButtonMask = pressed ? MouseButtonMask.Left : 0,
            Pressed = pressed,
        });
        Push(new InputEventScreenTouch { Position = position, Pressed = pressed });
    }

    private async Task TouchAsync(Vector2 position)
    {
        Touch(position, true);
        await WaitForFrames(1);
        Touch(position, false);
        await WaitForFrames(1);
    }

    private async Task ClickAsync(Vector2 position)
    {
        Move(position);
        Press(position, true);
        await WaitForFrames(1);
        Press(position, false);
        await WaitForFrames(1);
    }

    private async Task TapAsync(Key key, uint unicode, bool ctrl = false)
    {
        bool cmd = ctrl && OperatingSystem.IsMacOS();
        Push(new InputEventKey { Keycode = key, PhysicalKeycode = key, Unicode = unicode, Pressed = true, CtrlPressed = ctrl && !cmd, MetaPressed = cmd });
        Push(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false, CtrlPressed = ctrl && !cmd, MetaPressed = cmd });
        await WaitForFrames(1);
    }

    private async Task TapAsync(JoyButton button)
    {
        Push(new InputEventJoypadButton { ButtonIndex = button, Pressed = true });
        Push(new InputEventJoypadButton { ButtonIndex = button, Pressed = false });
        await WaitForFrames(1);
    }

    private static InputEventJoypadButton CreateDpad(bool pressed) => new() { ButtonIndex = JoyButton.DpadRight, Pressed = pressed };

    private void PushDpad(bool pressed) => PushThroughInput(CreateDpad(pressed));

    private void PushStick(bool pressed) => PushThroughInput(new InputEventJoypadMotion { Axis = JoyAxis.LeftX, AxisValue = pressed ? 1f : 0f });

    /// <summary>Input keeps track of what is held, so the engine sends the events of a gamepad through it.</summary>
    private void PushThroughInput(InputEvent @event)
    {
        Input.ParseInputEvent(@event);
        Input.FlushBufferedEvents();
        Push(@event);
    }

    private async Task WaitForMilliseconds(ulong milliseconds)
    {
        ulong end = Time.GetTicksMsec() + milliseconds;
        while (Time.GetTicksMsec() < end)
        {
            await WaitForFrames(1);
        }
    }
}

/// <summary>Stands in for game code: records the keys and buttons that no control used.</summary>
public partial class GameInputRecorder : Node
{
    private readonly List<string> _keys = [];

    public string TakeKeys()
    {
        string keys = string.Join(", ", _keys);
        _keys.Clear();
        return keys;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey key)
        {
            _keys.Add($"{key.Keycode} {(key.Pressed ? "down" : "up")}");
        }
        else if (@event is InputEventJoypadButton button)
        {
            _keys.Add($"{button.ButtonIndex} {(button.Pressed ? "down" : "up")}");
        }
    }
}
