#nullable disable
using System;
using Godot;

namespace NoesisGodot;

/// <summary>
/// A world-space NoesisGUI panel: XAML rendered onto a quad in 3D, with mouse input raycast from the camera and mapped into the view
/// (in-world screens, holo-panels, terminals).
///
/// The node is a StaticBody3D, so Godot's built-in ray picking delivers _InputEvent with world-space hit positions; it builds its own
/// QuadMesh and CollisionShape3D children at runtime.
///
/// Keyboard: the panel most recently clicked owns keyboard focus and receives key events via _UnhandledInput.
/// </summary>
[GlobalClass]
public partial class NoesisView3D : StaticBody3D
{
    /// <summary>
    /// Emitted for every new Root: when the view starts, when Xaml changes, after a reload, and when the view returns to the scene tree. Handlers
    /// for the elements of the page belong here, because every page has new elements. It comes shortly after the page was loaded and before it is
    /// drawn, so it is early enough to connect it in the _Ready of a parent node.
    /// </summary>
    [Signal]
    public delegate void PageLoadedEventHandler();

    /// <summary>
    /// The XAML file to show: a full path such as "res://UI/MainMenu.xaml", or a path in 'noesis_gui/resources/root'. Set another one to change
    /// the page of a running view, and the ViewModel after it if the new page has its own. When the file cannot be loaded, the old page stays.
    /// </summary>
    [Export(PropertyHint.FilePath, "*.xaml")]
    public string Xaml
    {
        get => _xaml;
        set
        {
            if (value != _xaml)
            {
                _xaml = value ?? "";
                ShowXaml();
            }
        }
    }

    /// <summary>Panel size in world units (meters).</summary>
    [Export]
    public Vector2 PanelSize
    {
        get => _panelSize;
        set
        {
            _panelSize = value;
            UpdateSize();
        }
    }

    /// <summary>Texture resolution per world unit. 512 → a 1.6x0.9 panel renders at 819x460.</summary>
    [Export(PropertyHint.Range, "64,2048,1")]
    public int PixelsPerMeter
    {
        get => _pixelsPerMeter;
        set
        {
            _pixelsPerMeter = value;
            UpdateSize();
        }
    }

    /// <summary>Unshaded (UI-like, ignores lighting). Disable for lit surfaces.</summary>
    [Export]
    public bool Unshaded
    {
        get => _unshaded;
        set
        {
            _unshaded = value;
            UpdateMaterial();
        }
    }

    /// <summary>Render the back face too.</summary>
    [Export]
    public bool DoubleSided
    {
        get => _doubleSided;
        set
        {
            _doubleSided = value;
            UpdateMaterial();
        }
    }

    private static NoesisView3D _keyboardOwner; // the panel that was clicked last

    private string _xaml = "";
    private Vector2 _panelSize = new(1.6f, 0.9f);
    private int _pixelsPerMeter = 512;
    private bool _unshaded = true;
    private bool _doubleSided;
    private readonly NoesisViewHost _host = new();
    private readonly NoesisKeyRouter _keys = new();
    private readonly QuadMesh _mesh = new();
    private readonly BoxShape3D _shape = new();
    private MeshInstance3D _meshInstance; // null before _Ready
    private ShaderMaterial _material;
    private Texture2D _picture;
    private Vector2I _pixelSize;
    private Vector2I _lastPointerPosition;
    private CapturedMouseButtons _capturedMouseButtons;
    private bool _hovered;

    [Flags]
    private enum CapturedMouseButtons : byte
    {
        None = 0,
        Left = 1,
        Right = 2,
        Middle = 4,
    }

    /// <summary>WPF-style DataContext for the root element. Accepts any CLR object (INotifyPropertyChanged recommended).
    /// Can be set before or after _Ready.</summary>
    public object ViewModel
    {
        get => _host.ViewModel;
        set => _host.ViewModel = value;
    }

    /// <summary>The underlying Noesis view (input, timers). Null as long as Root is null.</summary>
    public Noesis.View View => _host.View;

    /// <summary>
    /// The root element of the loaded XAML. Null outside of the scene tree, and when the view could not start, for example because the XAML file
    /// is missing. A reload creates a new one.
    /// </summary>
    public Noesis.FrameworkElement Root => _host.Root;

    /// <summary>The selected render backend and why it was selected.</summary>
    public NoesisRenderingStatus RenderingStatus => _host.RenderingStatus;

