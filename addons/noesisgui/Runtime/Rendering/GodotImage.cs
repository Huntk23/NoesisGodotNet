#nullable disable
using System;
using System.Collections.Generic;
using Godot;

namespace NoesisGodot;

/// <summary>A texture of the game, as it is now.</summary>
/// <param name="Rid">The texture in Godot's RenderingServer. It is not valid while there is nothing to show.</param>
/// <param name="Size">In pixels.</param>
/// <param name="IsViewport">The colours of a viewport are multiplied with their alpha already, as Noesis wants them. Those of other textures are not.</param>
/// <param name="IsLinear">Whether the colours are linear instead of sRGB.</param>
internal readonly record struct GodotPicture(Rid Rid, Vector2I Size, bool IsViewport = false, bool IsLinear = false);

/// <summary>Lets Noesis draw textures of the game with the device of a backend.</summary>
internal interface IGodotTextureImporter
{
    /// <summary>
    /// Call this for a new texture, and again when it has new content. The views draw it again when the result is another object. If it is the
    /// previous one, the device takes care of that itself.
    /// </summary>
    Noesis.Texture Import(GodotPicture picture, Noesis.Texture previous);

    /// <summary>Call this for a result of Import() that no image source shows any more.</summary>
    void Release(Noesis.Texture texture);

    /// <summary>Whether the player sees a view with this texture. If the device cannot tell, it is enough that there is a visible view.</summary>
    bool IsVisible(Noesis.Texture texture);
}

/// <summary>
/// An image source for XAML that shows a texture of the game and follows its changes.
///
/// Noesis draws a view again when an image source gets another texture, but it does not notice that the game has changed one. So this looks for
/// changes in every frame, before the views update.
/// </summary>
internal abstract class GodotImage
{
    private const int CheckInterval = 64; // frames

    private static readonly List<GodotImage> Images = []; // an atlas comes before its parts
    private static IGodotTextureImporter _importer; // of the view that updated last
    private static ulong _refreshedFrame;
    private static volatile bool _someHaveChanged; // Changed comes on any thread
    private static bool _isListening;

    private readonly GodotObject _origin;
    private readonly WeakReference<Noesis.BitmapSource> _source;

    // Noesis can still use the native object when nobody has the .NET object any more. This keeps it then, because the next change needs it.
    private Noesis.BitmapSource _usedSource;

    private bool _isDue = true; // for a check that is not done in every frame

    private GodotImage(GodotObject origin, Noesis.BitmapSource source)
    {
        _origin = origin;
        _source = new WeakReference<Noesis.BitmapSource>(source);
        _usedSource = source;
    }

    /// <summary>Returns the same object for the same texture as long as it is in use. So a list with one icon in every line has it only once.</summary>
    public static Noesis.BitmapSource GetSource(GodotObject origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        if (!GodotThread.IsMainThread())
        {
            throw new InvalidOperationException("Call ToImageSource() on the main thread.");
        }

        if (origin is CanvasTexture { DiffuseTexture: { } diffuseTexture })
        {
            origin = diffuseTexture;
        }

        foreach (GodotImage image in Images)
        {
            if (image._origin == origin && image.TryGetSource(out Noesis.BitmapSource existing))
            {
                return existing;
            }
        }

        NoesisServer.EnsureInitialized();
        GodotImage created = origin switch
        {
            SubViewport viewport => new ViewportImage(viewport),
            ViewportTexture => throw new ArgumentException("Call ToImageSource() on the SubViewport, not on its texture.", nameof(origin)),
            CanvasTexture or MeshTexture => throw new ArgumentException($"XAML cannot show a {origin.GetType().Name}.", nameof(origin)),
            AtlasTexture part => new AtlasImage(part),
            _ => new TextureImage((Texture2D) origin),
        };
        Noesis.BitmapSource source = created._usedSource;
        Images.Add(created);
        Listen();
        if (_importer != null)
        {
            created.Refresh(_importer, isOther: true); // not only in the next frame, because a view can show it in this one
        }

        return source;
    }

