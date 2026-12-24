#nullable disable
using System;
using Godot;

namespace NoesisGodot;

/// <summary>
/// The node-agnostic core of a hosted Noesis view: XAML loading, view/renderer lifecycle, per-frame rendering into a texture,
/// hot-reload, disposal. NoesisView (2D Control) and NoesisView3D (world-space panel) both wrap this.
/// </summary>
internal sealed class NoesisViewHost : IDisposable
{
    public string Xaml { get; private set; } = "";

    public Noesis.View View { get; private set; }

    public Noesis.FrameworkElement Root { get; private set; }

    /// <summary>The rendered frame, blank before the first one. It stays the same object until Dispose(), also when the size changes.</summary>
    public Texture2D Texture => _backend?.Texture;

    /// <summary>How many frames were drawn since Init(). It stands still while the UI does not change.</summary>
    internal long DrawnFrames { get; private set; }

    /// <summary>Whether RenderFrame() still has something to draw. It waits while Godot draws nothing, for example in a minimized window.</summary>
    internal bool HasPendingFrame => IsValid && _hasChanges;

    /// <summary>True when the backend output is bottom-up; the displaying node compensates with FlipV or a UV transform.</summary>
    public bool OutputIsFlipped => _backend?.OutputIsFlipped ?? false;

    /// <summary>The selected render backend and why it was selected.</summary>
    public NoesisRenderingStatus RenderingStatus { get; private set; } = NoesisRenderingStatus.NotInitialized;

    public bool IsValid => View != null && _backend != null;

    /// <summary>Whether typed text goes to this view.</summary>
    public bool IsActive { get; private set; }

    private INoesisRenderBackend _backend;
    private Vector2I _size;
    private Vector2I _drawnSize;
    private float _scale = 1f;
    private double _seconds; // how long the UI has been running
    private ulong _lastTicks;
    private ulong _lastFrame;
    private object _viewModel;
    private bool _viewModelIsWaiting; // the next frame gives it to the page
    private string _ownerName = "";
    private Control.CursorShape _cursor = Control.CursorShape.Arrow;
    private bool _isNewPage; // PageLoaded was not raised for it yet
    private bool _hasChanges; // the texture does not show the current state of the view

    private static readonly bool RecordsMovie = OS.HasFeature("movie"); // Godot's Movie Maker mode

    /// <summary>WPF-style DataContext for the root element. Can be set before Init.</summary>
    public object ViewModel
    {
        get => Root?.DataContext ?? _viewModel;
        set
        {
            _viewModel = value;
            _viewModelIsWaiting = false;
            if (Root != null)
            {
                Root.DataContext = value;
            }
        }
    }

    /// <summary>Raised when a hot-reload attempt fails to parse (the last good view stays up).</summary>
    public event Action<string> ReloadFailed;

    /// <summary>
    /// Raised once for every new Root, before the page is drawn. Not at once, so that the code that creates the view or changes the page can add
    /// its handlers and set the ViewModel.
    /// </summary>
    public event Action PageLoaded;

    /// <summary>Raised by ReloadXaml() when the view could not start before, for example because the file had an error.</summary>
    public event Action StartRequested;

    /// <summary>Raised when the UI requests a mouse cursor (I-beam over text, hand over links).</summary>
    public event Action<Control.CursorShape> CursorChanged;

    internal void NotifyCursor(Control.CursorShape shape)
    {
        if (shape != _cursor)
        {
            _cursor = shape;
            CursorChanged?.Invoke(shape);
        }
    }

    internal void NotifyReloadFailed(string message) => ReloadFailed?.Invoke(message);