    internal NoesisInputMethod InputMethod => _keys.InputMethod;

    public override void _Ready()
    {
        _meshInstance = new MeshInstance3D { Mesh = _mesh, Visible = false };
        AddChild(_meshInstance);
        AddChild(new CollisionShape3D { Shape = _shape });
        UpdateSize();
        UpdateMaterial();

        InputRayPickable = true;

        // Cursor forwarding, scoped to hover (a 3D panel doesn't own a screen region the way a Control does, so we set the global cursor and reset
        // it when the mouse leaves the collider).
        MouseEntered += () => _hovered = true;
        MouseExited += OnMouseExited;
        _host.StartRequested += ShowXaml;
        _host.PageLoaded += () => EmitSignal(SignalName.PageLoaded);
        _host.CursorChanged += shape =>
        {
            if (_hovered)
            {
                Input.SetDefaultCursorShape((Input.CursorShape) (int) shape);
            }
        };

        ShowXaml();
    }

    // _Ready runs only once, so load the view again when the node comes back into the tree.
    public override void _EnterTree() => ShowXaml();

    /// <summary>Starts, changes or stops the view, so that it shows what the property names. Before _Ready and outside of the tree it waits.</summary>
    private void ShowXaml()
    {
        if (_meshInstance == null || !IsInsideTree())
        {
            return;
        }

        if (!_host.IsValid)
        {
            if (_host.Init(Xaml, _pixelSize, Name))
            {
                // GL-backed outputs use bottom-up row order; flip while sampling instead of copying rows on the CPU.
                _material.SetShaderParameter(NoesisViewMaterial.Flipped, _host.OutputIsFlipped);
                RenderingServer.FramePreDraw += ShowFirstFrame;
                GetTree().ProcessFrame += ShowChangesInPause;
            }
        }
        else if (Xaml == "")
        {
            StopView();
        }
        else if (Xaml != _host.Xaml)
        {
            _host.ChangeXaml(Xaml);
        }
    }

    /// <summary>Reloads the XAML document and rebuilds the view, preserving the ViewModel.</summary>
    public void ReloadXaml() => _host.ReloadXaml();

    private void UpdateSize()
    {
        _pixelSize = new Vector2I(Mathf.Max((int) (PanelSize.X * PixelsPerMeter), 1), Mathf.Max((int) (PanelSize.Y * PixelsPerMeter), 1));
        _mesh.Size = PanelSize;
        _shape.Size = new Vector3(PanelSize.X, PanelSize.Y, 0.01f);
        _host.Resize(_pixelSize);
    }

    private void UpdateMaterial()
    {
        if (_meshInstance == null)
        {
            return; // _Ready calls this again
        }

        _material = NoesisViewMaterial.CreateForPanel(Unshaded, DoubleSided);
        _material.SetShaderParameter(NoesisViewMaterial.Flipped, _host.OutputIsFlipped);
        _material.SetShaderParameter(NoesisViewMaterial.Picture, _picture);
        _meshInstance.MaterialOverride = _material;
    }

    public override void _Process(double delta)
    {
        NoesisHotReload.Pump(); // no-op outside editor runs
        if (_host.IsValid)
        {
            ReleaseButtonsNoLongerPressed();
            FollowFocus();
            _keys.RepeatDirection(_host.View);
            _host.AdvanceTime(delta);
            ShowChanges();
            UpdateInputMethod();
        }
    }

    /// <summary>
    /// A view can start after _Process, for example with a new scene. This is the last chance before Godot draws. Without it, the game would flash
    /// through between two pages.
    /// </summary>
    private void ShowFirstFrame()
    {
        if (_host.DrawnFrames == 0)
        {
            ShowChanges();
        }
    }

    /// <summary>_Process does not run in a paused game. The time of the UI stands still then, but it shows changes, as Godot's controls do.</summary>
    private void ShowChangesInPause()
    {
        if (!CanProcess() && IsVisibleInTree())
        {
            NoesisHotReload.Pump();
            ShowChanges();
        }
    }

    private void ShowChanges()
    {
        if (_host.RenderFrame(IsVisibleInTree()))
        {
            ShowPicture(_host.Texture);
        }
    }

    private void ShowPicture(Texture2D picture)
    {
        if (picture != _picture)
        {
            _picture = picture;
            _material.SetShaderParameter(NoesisViewMaterial.Picture, picture);
            _meshInstance.Visible = picture != null; // without a picture the panel would be plain white
        }
    }