    /// <summary>Call this before a view updates.</summary>
    public static void RefreshAll(IGodotTextureImporter importer)
    {
        ulong frame = Engine.GetProcessFrames();
        bool isOther = !ReferenceEquals(importer, _importer);
        bool isNewFrame = frame != _refreshedFrame;
        _importer = importer;
        _refreshedFrame = frame;
        if (!isOther && !isNewFrame && !_someHaveChanged)
        {
            return;
        }

        _someHaveChanged = false;
        for (var index = 0; index < Images.Count; index++) // a changed AtlasTexture can add one
        {
            Images[index].Refresh(importer, isOther);
        }
    }

    private static void Listen()
    {
        if (!_isListening && Engine.GetMainLoop() is SceneTree tree)
        {
            _isListening = true;
            RenderingServer.FramePreDraw += OnFramePreDraw;
            tree.Root.TreeExiting += CloseAll; // or Godot reports the textures as leaks
        }
    }

    private static void StopListening()
    {
        if (_isListening && Engine.GetMainLoop() is SceneTree tree)
        {
            _isListening = false;
            RenderingServer.FramePreDraw -= OnFramePreDraw;
            tree.Root.TreeExiting -= CloseAll;
        }
    }

    /// <summary>All views of this frame are drawn, and Godot is about to draw its viewports.</summary>
    private static void OnFramePreDraw()
    {
        var turn = (int) (Engine.GetProcessFrames() % CheckInterval);
        for (int index = Images.Count - 1; index >= 0; index--)
        {
            GodotImage image = Images[index];
            if (index % CheckInterval == turn) // not all in every frame, because there can be thousands of icons
            {
                image._isDue = true;
                if (!image.IsInUse())
                {
                    image.Close();
                    Images.RemoveAt(index);
                    continue;
                }
            }

            (image as ViewportImage)?.PrepareRendering();
        }

        if (Images.Count == 0)
        {
            StopListening();
        }
    }

    private static void CloseAll()
    {
        StopListening();
        foreach (GodotImage image in Images)
        {
            image.Close();
        }

        Images.Clear();
        _importer = null;
    }

    /// <summary>Returns false when nobody has the image source any more, or the game has disposed it.</summary>
    private bool TryGetSource(out Noesis.BitmapSource source) => _source.TryGetTarget(out source) && Noesis.BaseComponent.getCPtr(source).Handle != IntPtr.Zero;

    /// <summary>Whether Noesis or the game still has the image source.</summary>
    private bool IsInUse()
    {
        if (!TryGetSource(out Noesis.BitmapSource source))
        {
            return false;
        }

        _usedSource = IsUsedByNoesis(source) ? source : null;
        return true;
    }

    /// <summary>The .NET object itself has one reference.</summary>
    private static bool IsUsedByNoesis(Noesis.BaseComponent component) => Noesis.BaseComponent.GetNumReferences(Noesis.BaseComponent.getCPtr(component).Handle) > 1;

    /// <summary>Changes when Godot replaces the texture on the graphics card. It is 0 without one, for example in headless mode.</summary>
    private static ulong GetHandle(Rid texture)
    {
        if (!texture.IsValid)
        {
            return 0;
        }

        Rid deviceTexture = RenderingServer.TextureGetRdTexture(texture);
        return deviceTexture.IsValid ? deviceTexture.Id : RenderingServer.TextureGetNativeHandle(texture);
    }

    /// <param name="importer">The device of the view that updates next.</param>
    /// <param name="isOther">Whether it is another device than the last time.</param>
    protected abstract void Refresh(IGodotTextureImporter importer, bool isOther);

    protected abstract void Close();

    /// <summary>One that is a texture itself, and not a part of another one.</summary>
    private abstract class WholeImage(GodotObject origin) : GodotImage(origin, new Noesis.TextureSource())
    {
        private Noesis.Texture _texture;
        private IGodotTextureImporter _owner; // of the texture

