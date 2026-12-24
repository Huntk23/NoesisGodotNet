#nullable disable
using Godot;

namespace NoesisGodot;

/// <summary>
/// A Godot Control hosting a NoesisGUI view (screen-space UI).
///
/// Every frame, the Noesis view is updated and, when something changed, drawn into the texture that this TextureRect shows. The input events
/// of the control go to the Noesis view.
///
/// Works with every Godot renderer and composes like any Control. The heavy lifting lives in NoesisViewHost (shared with NoesisView3D), and
/// INoesisRenderBackend describes how the pixels get here.
/// </summary>
[GlobalClass]
public partial class NoesisView : TextureRect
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

    /// <summary>Update the UI every frame and draw it whenever it changed. Disable to update only when RequestRedraw() is called.</summary>
    [Export]
    public bool AlwaysRender { get; set; } = true;

    /// <summary>
    /// Let this view take keyboard and gamepad focus. Turn it off for a HUD that only shows information or only uses the mouse. (FocusMode
    /// "None" and MouseFilter "Pass" are the TextureRect defaults, so Godot does not save them in scenes; set them from code if you need them.)
    /// </summary>
    [Export]
    public bool Focusable
    {
        get => _focusable;
        set
        {
            if (value != _focusable)
            {
                _focusable = value;
                FocusMode = value ? FocusModeEnum.All : FocusModeEnum.None;
            }
        }
    }

    private string _xaml = "";
    private bool _focusable = true;
    private readonly NoesisViewHost _host = new();
    private readonly NoesisKeyRouter _keys = new();
    private readonly ShaderMaterial _material; // null when the scene has set another one
    private bool _blendsLinearColors;
    private bool _redrawRequested = true;
    private float _scale = 1f;
    private Label _errorOverlay;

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

    internal NoesisViewHost Host => _host;

    internal NoesisInputMethod InputMethod => _keys.InputMethod;

    /// <summary>Creates a view. It loads its XAML when it enters the scene tree.</summary>
    public NoesisView()
    {
        // Defaults for what the scene left untouched. Its own values are already set when the script is attached, so keep those.
        Material ??= _material = NoesisViewMaterial.CreateForCanvas();

        if (FocusMode == FocusModeEnum.None)
        {
            FocusMode = FocusModeEnum.All;
        }

        if (MouseFilter == MouseFilterEnum.Pass)
        {
            MouseFilter = MouseFilterEnum.Stop;
        }
    }

    public override void _Ready()
    {
        // The frame is rendered at this control's size on screen, so it always has to fill the control.
        StretchMode = StretchModeEnum.Scale;
        // Default KeepSize would make the frame texture dictate our minimum size, fighting container layout on every resize.
        ExpandMode = ExpandModeEnum.IgnoreSize;
        if (!Focusable)
        {
            FocusMode = FocusModeEnum.None;
        }

        Resized += UpdateSurface;
        // Activation drives focus visuals (caret blink, active selection).
        // Tied to Godot focus so exactly one view shows a caret at a time.
        FocusEntered += _host.Activate;
        FocusExited += _host.Deactivate;
        FocusExited += _keys.Reset;
        MouseExited += OnMouseExited;
        _host.CursorChanged += shape => MouseDefaultCursorShape = shape;
        _host.StartRequested += ShowXaml;
        _host.ReloadFailed += ShowReloadError;
        _host.PageLoaded += OnPageLoaded;

        ShowXaml();
    }

    // _Ready runs only once, so load the view again when the node comes back into the tree.
    public override void _EnterTree() => ShowXaml();

    /// <summary>Starts, changes or stops the view, so that it shows what the property names. Before _Ready and outside of the tree it waits.</summary>
    private void ShowXaml()
    {
        if (!IsNodeReady() || !IsInsideTree())
        {
            return;
        }

        if (!_host.IsValid)
        {
            StartView();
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

    private void StartView()
    {
        _scale = GetPixelScale();
        if (!_host.Init(Xaml, ToPixels(Size), Name, _scale))
        {
            return;
        }

        Texture = _host.Texture;
        // GL-backed outputs use bottom-up row order; flip while sampling instead of copying rows on the CPU.
        FlipV = _host.OutputIsFlipped;
        if (HasFocus())
        {
            _host.Activate();
        }

        _redrawRequested = true;
        RenderingServer.FramePreDraw += ShowFirstFrame;
        GetTree().ProcessFrame += ShowChangesInPause;
    }

    private void OnPageLoaded()
    {
        HideReloadError();
        EmitSignal(SignalName.PageLoaded);
    }

    private void ShowReloadError(string message)
    {
        if (_errorOverlay == null)
        {
            _errorOverlay = new Label
            {
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                MouseFilter = MouseFilterEnum.Ignore,
            };
            _errorOverlay.AddThemeColorOverride("font_color", new Color(1f, 0.62f, 0.62f));
            _errorOverlay.AddThemeStyleboxOverride("normal", new StyleBoxFlat
            {
                BgColor = new Color(0.12f, 0f, 0f, 0.88f),
                ContentMarginLeft = 12,
                ContentMarginRight = 12,
                ContentMarginTop = 8,
                ContentMarginBottom = 8,
            });
            AddChild(_errorOverlay);
            // Full-width strip hugging the bottom edge, growing UPWARD as the message wraps (plain BottomWide pins a zero-height rect at the
            // edge and the text renders below the view — invisible).
            _errorOverlay.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
            _errorOverlay.GrowVertical = GrowDirection.Begin;
        }

        _errorOverlay.Text = $"XAML error in '{Xaml}'{(_host.IsValid ? " (showing last good view)" : "")}:\n{message}";
        _errorOverlay.Visible = true;
    }

    private void HideReloadError()
    {
        if (_errorOverlay != null)
        {
            _errorOverlay.Visible = false;
        }
    }

    public override void _Process(double delta)
    {
        NoesisHotReload.Pump(); // no-op outside editor runs
        _redrawRequested |= _keys.RepeatDirection(_host.View);
        if (_host.IsValid)
        {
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
        if (!Mathf.IsEqualApprox(GetPixelScale(), _scale))
        {
            UpdateSurface();
        }

        UpdateMaterial();
        if (!AlwaysRender && !_redrawRequested && !_host.HasPendingFrame)
        {
            return; // the time goes on, so the next update brings animations to where they should be
        }

        _redrawRequested = false;
        _host.RenderFrame(IsVisibleInTree());
    }

    /// <summary>Render one frame on the next _Process, even when AlwaysRender is off or the UI did not change.</summary>
    public void RequestRedraw()
    {
        _redrawRequested = true;
        _host.InvalidateFrame();
    }

    /// <summary>Reloads the XAML document and rebuilds the view, preserving the ViewModel.</summary>
    public void ReloadXaml() => _host.ReloadXaml();

    #region Input

    public override void _GuiInput(InputEvent @event)
    {
        if (_host.IsValid && FocusMode != FocusModeEnum.None && NoesisInputMapper.IsPress(@event))
        {
            GrabFocus(); // for the keys that follow. Before the press, because Noesis can lose a quick tap when it is activated during the tap
        }

        if (!_host.IsValid)
        {
            return;
        }

        // Gamepad events come through here as well, before Godot moves the focus to a neighbouring control.
        Viewport viewport = GetViewport();
        bool handled = NoesisInputMapper.IsAlsoTouch(@event) || _keys.Forward(_host.View, @event) || NoesisInputMapper.Forward(_host.View, @event, _scale);
        _redrawRequested = true;
        if (handled)
        {
            AcceptEvent();
            viewport.SetInputAsHandled(); // AcceptEvent() does nothing when the UI has just closed this view, for example with Escape
        }
    }

    /// <summary>Lets the mouse through where the UI is empty, so controls behind the view and the game receive those clicks.</summary>
    public override bool _HasPoint(Vector2 point) => new Rect2(Vector2.Zero, Size).HasPoint(point) && _host.WantsMouseAt(point);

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

    private void ShowComposedWord()
    {
        if (_host.IsValid)
        {
            _keys.InputMethod.UpdateWord(_host.View);
            _redrawRequested = true;
        }
    }

    private void UpdateInputMethod()
    {
        if (_host.IsValid && _keys.InputMethod.FindLine(_host.View, HasFocus()) is { } line)
        {
            var area = new Rect2(line.Position / _scale, line.Size / _scale);
            _keys.InputMethod.Open(GetViewport(), GetGlobalTransformWithCanvas() * area);
        }
    }

    private void CancelInput()
    {
        _host.CancelInput();
        _keys.Reset();
        _redrawRequested = true;
    }

    private void OnMouseExited()
    {
        // While a button is held, the UI may be dragging and still receives the pointer.
        if (_host.IsValid && Input.GetMouseButtonMask() == 0)
        {
            NoesisInputMapper.MouseLeave(_host.View);
            _redrawRequested = true;
        }
    }

    #endregion

    #region Lifecycle

    /// <summary>Keeps the surface at the size this control has on screen.</summary>
    private void UpdateSurface()
    {
        _scale = GetPixelScale();
        if (_host.Resize(ToPixels(Size), _scale))
        {
            _redrawRequested = true;
        }
    }

    /// <summary>In a viewport with HDR 2D, Godot blends linear colors. The renderer Compatibility never does.</summary>
    private void UpdateMaterial()
    {
        bool blendsLinearColors = GetViewport().UseHdr2D && RenderingServer.GetRenderingDevice() != null;
        if (blendsLinearColors != _blendsLinearColors)
        {
            _blendsLinearColors = blendsLinearColors;
            _material?.SetShaderParameter(NoesisViewMaterial.BlendsLinearColors, blendsLinearColors);
        }
    }

    /// <summary>Screen pixels per canvas unit, from the window's stretch settings. Rendering at this scale keeps the UI sharp.</summary>
    private float GetPixelScale()
    {
        Vector2 stretch = GetViewport().GetStretchTransform().Scale;
        float scale = Mathf.Max(stretch.X, stretch.Y);
        return scale > 0f ? scale : 1f;
    }

    private Vector2I ToPixels(Vector2 size) => (Vector2I) (size * _scale).Round();

    public override void _ExitTree() => StopView();

    private void StopView()
    {
        if (_host.IsValid)
        {
            RenderingServer.FramePreDraw -= ShowFirstFrame;
            GetTree().ProcessFrame -= ShowChangesInPause;
        }

        _keys.Reset();
        _host.Dispose();
        Texture = null;
        HideReloadError();
    }

    #endregion
}