    /// <summary>Mouse events delivered by Godot's ray picking (world-space hit position).</summary>
    public override void _InputEvent(Camera3D camera, InputEvent @event, Vector3 eventPosition, Vector3 normal, int shapeIdx)
    {
        if (!_host.IsValid)
        {
            return;
        }

        Vector2I px = WorldToPixels(eventPosition);
        _lastPointerPosition = px;

        switch (@event)
        {
            case InputEventMouseMotion:
                _host.View.MouseMove(px.X, px.Y);
                break;

            case InputEventMouseButton button:
                if (NoesisInputMapper.ForwardWheel(_host.View, button, px))
                {
                    break;
                }

                switch (button.ButtonIndex)
                {
                    case MouseButton.Left or MouseButton.Right or MouseButton.Middle:
                        CapturedMouseButtons capturedButton = ToCapturedButton(button.ButtonIndex);
                        Noesis.MouseButton nsButton = button.ButtonIndex switch
                        {
                            MouseButton.Right => Noesis.MouseButton.Right,
                            MouseButton.Middle => Noesis.MouseButton.Middle,
                            _ => Noesis.MouseButton.Left,
                        };
                        if (button.Pressed)
                        {
                            _capturedMouseButtons |= capturedButton;
                            GrabKeyboard();
                            if (button.DoubleClick)
                            {
                                _host.View.MouseDoubleClick(px.X, px.Y, nsButton);
                            }
                            else
                            {
                                _host.View.MouseButtonDown(px.X, px.Y, nsButton);
                            }
                        }
                        else
                        {
                            ReleaseCapturedButton(capturedButton, nsButton);
                        }

                        break;
                }

                break;
        }
    }

    /// <summary>Keyboard and gamepad for the focused panel, and scrolling on a trackpad for the one under the mouse. Ray picking does not deliver these.</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (!_host.IsValid)
        {
            return;
        }