        protected bool IsVisible => _texture != null && _owner.IsVisible(_texture) && TryGetSource(out Noesis.BitmapSource source) && IsUsedByNoesis(source);

        /// <summary>Shows this picture, or nothing.</summary>
        protected void Show(IGodotTextureImporter importer, GodotPicture? picture)
        {
            Noesis.Texture texture = picture is { Size: { X: > 0, Y: > 0 } } visible ? importer.Import(visible, _texture) : null;
            if (ReferenceEquals(texture, _texture))
            {
                return;
            }

            if (TryGetSource(out Noesis.BitmapSource source))
            {
                ((Noesis.TextureSource) source).Texture = texture;
            }

            ReleaseTexture();
            _texture = texture;
            _owner = importer;
        }

        protected override void Close() => ReleaseTexture();

        private void ReleaseTexture()
        {
            if (_texture != null)
            {
                _owner.Release(_texture);
                _texture = null;
            }
        }
    }

    /// <summary>For example an icon from a file, a picture that the game draws, or a video.</summary>
    private sealed class TextureImage : WholeImage
    {
        private readonly Texture2D _texture;
        private readonly bool _changesSilently;
        private volatile bool _hasChanged = true;
        private ulong _handle;

        public TextureImage(Texture2D texture) : base(texture)
        {
            _texture = texture;
            _changesSilently = texture is CameraTexture or ExternalTexture or Texture2Drd || texture.IsClass("AnimatedTexture"); // its C# class is obsolete
            _texture.Changed += OnChanged;
        }

        private void OnChanged()
        {
            _hasChanged = true;
            _someHaveChanged = true;
        }

        protected override void Refresh(IGodotTextureImporter importer, bool isOther)
        {
            if (!GodotObject.IsInstanceValid(_texture))
            {
                Show(importer, null);
                return;
            }

            // Some textures, such as gradients, tell that they change, and do it only at the end of the frame. So look again after a change.
            bool isNew = _hasChanged || _changesSilently || isOther;
            if (isNew || (_isDue && _handle != GetHandle(_texture.GetRid())))
            {
                Rid rid = _texture.GetRid();
                _hasChanged = false;
                _handle = GetHandle(rid);
                Show(importer, new GodotPicture(rid, new Vector2I(_texture.GetWidth(), _texture.GetHeight())));
            }

            _isDue = isNew;
        }

        protected override void Close()
        {
            base.Close();
            if (GodotObject.IsInstanceValid(_texture))
            {
                _texture.Changed -= OnChanged;
            }
        }
    }

    /// <summary>A part of another texture.</summary>
    private sealed class AtlasImage : GodotImage
    {
        private readonly AtlasTexture _part;
        private volatile bool _hasChanged = true;

        public AtlasImage(AtlasTexture part) : base(part, new Noesis.CroppedBitmap())
        {
            _part = part;
            _part.Changed += OnChanged;
            if (part.Atlas != null)
            {
                GetSource(part.Atlas); // so that it comes first in the list
            }
        }

        private void OnChanged()
        {
            _hasChanged = true;
            _someHaveChanged = true;
        }

        protected override void Refresh(IGodotTextureImporter importer, bool isOther)
        {
            if (!_hasChanged || !TryGetSource(out Noesis.BitmapSource source))
            {
                return;
            }

            _hasChanged = false;
            var crop = (Noesis.CroppedBitmap) source;
            crop.Source = null; // or Noesis complains when the new part does not fit into the previous atlas
            if (GodotObject.IsInstanceValid(_part) && _part.Atlas is { } atlas)
            {
                Vector2 atlasSize = atlas.GetSize();
                Vector2 size = _part.Region.Size;
                size = new Vector2(size.X == 0f ? atlasSize.X : size.X, size.Y == 0f ? atlasSize.Y : size.Y); // as in Godot
                Rect2 region = new Rect2(_part.Region.Position, size).Intersection(new Rect2(Vector2.Zero, atlasSize));
                if (region.HasArea())
                {
                    crop.SourceRect = new Noesis.Int32Rect((int) region.Position.X, (int) region.Position.Y, (int) region.Size.X, (int) region.Size.Y);
                    crop.Source = GetSource(atlas);
                }
            }
        }

