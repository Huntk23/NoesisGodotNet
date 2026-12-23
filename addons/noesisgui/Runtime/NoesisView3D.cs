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
    /// The XAML file to show: a full path such as "res://UI/MainMenu.xaml", or a path in 'noesis_gui/resources/root'. It is loaded when the view
    /// enters the scene tree.
    /// </summary>
    [Export(PropertyHint.FilePath, "*.xaml")]
    public string Xaml { get; set; } = "";

    /// <summary>Panel size in world units (meters).</summary>
    [Export]
    public Vector2 PanelSize { get; set; } = new(1.6f, 0.9f);

    /// <summary>Texture resolution per world unit. 512 → a 1.6x0.9 panel renders at 819x460.</summary>
    [Export(PropertyHint.Range, "64,2048,1")]
    public int PixelsPerMeter { get; set; } = 512;

    /// <summary>Unshaded (UI-like, ignores lighting). Disable for lit surfaces.</summary>
    [Export]
    public bool Unshaded { get; set; } = true;

    /// <summary>Render the back face too.</summary>
    [Export]
    public bool DoubleSided { get; set; }

    private static NoesisView3D _keyboardOwner;

    private readonly NoesisViewHost _host = new();
    private readonly NoesisKeyRouter _keys = new();
    private MeshInstance3D _meshInstance;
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

    public override void _Ready()
    {
        _pixelSize = new Vector2I(Mathf.Max((int) (PanelSize.X * PixelsPerMeter), 1), Mathf.Max((int) (PanelSize.Y * PixelsPerMeter), 1));

        _material = NoesisViewMaterial.CreateForPanel(Unshaded, DoubleSided);

        _meshInstance = new MeshInstance3D
        {
            Mesh = new QuadMesh { Size = PanelSize },
            MaterialOverride = _material,
            Visible = false,
        };
        AddChild(_meshInstance);

        var collision = new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = new Vector3(PanelSize.X, PanelSize.Y, 0.01f) },
        };
        AddChild(collision);

        InputRayPickable = true;

        // Cursor forwarding, scoped to hover (a 3D panel doesn't own a screen region the way a Control does, so we set the global cursor and reset
        // it when the mouse leaves the collider).
        MouseEntered += () => _hovered = true;
        MouseExited += OnMouseExited;
        _host.CursorChanged += shape =>
        {
            if (_hovered)
            {
                Input.SetDefaultCursorShape((Input.CursorShape) (int) shape);
            }
        };

        StartView();
    }

    public override void _EnterTree()
    {
        // _Ready runs only once, so load the view again when the node comes back into the tree.
        if (IsNodeReady())
        {
            StartView();
        }
    }

    private void StartView()
    {
        if (!_host.Init(Xaml, _pixelSize, Name))
        {
            return;
        }

        // GL-backed outputs use bottom-up row order; flip while sampling instead of copying rows on the CPU.
        _material.SetShaderParameter(NoesisViewMaterial.Flipped, _host.OutputIsFlipped);
        _meshInstance.Visible = false; // until there is a frame to show; without a texture the panel would be plain white
    }

    public override void _Process(double delta)
    {
        if (!_host.IsValid)
        {
            return;
        }

        ReleaseButtonsNoLongerPressed();
        NoesisHotReload.Pump();

        if (_host.RenderFrame())
        {
            ShowPicture(_host.Texture);
            _meshInstance.Visible = true;
        }
    }

    private void ShowPicture(Texture2D picture)
    {
        if (picture != _picture)
        {
            _picture = picture;
            _material.SetShaderParameter(NoesisViewMaterial.Picture, picture);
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

    /// <summary>Keyboard and gamepad for the focused panel (neither is position-based, so they don't come through ray picking).</summary>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (_keyboardOwner != this || !_host.IsValid)
        {
            return;
        }

        if (_keys.Forward(_host.View, @event))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    private void GrabKeyboard()
    {
        if (_keyboardOwner == this)
        {
            return;
        }

        if (GodotObject.IsInstanceValid(_keyboardOwner))
        {
            _keyboardOwner._host.Deactivate();
            _keyboardOwner._keys.Reset();
        }

        _keyboardOwner = this;
        _host.Activate();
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
        if (_capturedMouseButtons == CapturedMouseButtons.None && !_hovered)
        {
            NoesisInputMapper.MouseLeave(_host.View); // the drag ended outside the panel
        }
    }

    private void ReleaseAllCapturedButtons()
    {
        if (!_host.IsValid)
        {
            _capturedMouseButtons = CapturedMouseButtons.None;
            return;
        }

        ReleaseCapturedButton(CapturedMouseButtons.Left, Noesis.MouseButton.Left);
        ReleaseCapturedButton(CapturedMouseButtons.Right, Noesis.MouseButton.Right);
        ReleaseCapturedButton(CapturedMouseButtons.Middle, Noesis.MouseButton.Middle);
    }

    private static CapturedMouseButtons ToCapturedButton(MouseButton button) => button switch
    {
        MouseButton.Right => CapturedMouseButtons.Right,
        MouseButton.Middle => CapturedMouseButtons.Middle,
        _ => CapturedMouseButtons.Left,
    };

    public override void _Notification(int what)
    {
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
        if (_keyboardOwner == this)
        {
            _keyboardOwner = null;
        }

        ResetCursor();
        ReleaseAllCapturedButtons();
        _host.Dispose();
        _keys.Reset();
        if (_material != null)
        {
            ShowPicture(null);
        }
    }
}