        Viewport viewport = GetViewport(); // before the UI can close the panel, for example with Escape
        if (@event is InputEventPanGesture pan)
        {
            if (_hovered)
            {
                NoesisInputMapper.Pan(_host.View, pan, _lastPointerPosition);
                viewport.SetInputAsHandled();
            }
        }
        else if (HasKeyboard && _keys.Forward(_host.View, @event))
        {
            viewport.SetInputAsHandled();
        }
    }

    /// <summary>The panel that was clicked last gets the keys, unless one of these has the focus.</summary>
    private bool HasKeyboard => _keyboardOwner == this && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit or NoesisView);

    private void GrabKeyboard()
    {
        GetViewport().GuiReleaseFocus(); // a control with the focus would get the keys first
        if (_keyboardOwner == this)
        {
            return;
        }

        if (GodotObject.IsInstanceValid(_keyboardOwner))
        {
            _keyboardOwner.LoseKeyboard();
        }

        _keyboardOwner = this;
        _host.Activate();
    }

    private void LoseKeyboard()
    {
        _host.Deactivate();
        _keys.Reset();
    }

    /// <summary>Stops the caret while a text field of the game has the focus, so that only one blinks: where the typed text goes.</summary>
    private void FollowFocus()
    {
        if (HasKeyboard && !_host.IsActive)
        {
            _host.Activate();
        }
        else if (!HasKeyboard && _host.IsActive)
        {
            LoseKeyboard();
        }
    }

    private void ShowComposedWord()
    {
        if (_host.IsValid)
        {
            _keys.InputMethod.UpdateWord(_host.View);
        }
    }

    private void UpdateInputMethod()
    {
        if (!_host.IsValid)
        {
            return;
        }

        if (_keys.InputMethod.FindLine(_host.View, HasKeyboard) is { } line && GetViewport().GetCamera3D() is { } camera)
        {
            Vector2 start = camera.UnprojectPosition(PixelsToWorld(line.Position));
            Vector2 end = camera.UnprojectPosition(PixelsToWorld(line.End));
            _keys.InputMethod.Open(GetViewport(), new Rect2(start, end - start).Abs());
        }
    }

    private Vector3 PixelsToWorld(Vector2 pixels)
    {
        Vector2 local = (pixels / _pixelSize - new Vector2(0.5f, 0.5f)) * PanelSize;
        return ToGlobal(new Vector3(local.X, -local.Y, 0f));
    }

    private Vector2I WorldToPixels(Vector3 worldPosition)
    {
        // QuadMesh is centered at the origin in our local space, facing +Z,
        // local +Y up; texture V grows downward.
        Vector3 local = ToLocal(worldPosition);
        float u = Mathf.Clamp(local.X / PanelSize.X + 0.5f, 0f, 1f);
        float v = Mathf.Clamp(0.5f - local.Y / PanelSize.Y, 0f, 1f);
        int x = Mathf.Clamp((int) (u * _pixelSize.X), 0, _pixelSize.X - 1);
        int y = Mathf.Clamp((int) (v * _pixelSize.Y), 0, _pixelSize.Y - 1);
        return new Vector2I(x, y);
    }

    private void ReleaseButtonsNoLongerPressed()
    {
        ReleaseIfNoLongerPressed(CapturedMouseButtons.Left, MouseButton.Left, Noesis.MouseButton.Left);
        ReleaseIfNoLongerPressed(CapturedMouseButtons.Right, MouseButton.Right, Noesis.MouseButton.Right);
        ReleaseIfNoLongerPressed(CapturedMouseButtons.Middle, MouseButton.Middle, Noesis.MouseButton.Middle);
    }

    private void ReleaseIfNoLongerPressed(CapturedMouseButtons captured, MouseButton godotButton, Noesis.MouseButton noesisButton)
    {
        if ((_capturedMouseButtons & captured) != 0 && !Input.IsMouseButtonPressed(godotButton))
        {
            ReleaseCapturedButton(captured, noesisButton);
        }
    }

    private void ReleaseCapturedButton(CapturedMouseButtons captured, Noesis.MouseButton noesisButton)
    {
        if ((_capturedMouseButtons & captured) == 0)
        {
            return;
        }

        _host.View.MouseButtonUp(_lastPointerPosition.X, _lastPointerPosition.Y, noesisButton);
        _capturedMouseButtons &= ~captured;
        if (_capturedMouseButtons == CapturedMouseButtons.None && !_hovered && _host.IsValid) // the click can close the panel
        {
            NoesisInputMapper.MouseLeave(_host.View); // the drag ended outside the panel
        }
    }

    private static CapturedMouseButtons ToCapturedButton(MouseButton button) => button switch
    {
        MouseButton.Right => CapturedMouseButtons.Right,
        MouseButton.Middle => CapturedMouseButtons.Middle,
        _ => CapturedMouseButtons.Left,
    };

    public override void _Notification(int what)
    {
        _keys.InputMethod.Notify(what);
        if (what == MainLoop.NotificationOsImeUpdate)
        {
            CallDeferred(MethodName.ShowComposedWord); // the event handlers of the UI cannot add or remove nodes during a notification
        }

        // From now on, no input arrives here. Deferred, because the cause can be an event handler of the UI in the middle of a click.
        bool hidden = what == NotificationVisibilityChanged && !IsVisibleInTree();
        if (hidden || what == NotificationWMWindowFocusOut || what == NotificationPaused || what == NotificationDisabled)
        {
            CallDeferred(MethodName.CancelInput);
        }
    }

    private void CancelInput()
    {
        _host.CancelInput();
        _keys.Reset();
        _capturedMouseButtons = CapturedMouseButtons.None;
    }

    private void OnMouseExited()
    {
        // While a button is held, the UI may be dragging; it is released in _Process.
        if (_host.IsValid && _capturedMouseButtons == CapturedMouseButtons.None)
        {
            NoesisInputMapper.MouseLeave(_host.View);
        }

        ResetCursor();
    }

    private void ResetCursor()
    {
        if (_hovered)
        {
            Input.SetDefaultCursorShape(Input.CursorShape.Arrow);
            _hovered = false;
        }
    }

    public override void _ExitTree()
    {
        StopView();
        ResetCursor();
    }

    private void StopView()
    {
        if (_keyboardOwner == this)
        {
            _keyboardOwner = null;
        }

        if (_host.IsValid)
        {
            RenderingServer.FramePreDraw -= ShowFirstFrame;
            GetTree().ProcessFrame -= ShowChangesInPause;
        }

        _capturedMouseButtons = CapturedMouseButtons.None; // without a release, because that would click the button under the mouse
        _keys.Reset();
        _host.Dispose();
        ShowPicture(null);
    }
}