    /// <summary>Loads the XAML and creates the view.</summary>
    /// <param name="size">Surface size in pixels.</param>
    /// <param name="scale">Surface pixels per UI unit. The UI is laid out in size / scale units.</param>
    public bool Init(string xaml, Vector2I size, string ownerName, float scale = 1f)
    {
        _scale = scale;
        RenderingStatus = NoesisRenderingStatus.NotInitialized;
        _ownerName = ownerName;
        Xaml = xaml ?? "";
        _size = Clamp(size);

        NoesisServer.EnsureInitialized();

        if (Xaml == "")
        {
            // Deferred, because games often set it when the parent node is ready.
            Callable.From(WarnIfEmpty).CallDeferred();
            return false;
        }

        NoesisHotReload.Register(this); // also when it fails, so that a correction of the file starts the view
        Noesis.FrameworkElement root;
        try
        {
            root = LoadRoot(_viewModel);
        }
        catch (Exception e)
        {
            GD.PushError($"[NoesisGUI] {_ownerName}: failed to load '{Xaml}': {e.Message}");
            return false;
        }

        Noesis.View view = null;
        INoesisRenderBackend backend = null;
        NoesisRenderingStatus selectedStatus = null;
        bool rendererInitialized = false;
        try
        {
            view = CreateView(root);
            bool wantZeroCopy = NoesisServer.GetSettingBool("noesis_gui/rendering/zero_copy", true);
            NoesisRenderBackendResult backendResult = NoesisRenderBackendFactory.Create(_size.X, _size.Y, _ownerName, wantZeroCopy);
            RenderingStatus = backendResult.Status;
            if (!backendResult.Succeeded)
            {
                throw backendResult.Error;
            }

            backend = backendResult.Backend;
            selectedStatus = backendResult.Status;
            InitializeRenderer(view, backend);
            rendererInitialized = true;
            if (IsActive)
            {
                view.Activate();
            }
        }
        catch (Exception e)
        {
            if (selectedStatus?.IsReady == true)
            {
                RenderingStatus = NoesisRenderingStatus.Unavailable($"{selectedStatus.BackendName} initialized, but Noesis view setup failed: {e.Message}");
            }

            if (rendererInitialized)
            {
                TryShutdownRenderer(view, backend, "failed initialization cleanup");
            }

            TryDisposeBackend(backend, "failed initialization cleanup");
            GD.PushError($"[NoesisGUI] {_ownerName}: view initialization failed: {e.Message}");
            return false;
        }

        Root = root;
        View = view;
        _backend = backend;
        _drawnSize = _size;
        _hasChanges = true;
        AnnouncePage();
        return true;
    }

    /// <summary>
    /// Call this in every _Process. The UI runs in real time, also in slow motion, but it stands still while its node does not process, for
    /// example in a paused game.
    /// </summary>
    public void AdvanceTime(double delta)
    {
        ulong frame = Engine.GetProcessFrames();
        ulong ticks = Time.GetTicksUsec();
        if (frame == _lastFrame + 1)
        {
            _seconds += RecordsMovie ? delta : (ticks - _lastTicks) / 1_000_000.0; // drawing a movie takes longer than showing it
        }

        _lastFrame = frame;
        _lastTicks = ticks;
    }

    /// <summary>Ticks the view and, when something changed, renders one frame into Texture. Returns false if there is no frame to show.</summary>
    /// <param name="isVisible">Whether the player sees the view. The viewports of the game in a hidden view do not have to render.</param>
    public bool RenderFrame(bool isVisible = true)
    {
        ReportNewPage();
        if (!IsValid)
        {
            return false;
        }

        if (_viewModelIsWaiting)
        {
            ViewModel = _viewModel;
        }

        GodotImage.RefreshAll(_backend.Importer);
        Noesis.View view = View;
        Vector2I size = _size;
        bool changed = _backend.Update(view, _seconds);
        _hasChanges |= changed; // in two steps, because an event handler in the UI can set it as well
        _hasChanges |= IsValid && _backend.HasOldTexture;
        if (_hasChanges && view == View) // an event handler can also close or reload the view
        {
            DrawChanges(size);
        }

        if (isVisible && IsValid)
        {
            _backend.MarkVisible();
        }

        return DrawnFrames > 0;
    }

