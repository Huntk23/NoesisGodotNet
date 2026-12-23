using System;
using System.Collections.Generic;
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

    // Points in view units, see ViewInput.xaml.
    private static readonly Vector2 OnFirst = new(60, 15);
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
        await CheckKeyboardAsync();
        await CheckGamepadAsync();
        await CheckScaleAsync();
        await CheckReturningToTheTreeAsync();
        await CheckClosingFromTheUiAsync();
        await CheckPanelReturningToTheTreeAsync();
    }

    private void CheckNodeSettings()
    {
        var sceneView = GetNode<NoesisView>("SceneView");
        Check(sceneView.MouseFilter == Control.MouseFilterEnum.Ignore, $"The scene's mouse filter became {sceneView.MouseFilter}.");
        Check(sceneView.FocusMode == Control.FocusModeEnum.None, $"Focusable = false left the focus mode at {sceneView.FocusMode}.");

        var defaultView = GetNode<NoesisView>("DefaultView");
        Check(defaultView.MouseFilter == Control.MouseFilterEnum.Stop, $"The default mouse filter is {defaultView.MouseFilter}.");
        Check(defaultView.FocusMode == Control.FocusModeEnum.All, $"The default focus mode is {defaultView.FocusMode}.");
        Check(defaultView.Material is CanvasItemMaterial { BlendMode: CanvasItemMaterial.BlendModeEnum.PremultAlpha }, "The default material does not blend premultiplied alpha.");

        var codeView = new NoesisView { Xaml = Xaml, MouseFilter = Control.MouseFilterEnum.Pass, FocusMode = Control.FocusModeEnum.None };
        AddChild(codeView);
        Check(codeView.MouseFilter == Control.MouseFilterEnum.Pass, $"A mouse filter set from code became {codeView.MouseFilter}.");
        Check(codeView.FocusMode == Control.FocusModeEnum.None, $"A focus mode set from code became {codeView.FocusMode}.");

        sceneView.Free();
        defaultView.Free();
        codeView.Free();
    }

    /// <summary>A Godot button fills the viewport, with the view on top of it.</summary>
    private async Task CreateViewAsync()
    {
        _viewport = new SubViewport { Size = new Vector2I(400, 300) };
        AddChild(_viewport);
        var hud = new Control { Size = new Vector2(400, 300) };
        _viewport.AddChild(hud);

        _buttonBehind = new Button { Name = "Behind", Size = hud.Size };
        _buttonBehind.Pressed += () => _clicksBehind++;
        hud.AddChild(_buttonBehind);

        _view = new NoesisView { Name = "View", Xaml = Xaml, Size = hud.Size, ViewModel = "from the view model" };
        hud.AddChild(_view);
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

        Push(new InputEventMouseButton { Position = OnScroller, ButtonIndex = MouseButton.WheelDown, Pressed = true, Factor = 1f });
        Push(new InputEventMouseButton { Position = OnScroller, ButtonIndex = MouseButton.WheelDown, Pressed = false, Factor = 1f });
        await WaitForFrames(20);
        float offset = Find<Noesis.ScrollViewer>("Scroller").VerticalOffset;
        Check(Mathf.IsEqualApprox(offset, 48f, 0.5f), $"One wheel notch scrolled {offset} units instead of 48 (three lines).");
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
        // Input tracks "just pressed", so send the stick through it as the engine does.
        PushStick(JoyAxis.LeftY, 1f);
        await WaitForFrames(2);
        PushStick(JoyAxis.LeftY, 0f);
        await WaitForFrames(2);
        Check(second.IsKeyboardFocused && _view.HasFocus(), $"Left stick down: second XAML button focused={second.IsKeyboardFocused}, view focused={_view.HasFocus()}.");

        below.Free();
        _view.Size = new Vector2(400, 300);
        await WaitForFrames(2);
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
            Check(_view.View != null && _view.Texture != null, $"The view did not come back after {round} trips out of the tree.");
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
        var fadeOut = new Noesis.DoubleAnimation { To = 0f, Duration = new Noesis.Duration(TimeSpan.FromMilliseconds(20)) };
        Noesis.Storyboard.SetTarget(fadeOut, closing.Root);
        Noesis.Storyboard.SetTargetProperty(fadeOut, new Noesis.PropertyPath(Noesis.UIElement.OpacityProperty));
        var storyboard = new Noesis.Storyboard();
        storyboard.Children.Add(fadeOut);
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
        Check(_view.View != null && _view.Texture != null, "The view that the UI opened shows no frame.");
        Check(_view.RenderingStatus.Backend == backend, $"The view that the UI opened uses another backend than the one before: {_view.RenderingStatus}");
        Check(Find<Noesis.TextBlock>("Bound").Text == "from the next view model", "The view that the UI opened has the wrong view model.");
        closing.Free();
    }

    private async Task CheckPanelReturningToTheTreeAsync()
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
        var material = (StandardMaterial3D) panel.GetChild<MeshInstance3D>(0).MaterialOverride;
        Check(panel.GetChild<MeshInstance3D>(0).Visible && material.AlbedoTexture != null, "The 3D panel shows no frame after returning to the tree.");
        panel.Free();
    }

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

    private async Task ClickAsync(Vector2 position)
    {
        Move(position);
        Press(position, true);
        await WaitForFrames(1);
        Press(position, false);
        await WaitForFrames(1);
    }

    private async Task TapAsync(Key key, uint unicode)
    {
        Push(new InputEventKey { Keycode = key, PhysicalKeycode = key, Unicode = unicode, Pressed = true });
        Push(new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = false });
        await WaitForFrames(1);
    }

    private async Task TapAsync(JoyButton button)
    {
        Push(new InputEventJoypadButton { ButtonIndex = button, Pressed = true });
        Push(new InputEventJoypadButton { ButtonIndex = button, Pressed = false });
        await WaitForFrames(1);
    }

    private void PushStick(JoyAxis axis, float value)
    {
        var motion = new InputEventJoypadMotion { Axis = axis, AxisValue = value };
        Input.ParseInputEvent(motion);
        Input.FlushBufferedEvents();
        Push(motion);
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