        protected override void Close()
        {
            if (GodotObject.IsInstanceValid(_part))
            {
                _part.Changed -= OnChanged;
            }
        }
    }

    /// <summary>What a viewport renders. Godot renders it after the views are drawn, so they show its picture from the last frame.</summary>
    private sealed class ViewportImage(SubViewport viewport) : WholeImage(viewport)
    {
        private GodotPicture _picture;
        private ulong _handle;
        private bool _hasContent;
        private bool _wasRendered; // since the last call of Refresh()

        protected override void Refresh(IGodotTextureImporter importer, bool isOther)
        {
            if (!GodotObject.IsInstanceValid(viewport))
            {
                Show(importer, null);
                return;
            }

            Rid rid = viewport.GetViewportRid();
            Rid texture = RenderingServer.ViewportGetTexture(rid);
            ulong handle = GetHandle(texture);
            bool isLinear = viewport.UseHdr2D && RenderingServer.GetRenderingDevice() != null; // with OpenGL, it stays sRGB
            var picture = new GodotPicture(texture, viewport.Size, true, isLinear);
            bool isNew = handle != _handle || picture != _picture;
            if (isNew)
            {
                // The content of a new texture is undefined until the viewport renders. If it does not, there is no point in waiting.
                bool willRender = viewport.IsInsideTree() && RenderingServer.ViewportGetUpdateMode(rid) != RenderingServer.ViewportUpdateMode.Disabled;
                _hasContent = !willRender || (_handle == 0 && HasRendered(rid));
                _handle = handle;
                _picture = picture;
            }
            else
            {
                _hasContent |= _wasRendered;
            }

            if (isNew || _wasRendered || isOther)
            {
                _wasRendered = false;
                Show(importer, _hasContent ? picture : picture with { Rid = default });
            }
        }

        private static bool HasRendered(Rid viewport) =>
            RenderingServer.ViewportGetRenderInfo(viewport, RenderingServer.ViewportRenderInfoType.Visible, RenderingServer.ViewportRenderInfo.DrawCallsInFrame) > 0
            || RenderingServer.ViewportGetRenderInfo(viewport, RenderingServer.ViewportRenderInfoType.Canvas, RenderingServer.ViewportRenderInfo.DrawCallsInFrame) > 0;

        /// <summary>Lets the viewport render while the player sees it in a view. With "When Visible", Godot does that only for its own nodes.</summary>
        public void PrepareRendering()
        {
            if (!GodotObject.IsInstanceValid(viewport))
            {
                return;
            }

            Rid rid = viewport.GetViewportRid();
            RenderingServer.ViewportUpdateMode mode = RenderingServer.ViewportGetUpdateMode(rid);
            if (viewport.RenderTargetUpdateMode == SubViewport.UpdateMode.WhenVisible)
            {
                RenderingServer.ViewportUpdateMode wanted = IsVisible ? RenderingServer.ViewportUpdateMode.Always : RenderingServer.ViewportUpdateMode.WhenVisible;
                if (mode != wanted)
                {
                    mode = wanted;
                    RenderingServer.ViewportSetUpdateMode(rid, mode);
                }
            }

            _wasRendered |= viewport.IsInsideTree() && mode is not (RenderingServer.ViewportUpdateMode.Disabled or RenderingServer.ViewportUpdateMode.WhenVisible);
        }

        protected override void Close()
        {
            base.Close();
            if (GodotObject.IsInstanceValid(viewport) && viewport.RenderTargetUpdateMode == SubViewport.UpdateMode.WhenVisible)
            {
                RenderingServer.ViewportSetUpdateMode(viewport.GetViewportRid(), RenderingServer.ViewportUpdateMode.WhenVisible);
            }
        }
    }
}