    private void DrawChanges(Vector2I size)
    {
        // Not earlier: with a new size the picture is blank until it is drawn, and Godot would show that.
        if (size != _drawnSize && _backend.CanDraw)
        {
            _backend.Resize(size.X, size.Y);
            _drawnSize = size;
        }

        bool draw = _backend.CanDraw;
        _backend.BeginContext();
        try
        {
            View.Renderer.UpdateRenderTree();
            if (draw)
            {
                _backend.Draw(View.Renderer);
            }
        }
        finally
        {
            _backend.EndContext();
        }

        if (draw)
        {
            _backend.Publish();
            _hasChanges = size != _size;
            DrawnFrames++;
        }
    }

    /// <summary>Draws the next frame even when Noesis reports no changes.</summary>
    public void InvalidateFrame() => _hasChanges = true;

    /// <summary>Changes the surface size and scale (see Init) for the next frame. Returns false if both stay the same.</summary>
    public bool Resize(Vector2I size, float scale = 1f)
    {
        size = Clamp(size);
        if (!IsValid || (size == _size && Mathf.IsEqualApprox(scale, _scale)))
        {
            return false;
        }

        _size = size;
        _scale = scale;
        View.SetSize(_size.X, _size.Y);
        View.SetScale(_scale);
        _hasChanges = true;
        return true;
    }

    /// <summary>
    /// Whether the UI wants the mouse at this point (in UI units). Areas without a hit-testable element do not, unless an element holds the
    /// mouse: a drag, or an open menu or drop-down that closes when something else is clicked.
    /// </summary>
    public bool WantsMouseAt(Vector2 point)
    {
        if (!IsValid)
        {
            return false;
        }

        if (Root.Mouse.Captured != null)
        {
            return true;
        }

        // Popups are not children of Root, so start at the topmost visual.
        var top = (Noesis.Visual) Noesis.VisualTreeHelper.GetRoot(Root);
        return Noesis.VisualTreeHelper.HitTest(top, new Noesis.Point(point.X, point.Y)).VisualHit != null;
    }

    /// <summary>Activation drives focus visuals (caret blink, active selection).</summary>
    public void Activate()
    {
        IsActive = true;
        View?.Activate();
    }

    public void Deactivate()
    {
        IsActive = false;
        View?.Deactivate();
    }

    /// <summary>
    /// Forgets the keys and mouse buttons that are down, without clicking anything. Call this when their release will not arrive. Otherwise Alt
    /// stays pressed after every Alt+Tab, and a slider that was being dragged keeps following the mouse.
    /// </summary>
    internal void CancelInput()
    {
        View?.Deactivate();
        if (IsActive)
        {
            View?.Activate();
        }
    }

    /// <summary>Reloads the XAML and rebuilds the view, preserving the ViewModel. The previous view stays up when that fails.</summary>
    public void ReloadXaml()
    {
        if (!IsValid)
        {
            StartRequested?.Invoke();
        }
        else if (Reload(_viewModel) is { } error)
        {
            ReportReloadFailure(error);
        }
    }

    /// <summary>
    /// Shows another XAML file. The previous view stays up when that fails. The ViewModel stays too, but games often set the one of the new page
    /// right after this. Bindings to the old one would fail and log errors, so it waits until the next frame.
    /// </summary>
    public void ChangeXaml(string xaml)
    {
        Xaml = xaml;
        if (Reload(null) is { } error)
        {
            GD.PushError($"[NoesisGUI] {_ownerName}: failed to load '{Xaml}', keeping previous view: {error.Message}");
            return;
        }

        _viewModelIsWaiting = _viewModel != null; // without one, the page keeps what its XAML sets
    }

    /// <summary>Returns null, or what went wrong.</summary>
    private Exception Reload(object viewModel)
    {
        Noesis.FrameworkElement newRoot = null;
        Noesis.View newView = null;
        bool rendererInitialized = false;
        try
        {
            newRoot = LoadRoot(viewModel);
            newView = CreateView(newRoot);
            InitializeRenderer(newView, _backend);
            rendererInitialized = true;
            if (IsActive)
            {
                newView.Activate();
            }
        }
        catch (Exception e)
        {
            if (rendererInitialized)
            {
                TryShutdownRenderer(newView, _backend, "failed reload cleanup");
            }

            return e;
        }

        Noesis.View previousView = View;
        Root = newRoot;
        View = newView;
        _hasChanges = true;
        NotifyCursor(Control.CursorShape.Arrow); // a new view starts with it, but reports only changes
        TryShutdownRenderer(previousView, _backend, "previous view shutdown after reload");
        AnnouncePage();
        return null;
    }

    private void AnnouncePage()
    {
        _isNewPage = true;
        Callable.From(ReportNewPage).CallDeferred();
    }

    private void ReportNewPage()
    {
        if (_isNewPage && IsValid)
        {
            _isNewPage = false;
            PageLoaded?.Invoke();
        }
    }

    public void Dispose()
    {
        NoesisHotReload.Unregister(this);
        TryShutdownRenderer(View, _backend, "view disposal");
        TryDisposeBackend(_backend, "view disposal");
        _backend = null;
        View = null;
        Root = null;
        DrawnFrames = 0;
        NotifyCursor(Control.CursorShape.Arrow);
        IsActive = false;
        RenderingStatus = NoesisRenderingStatus.NotInitialized;
    }

    private void WarnIfEmpty()
    {
        if (Xaml == "")
        {
            GD.PushWarning($"[NoesisGUI] {_ownerName}: 'Xaml' is empty, so there is nothing to show.");
        }
    }

    private Noesis.FrameworkElement LoadRoot(object viewModel)
    {
        // Noesis returns null when it cannot find or read the file, and logs the reason.
        string path = GodotResourceUtil.ToNoesisPath(Xaml, GodotResourceUtil.ResourceRoot);
        var root = (Noesis.FrameworkElement) Noesis.GUI.LoadXaml(path) ?? throw new InvalidOperationException(NoesisServer.LastLogError);
        if (viewModel != null)
        {
            root.DataContext = viewModel;
        }

        return root;
    }

    private Noesis.View CreateView(Noesis.FrameworkElement root)
    {
        Noesis.View view = Noesis.GUI.CreateView(root);
        view.SetFlags(Noesis.RenderFlags.PPAA); // smooth edges; no backend uses multisampling
        view.SetScale(_scale);
        // A new view has the mouse at (0, 0). Move it away before the first layout, or what is there looks hovered until the mouse moves.
        NoesisInputMapper.MouseLeave(view);
        view.SetSize(_size.X, _size.Y);
        return view;
    }

    private static void InitializeRenderer(Noesis.View view, INoesisRenderBackend backend)
    {
        // Renderer initialization must happen while the backend's GL context is current.
        backend.BeginContext();
        try
        {
            view.Renderer.Init(backend.Device);
        }
        finally
        {
            backend.EndContext();
        }
    }

    private static void ShutdownRenderer(Noesis.View view, INoesisRenderBackend backend)
    {
        backend.BeginContext();
        try
        {
            view.Renderer.Shutdown();
        }
        finally
        {
            backend.EndContext();
        }
    }

    private void TryShutdownRenderer(Noesis.View view, INoesisRenderBackend backend, string operation)
    {
        if (view == null || backend == null)
        {
            return;
        }

        try
        {
            ShutdownRenderer(view, backend);
        }
        catch (Exception e)
        {
            GD.PushWarning($"[NoesisGUI] {_ownerName}: {operation} failed: {e.Message}");
        }
    }

    private void TryDisposeBackend(INoesisRenderBackend backend, string operation)
    {
        if (backend == null)
        {
            return;
        }

        try
        {
            backend.Dispose();
        }
        catch (Exception e)
        {
            GD.PushWarning($"[NoesisGUI] {_ownerName}: {operation} failed while disposing the render backend: {e.Message}");
        }
    }

    private void ReportReloadFailure(Exception e)
    {
        // Common during hot-reload: a half-written file, invalid markup, or renderer initialization failure.
        if (!NoesisHotReload.Silenced)
        {
            GD.PushWarning($"[NoesisGUI] {_ownerName}: reload of '{Xaml}' failed, keeping previous view: {e.Message}");
        }

        ReloadFailed?.Invoke(e.Message);
    }

    private static Vector2I Clamp(Vector2I s) => new(Mathf.Max(s.X, 1), Mathf.Max(s.Y, 1));
}
