#nullable disable
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Godot;
using ImageFlags = NoesisGodot.NoesisShaderSource.ImageFlags;
using Paint = NoesisGodot.NoesisShaderSource.Paint;
using Shape = NoesisGodot.NoesisShaderSource.Shape;

namespace NoesisGodot;

/// <summary>
/// Lets Noesis draw with Godot's RenderingDevice, which is the same for Vulkan, Direct3D 12 and Metal. The views are drawn straight into
/// textures that Godot shows.
///
/// The calls that Noesis makes for a frame are recorded first. Submit() then uploads all vertices at once and issues one draw list for each
/// render target. Godot does not allow uploads during a draw list, so without the recording they would split the draw lists.
///
/// Use it on Godot's render thread only.
/// </summary>
internal sealed class GodotRenderDevice : Noesis.RenderDevice, IGodotTextureImporter
{
    /// <summary>What a view is drawn into, and the texture that shows it in Godot.</summary>
    public sealed class ViewTarget
    {
        public Texture2Drd Texture { get; } = new();

        internal Surface Surface;
        internal Rid Color;
        internal Rid Stencil;

        /// <summary>The textures of the game in the last picture, and the version of their content.</summary>
        internal readonly Dictionary<GameTexture, int> GameTextures = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether the game has changed one of them since then.</summary>
        public bool HasOldTexture
        {
            get
            {
                foreach ((GameTexture texture, int version) in GameTextures)
                {
                    if (texture.Version != version)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public void MarkVisible()
        {
            if (GameTextures.Count > 0)
            {
                ulong frame = Engine.GetProcessFrames();
                foreach (GameTexture texture in GameTextures.Keys)
                {
                    texture.VisibleFrame = frame;
                }
            }
        }
    }

    /// <summary>A framebuffer.</summary>
    internal sealed class Surface(Rid framebuffer, long format, int width, int height)
    {
        public readonly Rid Framebuffer = framebuffer;
        public readonly long Format = format;
        public readonly Rect2I Area = new(0, 0, width, height);

        /// <summary>The content is undefined until the first pass clears it.</summary>
        public bool IsNew;
    }

    /// <summary>A stencil buffer that render targets share, because they are never drawn at the same time.</summary>
    private sealed class StencilBuffer(Rid rid)
    {
        public readonly Rid Rid = rid;
        public int Users;
    }

    internal class DeviceTexture(Rid rid, uint width, uint height, uint levels, Noesis.TextureFormat format) : Noesis.Texture
    {
        public readonly Rid Rid = rid;
        public readonly int Levels = (int) levels;
        public readonly bool HasOneChannel = format == Noesis.TextureFormat.R8;

        /// <summary>Uniform sets with this texture. Godot frees them together with it.</summary>
        public readonly List<(int Key, Rid Set)> UniformSets = new(1);

        /// <summary>One for each mipmap level. Only textures that Noesis updates have them.</summary>
        public Surface[] Surfaces;

        public override uint Width => width;
        public override uint Height => height;
        public override bool HasMipMaps => levels > 1;
        public override bool IsInverted => false;
        public override bool HasAlpha => format == Noesis.TextureFormat.RGBA8;
    }

    /// <summary>A texture that belongs to the game. Without a valid RID it is transparent.</summary>
    internal sealed class GameTexture(Rid rid, Vector2I size, uint levels, ImageFlags conversion) : DeviceTexture(rid, (uint) size.X, (uint) size.Y, levels, Noesis.TextureFormat.RGBA8)
    {
        /// <summary>What the shader has to do with the colours.</summary>
        public readonly ImageFlags Conversion = conversion;

        /// <summary>Goes up when the game changes the content.</summary>
        public int Version;

        /// <summary>The last frame in which the player saw it.</summary>
        public ulong VisibleFrame;
    }

    private sealed class DeviceRenderTarget(DeviceTexture color, StencilBuffer stencil, Surface surface) : Noesis.RenderTarget
    {
        public readonly DeviceTexture Color = color;
        public readonly StencilBuffer Stencil = stencil;
        public readonly Surface Surface = surface;

        public override Noesis.Texture Texture => Color;
    }

    /// <summary>Memory that Noesis writes to. It keeps its address, and everything in it stays until the next Clear().</summary>
    private sealed class Stream(int capacity)
    {
        public byte[] Data { get; private set; } = Allocate(capacity);

        public int Length { get; private set; }

        /// <summary>Appends space that starts at a multiple of 4 bytes, and returns where it starts.</summary>
        public int Reserve(int bytes)
        {
            int start = Length;
            int end = start + ((bytes + 3) & ~3);
            if (end > Data.Length)
            {
                byte[] larger = Allocate(Math.Max(end, Data.Length * 2));
                Buffer.BlockCopy(Data, 0, larger, 0, start);
                Data = larger;
            }

            Length = end;
            return start;
        }

        public IntPtr GetAddress(int position) => Marshal.UnsafeAddrOfPinnedArrayElement(Data, position);

        public ReadOnlySpan<byte> Content => Data.AsSpan(0, Length);

        public void Clear() => Length = 0;

        private static byte[] Allocate(int size) => GC.AllocateUninitializedArray<byte>(size, pinned: true);
    }

    /// <summary>A pair of GPU buffers with the vertices and indices of one submission.</summary>
    private sealed class Geometry
    {
        public Rid Vertices;
        public Rid Indices;
        public int VertexCapacity;
        public int IndexCapacity;
        public Rid UniformSet;
    }

    private struct Pass
    {
        public Surface Surface;
        public bool Clear;
        public int FirstDraw;
    }

    private struct Draw
    {
        public Rid Pipeline;
        public Rid PaintSet;
        public Rid ImageSet;
        public Rid BlurredSet;
        public Rect2I Scissor;
        public int VertexCount;
        public int Constants;
    }

    private readonly record struct PipelineKey(int Shader, Noesis.BlendMode Blend, bool WriteColor, Noesis.StencilMode Stencil, int StencilRef, bool Wireframe, long FramebufferFormat);

    private const int TextureUpdateShader = -1; // in PipelineKey, next to the values of Noesis.Shader.Enum
    private const uint GeometrySet = 0;
    private const uint PaintSet = 1;
    private const uint ImageSet = 2;
    private const uint BlurredSet = 3;
    private const int MinBufferSize = 64 * 1024;
    private const int MaxPendingUpdates = 16 * 1024 * 1024;

    private static readonly Color[] Transparent = [new(0f, 0f, 0f, 0f)];

    private static GodotRenderDevice _shared;
    private static string _failure; // why it could not be created

    private readonly RenderingDevice _device;
    private readonly Rid _shader;
    private readonly Rid _blankTexture;
    private readonly Rid[] _blankSets = new Rid[4];
    private readonly RenderingDevice.DataFormat _stencilFormat;

    // With Metal, only GPUs since the A14 and M1 have samplers with a transparent border. On the others Godot uses the color at the edge instead,
    // and there is no way to ask. So the shader draws the border on all of them.
    private readonly bool _samplersHaveBorders = RenderingServer.GetCurrentRenderingDriverName() != "metal";

    private readonly Dictionary<PipelineKey, Rid> _pipelines = new();
    private readonly Dictionary<int, Rid> _samplers = new();

    // Everything below is alive until Noesis releases it, or the view closes.
    private readonly List<DeviceTexture> _textures = [];
    private readonly List<DeviceRenderTarget> _renderTargets = [];
    private readonly List<ViewTarget> _viewTargets = [];

    private readonly Stream _vertices = new(1024 * 1024);
    private readonly Stream _indices = new(256 * 1024);
    private readonly Stream _constants = new(256 * NoesisShaderSource.PushConstantSize);
    private readonly List<Pass> _passes = [];
    private readonly List<Draw> _draws = [];
    private readonly List<Geometry> _geometry = [];
    private int _usedGeometry;
    private int _geometryFrame = -1;

    private ViewTarget _viewTarget;
    private Surface _surface; // what DrawBatch draws into
    private Rect2I _tile;
    private int _mappedVertices;
    private int _mappedIndices;
    private bool _reportedCustomShader;

    /// <summary>Whether Godot has a RenderingDevice that this thread may use.</summary>
    public static NoesisBackendProbe Probe()
    {
        if (RenderingServer.GetRenderingDevice() == null)
        {
            return NoesisBackendProbe.Unsupported("Only the Forward+ and Mobile renderers have a RenderingDevice.");
        }

        if (_failure != null)
        {
            return NoesisBackendProbe.Unsupported(_failure);
        }

        // Noesis 4 has one field less in DeviceCaps. The .NET part of the package 4.0.1 still has it, so Noesis would read the flags from the
        // wrong place and draw outside of the view.
        if (Noesis.GUI.GetBuildVersion().StartsWith("4.0.", StringComparison.Ordinal) && Marshal.SizeOf<Noesis.DeviceCaps>() > 4)
        {
            return NoesisBackendProbe.Unsupported("Noesis.GUI 4.0.1 has a bug. Update the package to 4.0.1.18263.");
        }

        return RenderingServer.IsOnRenderThread()
            ? NoesisBackendProbe.Supported()
            : NoesisBackendProbe.Unsupported("Godot renders on a separate thread ('rendering/driver/threads/thread_model').");
    }

    /// <summary>All views share one device, so they share its shader, pipelines and buffers. It lives until the game quits.</summary>
    public static GodotRenderDevice GetShared()
    {
        try
        {
            return _shared ??= new GodotRenderDevice(RenderingServer.GetRenderingDevice());
        }
        catch (Exception exception)
        {
            _failure = exception.Message; // it would fail for the next view too
            throw;
        }
    }

    private GodotRenderDevice(RenderingDevice device)
    {
        _device = device;
        _shader = CompileShader();

        const RenderingDevice.TextureUsageBits stencilUsage = RenderingDevice.TextureUsageBits.DepthStencilAttachmentBit;
        _stencilFormat = _device.TextureIsFormatSupportedForUsage(RenderingDevice.DataFormat.D24UnormS8Uint, stencilUsage)
            ? RenderingDevice.DataFormat.D24UnormS8Uint
            : RenderingDevice.DataFormat.D32SfloatS8Uint;

        _blankTexture = CreateDeviceTexture("Blank", 1, 1, 1, RenderingDevice.DataFormat.R8G8B8A8Unorm, RenderingDevice.TextureUsageBits.SamplingBit, new byte[4]);
        for (uint set = PaintSet; set <= BlurredSet; set++)
        {
            _blankSets[set] = CreateTextureSet(set, GetSampler(default), _blankTexture);
        }

        if (Engine.GetMainLoop() is SceneTree tree)
        {
            // The last moment to free GPU resources before Godot closes the device and reports the rest as leaks.
            tree.Root.TreeExiting += Close;
        }
    }

    #region Views

    public ViewTarget CreateViewTarget(int width, int height)
    {
        var target = new ViewTarget();
        ResizeViewTarget(target, width, height);
        _viewTargets.Add(target);
        return target;
    }

    public void ResizeViewTarget(ViewTarget target, int width, int height)
    {
        Rid color = CreateColorTexture("View", (uint) width, (uint) height);
        Rid stencil = CreateStencilTexture("View", (uint) width, (uint) height);
        Surface surface = CreateSurface(width, height, color, stencil);
        Rid previousColor = target.Color;
        Rid previousStencil = target.Stencil;

        target.Texture.TextureRdRid = color; // before the previous texture goes away
        target.Color = color;
        target.Stencil = stencil;
        target.Surface = surface;
        Free(previousColor);
        Free(previousStencil);
    }

    public void FreeViewTarget(ViewTarget target)
    {
        if (!_viewTargets.Remove(target))
        {
            return; // the game is quitting and Close() was first
        }

        target.Texture.TextureRdRid = default; // before the texture below it goes away
        target.Texture.Dispose();
        target.Surface = null;
        Free(target.Color);
        Free(target.Stencil);
        FreeUnusedTextures(); // the renderer of this view has just released its textures
    }

    /// <summary>Call before RenderOffscreen() and Render() of a renderer.</summary>
    public void BeginFrame(ViewTarget target)
    {
        FreeUnusedTextures();
        _viewTarget = target;
        _viewTarget.GameTextures.Clear();
    }

    /// <summary>Call after Render() of a renderer.</summary>
    public void EndFrame()
    {
        _viewTarget = null;
        _surface = null;
        Submit();
    }

    private void Close()
    {
        _shared = null;
        while (_viewTargets.Count > 0)
        {
            FreeViewTarget(_viewTargets[^1]);
        }

        foreach (DeviceRenderTarget target in _renderTargets)
        {
            Free(target.Color.Rid);
            Release(target.Stencil);
        }

        foreach (DeviceTexture texture in _textures)
        {
            FreeTexture(texture);
        }

        foreach (Geometry geometry in _geometry)
        {
            Free(geometry.Vertices);
            Free(geometry.Indices);
        }

        _renderTargets.Clear();
        _textures.Clear();
        _geometry.Clear();
        Free(_blankTexture);
        foreach (Rid sampler in _samplers.Values)
        {
            Free(sampler);
        }

        Free(_shader); // and with it the pipelines
    }

    #endregion

    #region Textures of the game

    /// <summary>Nothing is copied. Noesis draws with Godot's device, so it can use Godot's texture.</summary>
    public Noesis.Texture Import(GodotPicture picture, Noesis.Texture previous)
    {
        Rid rid = picture.Rid.IsValid ? RenderingServer.TextureGetRdTexture(picture.Rid) : default;
        ImageFlags conversion = (picture.IsViewport ? ImageFlags.None : ImageFlags.StraightAlpha) | (picture.IsLinear ? ImageFlags.Linear : ImageFlags.None);
        if (previous is GameTexture same && same.Rid == rid && same.Conversion == conversion && same.Width == picture.Size.X && same.Height == picture.Size.Y)
        {
            same.Version++;
            return same;
        }

        uint levels = 1;
        if (rid.IsValid)
        {
            using RDTextureFormat format = _device.TextureGetFormat(rid);
            levels = format.Mipmaps;
        }

        var texture = new GameTexture(rid, picture.Size, levels, conversion);
        _textures.Add(texture);
        return texture;
    }

    public void Release(Noesis.Texture texture)
    {
        // FreeUnusedTextures() finds it when Noesis does not need it any more.
    }

    public bool IsVisible(Noesis.Texture texture) => texture is GameTexture game && game.VisibleFrame == Engine.GetProcessFrames();

    #endregion

    #region Noesis: resources

    public override Noesis.DeviceCaps Caps => new()
    {
        LinearRendering = false,
        SubpixelRendering = false,
        DepthRangeZeroToOne = true,
        ClipSpaceYInverted = true,
    };

    public override Noesis.Texture CreateTexture(string label, uint width, uint height, uint numLevels, Noesis.TextureFormat format, IntPtr data)
    {
        RenderingDevice.DataFormat dataFormat = format == Noesis.TextureFormat.R8 ? RenderingDevice.DataFormat.R8Unorm : RenderingDevice.DataFormat.R8G8B8A8Unorm;
        bool isUpdated = data == IntPtr.Zero;
        RenderingDevice.TextureUsageBits usage = RenderingDevice.TextureUsageBits.SamplingBit;
        if (isUpdated)
        {
            usage |= RenderingDevice.TextureUsageBits.ColorAttachmentBit;
        }

        byte[] pixels = isUpdated ? null : ReadMipmaps(data, width, height, numLevels, format == Noesis.TextureFormat.R8 ? 1 : 4);
        bool ignoreAlpha = format == Noesis.TextureFormat.RGBX8;
        Rid rid = CreateDeviceTexture(label, width, height, numLevels, dataFormat, usage, pixels, ignoreAlpha);
        var texture = new DeviceTexture(rid, width, height, numLevels, format);
        if (isUpdated)
        {
            texture.Surfaces = new Surface[numLevels];
        }

        _textures.Add(texture);
        return texture;
    }

    /// <summary>Copies pixels with a draw call, because Godot can only upload whole textures. Several updates share one pass and one upload.</summary>
    public override void UpdateTexture(Noesis.Texture texture, uint level, uint x, uint y, uint width, uint height, IntPtr data)
    {
        var target = (DeviceTexture) texture;
        Surface surface = GetSurface(target, level);
        int size = (int) (width * height) * (target.HasOneChannel ? 1 : 4);
        int position = _vertices.Reserve(size);
        Marshal.Copy(data, _vertices.Data, position, size);

        if (_passes.Count == 0 || _passes[^1].Surface != surface)
        {
            BeginPass(surface, surface.IsNew);
            surface.IsNew = false;
        }

        Rid pipeline = GetPipeline(new PipelineKey(TextureUpdateShader, Noesis.BlendMode.Src, true, Noesis.StencilMode.Disabled, 0, false, surface.Format));
        Span<byte> constants = AddDraw(pipeline, _blankSets[PaintSet], _blankSets[ImageSet], _blankSets[BlurredSet], new Rect2I((int) x, (int) y, (int) width, (int) height), 3);
        Span<float> parameters = MemoryMarshal.Cast<byte, float>(constants.Slice(NoesisShaderSource.ParametersOffset, NoesisShaderSource.ParametersSize));
        parameters[0] = x;
        parameters[1] = y;
        parameters[2] = width;
        parameters[3] = target.HasOneChannel ? 1f : 4f;
        WriteUInt(constants, NoesisShaderSource.FirstVertexOffset, position / 4);

        if (_surface == null && _vertices.Length > MaxPendingUpdates)
        {
            // For example, a video that plays while its view is not drawn.
            Submit();
            _usedGeometry--; // the next submission uses the same buffers: in a minimized window no new frame begins, and they would pile up
        }
    }

    public override Noesis.RenderTarget CreateRenderTarget(string label, uint width, uint height, uint sampleCount, bool needsStencil)
    {
        StencilBuffer stencil = needsStencil ? new StencilBuffer(CreateStencilTexture(label, width, height)) : null;
        return CreateRenderTarget(label, width, height, stencil);
    }

    public override Noesis.RenderTarget CloneRenderTarget(string label, Noesis.RenderTarget surface)
    {
        var original = (DeviceRenderTarget) surface;
        return CreateRenderTarget(label, original.Color.Width, original.Color.Height, original.Stencil);
    }

    private DeviceRenderTarget CreateRenderTarget(string label, uint width, uint height, StencilBuffer stencil)
    {
        var color = new DeviceTexture(CreateColorTexture(label, width, height), width, height, 1, Noesis.TextureFormat.RGBA8);
        Surface surface = stencil == null
            ? CreateSurface((int) width, (int) height, color.Rid)
            : CreateSurface((int) width, (int) height, color.Rid, stencil.Rid);
        if (stencil != null)
        {
            stencil.Users++;
        }

        var target = new DeviceRenderTarget(color, stencil, surface);
        _renderTargets.Add(target);
        return target;
    }

    /// <summary>Frees what Noesis has released since the last call.</summary>
    private void FreeUnusedTextures()
    {
        for (int index = _renderTargets.Count - 1; index >= 0; index--)
        {
            DeviceRenderTarget target = _renderTargets[index];
            if (IsReleased(target))
            {
                _renderTargets.RemoveAt(index);
                _textures.Add(target.Color); // Noesis may still use the texture alone
                Release(target.Stencil);
                target.Dispose();
            }
        }

        for (int index = _textures.Count - 1; index >= 0; index--)
        {
            DeviceTexture texture = _textures[index];
            if (IsReleased(texture))
            {
                _textures.RemoveAt(index);
                FreeTexture(texture);
                texture.Dispose();
            }
        }
    }

    private void FreeTexture(DeviceTexture texture)
    {
        if (texture is not GameTexture)
        {
            Free(texture.Rid);
            return;
        }

        // The game may still use the texture. If it does not, Godot has freed these together with it.
        foreach ((_, Rid set) in texture.UniformSets)
        {
            if (_device.UniformSetIsValid(set))
            {
                _device.FreeRid(set);
            }
        }
    }

    /// <summary>The .NET object itself holds the last reference.</summary>
    private static bool IsReleased(Noesis.BaseComponent component) => Noesis.BaseComponent.GetNumReferences(Noesis.BaseComponent.getCPtr(component).Handle) <= 1;

    private void Release(StencilBuffer stencil)
    {
        if (stencil != null && --stencil.Users == 0)
        {
            Free(stencil.Rid);
        }
    }

    #endregion

    #region Noesis: drawing

    public override void BeginOffscreenRender()
    {
    }

    public override void EndOffscreenRender() => _surface = null;

    public override void BeginOnscreenRender() => BeginSurface(_viewTarget.Surface, clear: true);

    public override void EndOnscreenRender() => _surface = null;

    public override void SetRenderTarget(Noesis.RenderTarget surface) => BeginSurface(((DeviceRenderTarget) surface).Surface, clear: false);

    public override void BeginTile(Noesis.RenderTarget surface, Noesis.Tile tile)
    {
        // Noesis counts rows from the bottom.
        int top = _surface.Area.Size.Y - (int) (tile.Y + tile.Height);
        _tile = new Rect2I((int) tile.X, top, (int) tile.Width, (int) tile.Height);
    }

    public override void EndTile(Noesis.RenderTarget surface) => _tile = _surface.Area;

    public override void ResolveRenderTarget(Noesis.RenderTarget surface, Noesis.Tile[] tiles)
    {
        // Nothing to do without multisampling. Noesis smooths the edges itself.
    }

    public override IntPtr MapVertices(uint bytes)
    {
        _mappedVertices = _vertices.Reserve((int) bytes);
        return _vertices.GetAddress(_mappedVertices);
    }

    public override void UnmapVertices()
    {
    }

    public override IntPtr MapIndices(uint bytes)
    {
        _mappedIndices = _indices.Reserve((int) bytes);
        return _indices.GetAddress(_mappedIndices);
    }

    public override void UnmapIndices()
    {
    }

    public override void DrawBatch(ref Noesis.Batch batch)
    {
        var shader = (Noesis.Shader.Enum) batch.Shader.Index;
        if (shader == Noesis.Shader.Enum.Custom_Effect || batch.PixelShader != IntPtr.Zero)
        {
            ReportCustomShader();
            return;
        }

        if (_passes[^1].Surface != _surface)
        {
            BeginPass(_surface, clear: false); // continue after a texture update
        }

        Rid pipeline = GetPipeline(CreateKey(shader, batch.RenderState, batch.StencilRef, _surface.Format));
        Noesis.Texture ramps = batch.Ramps;
        Noesis.Texture glyphs = batch.Glyphs;
        Noesis.Texture pattern = ramps == null ? batch.Pattern : null;
        ImageFlags flags = pattern is GameTexture game ? game.Conversion : ImageFlags.None;
        // A sampler would blend the border with colours that are not converted yet.
        bool addBorder = (!_samplersHaveBorders || flags != ImageFlags.None) && NeedsBorder(shader, pattern, batch.PatternSampler);
        Rid paint = ramps != null ? GetTextureSet(PaintSet, ramps, batch.RampsSampler) : GetTextureSet(PaintSet, pattern, batch.PatternSampler, addBorder);
        Rid image = glyphs != null ? GetTextureSet(ImageSet, glyphs, batch.GlyphsSampler) : GetTextureSet(ImageSet, batch.Image, batch.ImageSampler);
        Rid blurred = GetTextureSet(BlurredSet, batch.Shadow, batch.ShadowSampler);
        Span<byte> constants = AddDraw(pipeline, paint, image, blurred, _tile, (int) batch.NumIndices);
        CopyUniform(batch.VertexUniform0, constants.Slice(NoesisShaderSource.ProjectionOffset, NoesisShaderSource.ParametersOffset));
        // Effects use the second buffer, everything else the first.
        Noesis.UniformData parameters = batch.PixelUniform1.NumWords > 0 ? batch.PixelUniform1 : batch.PixelUniform0;
        CopyUniform(parameters, constants.Slice(NoesisShaderSource.ParametersOffset, NoesisShaderSource.ParametersSize));
        WriteUInt(constants, NoesisShaderSource.FirstVertexOffset, (_mappedVertices + (int) batch.VertexOffset) / 4);
        WriteUInt(constants, NoesisShaderSource.FirstIndexOffset, _mappedIndices / 2 + (int) batch.StartIndex);
        if (addBorder)
        {
            int levels = batch.PatternSampler.MipFilter == Noesis.MipFilter.Disabled ? 1 : ((DeviceTexture) pattern).Levels;
            WriteUInt(constants, NoesisShaderSource.BorderLevelsOffset, levels);
            flags |= pattern.HasAlpha ? ImageFlags.None : ImageFlags.OpaqueBorder;
        }

        WriteUInt(constants, NoesisShaderSource.ImageFlagsOffset, (int) flags);
    }

    /// <summary>Whether the edges of a brush's image blend with a transparent border. Without filtering, they do not.</summary>
    private static bool NeedsBorder(Noesis.Shader.Enum shader, Noesis.Texture texture, Noesis.SamplerState sampler) =>
        texture is DeviceTexture && shader is not (Noesis.Shader.Enum.Downsample or Noesis.Shader.Enum.Upsample)
        && sampler is { WrapMode: Noesis.WrapMode.ClampToZero, MinMagFilter: Noesis.MinMagFilter.Linear };

    private void BeginSurface(Surface surface, bool clear)
    {
        _surface = surface;
        _tile = surface.Area;
        BeginPass(surface, clear);
    }

    private void BeginPass(Surface surface, bool clear) => _passes.Add(new Pass { Surface = surface, Clear = clear, FirstDraw = _draws.Count });

    /// <summary>Records a draw call and returns its push constants, all zero.</summary>
    private Span<byte> AddDraw(Rid pipeline, Rid paintSet, Rid imageSet, Rid blurredSet, Rect2I scissor, int vertexCount)
    {
        int constants = _constants.Reserve(NoesisShaderSource.PushConstantSize);
        _draws.Add(new Draw
        {
            Pipeline = pipeline,
            PaintSet = paintSet,
            ImageSet = imageSet,
            BlurredSet = blurredSet,
            Scissor = scissor,
            VertexCount = vertexCount,
            Constants = constants,
        });
        Span<byte> data = _constants.Data.AsSpan(constants, NoesisShaderSource.PushConstantSize);
        data.Clear();
        return data;
    }

    private void ReportCustomShader()
    {
        if (!_reportedCustomShader)
        {
            _reportedCustomShader = true;
            GD.PushError("[NoesisGUI] Custom pixel shaders (ShaderEffect, BrushShader) are not supported. The elements that use them are not drawn.");
        }
    }

    private static void CopyUniform(Noesis.UniformData uniform, Span<byte> destination)
    {
        for (var index = 0; index < uniform.NumWords; index++)
        {
            WriteUInt(destination, index * 4, Marshal.ReadInt32(uniform.Values, index * 4));
        }
    }

    private static void WriteUInt(Span<byte> destination, int offset, int value) => MemoryMarshal.Write(destination.Slice(offset, 4), value);

    #endregion

    #region Submission

    /// <summary>Hands everything recorded so far to Godot.</summary>
    private void Submit()
    {
        if (_passes.Count == 0)
        {
            return;
        }

        try
        {
            Rid geometry = UploadGeometry();
            for (var index = 0; index < _passes.Count; index++)
            {
                int endDraw = index + 1 < _passes.Count ? _passes[index + 1].FirstDraw : _draws.Count;
                Submit(_passes[index], endDraw, geometry);
            }
        }
        finally
        {
            _passes.Clear();
            _draws.Clear();
            _vertices.Clear();
            _indices.Clear();
            _constants.Clear();
        }
    }

    private void Submit(Pass pass, int endDraw, Rid geometry)
    {
        RenderingDevice.DrawFlags flags = pass.Clear ? RenderingDevice.DrawFlags.ClearAll : RenderingDevice.DrawFlags.DefaultAll;
        long list = _device.DrawListBegin(pass.Surface.Framebuffer, flags, Transparent);
        if (pass.FirstDraw < endDraw) // a UI that shows nothing has no geometry
        {
            _device.DrawListBindUniformSet(list, geometry, GeometrySet);
        }

        var current = new Draw { Scissor = pass.Surface.Area };
        foreach (ref Draw draw in CollectionsMarshal.AsSpan(_draws)[pass.FirstDraw..endDraw])
        {
            if (draw.Pipeline != current.Pipeline)
            {
                _device.DrawListBindRenderPipeline(list, draw.Pipeline);
            }

            BindIfChanged(list, PaintSet, current.PaintSet, draw.PaintSet);
            BindIfChanged(list, ImageSet, current.ImageSet, draw.ImageSet);
            BindIfChanged(list, BlurredSet, current.BlurredSet, draw.BlurredSet);
            if (draw.Scissor != current.Scissor)
            {
                _device.DrawListEnableScissor(list, draw.Scissor);
            }

            _device.DrawListSetPushConstant(list, _constants.Data.AsSpan(draw.Constants, NoesisShaderSource.PushConstantSize), NoesisShaderSource.PushConstantSize);
            _device.DrawListDraw(list, false, 1, (uint) draw.VertexCount);
            current = draw;
        }

        _device.DrawListEnd();
    }

    private void BindIfChanged(long list, uint index, Rid current, Rid set)
    {
        if (set != current)
        {
            _device.DrawListBindUniformSet(list, set, index);
        }
    }

    /// <summary>Uploads the vertices and indices and returns the uniform set for them.</summary>
    private Rid UploadGeometry()
    {
        // Each submission of a frame has its own buffers, so the GPU never has to wait before it overwrites one.
        int frame = Engine.GetFramesDrawn();
        if (frame != _geometryFrame)
        {
            _geometryFrame = frame;
            _usedGeometry = 0;
        }

        if (_usedGeometry == _geometry.Count)
        {
            _geometry.Add(new Geometry());
        }

        Geometry geometry = _geometry[_usedGeometry++];
        if (_vertices.Length > geometry.VertexCapacity || _indices.Length > geometry.IndexCapacity)
        {
            Free(geometry.Vertices);
            Free(geometry.Indices);
            geometry.VertexCapacity = GetBufferSize(_vertices.Length);
            geometry.IndexCapacity = GetBufferSize(_indices.Length);
            geometry.Vertices = _device.StorageBufferCreate((uint) geometry.VertexCapacity);
            geometry.Indices = _device.StorageBufferCreate((uint) geometry.IndexCapacity);
            geometry.UniformSet = CreateGeometrySet(geometry.Vertices, geometry.Indices);
        }

        Upload(geometry.Vertices, _vertices);
        Upload(geometry.Indices, _indices);
        return geometry.UniformSet;
    }

    private void Upload(Rid buffer, Stream stream)
    {
        if (stream.Length > 0)
        {
            _device.BufferUpdate(buffer, 0, (uint) stream.Length, stream.Content);
        }
    }

    private static int GetBufferSize(int required)
    {
        int size = MinBufferSize;
        while (size < required)
        {
            size *= 2;
        }

        return size;
    }

    #endregion

    #region Godot: resources

    private Rid CompileShader()
    {
        using var source = new RDShaderSource { SourceVertex = NoesisShaderSource.Vertex, SourceFragment = NoesisShaderSource.Fragment };
        using RDShaderSpirV spirV = _device.ShaderCompileSpirVFromSource(source);
        string errors = $"{spirV.CompileErrorVertex}{spirV.CompileErrorFragment}";
        Rid shader = errors.Length == 0 ? _device.ShaderCreateFromSpirV(spirV, "NoesisGUI") : default;
        return shader.IsValid ? shader : throw new InvalidOperationException($"The shader for Noesis does not compile. {errors}");
    }

    private Rid GetPipeline(PipelineKey key)
    {
        if (!_pipelines.TryGetValue(key, out Rid pipeline))
        {
            pipeline = CreatePipeline(key);
            _pipelines.Add(key, pipeline);
        }

        return pipeline;
    }

    /// <summary>Leaves out what makes no difference, so there are fewer pipelines.</summary>
    private static PipelineKey CreateKey(Noesis.Shader.Enum shader, Noesis.RenderState state, byte stencilRef, long framebufferFormat)
    {
        Noesis.StencilMode stencil = state.StencilMode switch
        {
            // There is no depth buffer to test against.
            Noesis.StencilMode.Disabled_ZTest => Noesis.StencilMode.Disabled,
            Noesis.StencilMode.Equal_Keep_ZTest => Noesis.StencilMode.Equal_Keep,
            _ => state.StencilMode,
        };
        bool usesStencilRef = stencil is not (Noesis.StencilMode.Disabled or Noesis.StencilMode.Clear);
        Noesis.BlendMode blend = state.ColorEnable ? state.BlendMode : Noesis.BlendMode.SrcOver; // see CreatePipeline()
        return new PipelineKey((int) shader, blend, state.ColorEnable, stencil, usesStencilRef ? stencilRef : 0, state.Wireframe, framebufferFormat);
    }

    private Rid CreatePipeline(PipelineKey key)
    {
        Shape shape = Shape.TextureUpdate;
        var paint = Paint.Color;
        var attributes = 0;
        var vertexSize = 0;
        if (key.Shader != TextureUpdateShader)
        {
            var shader = (Noesis.Shader.Enum) key.Shader;
            (shape, paint) = GetProgram(shader);
            Noesis.Shader.Vertex.Format.Enum format = Noesis.Shader.FormatForVertex(Noesis.Shader.VertexForShader(shader));
            attributes = Noesis.Shader.AttributesForFormat(format);
            vertexSize = Noesis.Shader.SizeForFormat(format);
            if (!key.WriteColor)
            {
                // Godot's Direct3D 12 driver (4.8) writes the color anyway. Blending transparent black over the picture does not change it.
                shape = Shape.Empty;
            }
        }

        using var rasterization = new RDPipelineRasterizationState { Wireframe = key.Wireframe };
        using var multisample = new RDPipelineMultisampleState();
        using RDPipelineDepthStencilState stencil = CreateStencilState(key.Stencil, key.StencilRef);
        using RDPipelineColorBlendStateAttachment attachment = CreateBlendState(key.Blend, key.WriteColor);
        using var blend = new RDPipelineColorBlendState { Attachments = [attachment] };
        using RDPipelineSpecializationConstant attributesConstant = CreateConstant(0, attributes);
        using RDPipelineSpecializationConstant vertexSizeConstant = CreateConstant(1, vertexSize / 4);
        using RDPipelineSpecializationConstant shapeConstant = CreateConstant(2, (int) shape);
        using RDPipelineSpecializationConstant paintConstant = CreateConstant(3, (int) paint);
        return _device.RenderPipelineCreate(_shader, key.FramebufferFormat, -1, RenderingDevice.RenderPrimitive.Triangles, rasterization, multisample, stencil, blend, 0, 0,
            [attributesConstant, vertexSizeConstant, shapeConstant, paintConstant]);
    }

    private static RDPipelineSpecializationConstant CreateConstant(uint id, int value) => new() { ConstantId = id, Value = value };

    private static (Shape Shape, Paint Paint) GetProgram(Noesis.Shader.Enum shader) => shader switch
    {
        Noesis.Shader.Enum.RGBA => (Shape.Debug, Paint.Color),
        Noesis.Shader.Enum.Mask or Noesis.Shader.Enum.Clear => (Shape.Empty, Paint.Color),
        >= Noesis.Shader.Enum.Path_Solid and <= Noesis.Shader.Enum.Path_Pattern_Mirror => (Shape.Path, GetPaint(shader, Noesis.Shader.Enum.Path_Solid)),
        >= Noesis.Shader.Enum.Path_AA_Solid and <= Noesis.Shader.Enum.Path_AA_Pattern_Mirror => (Shape.SmoothPath, GetPaint(shader, Noesis.Shader.Enum.Path_AA_Solid)),
        >= Noesis.Shader.Enum.SDF_Solid and <= Noesis.Shader.Enum.SDF_Pattern_Mirror => (Shape.Glyph, GetPaint(shader, Noesis.Shader.Enum.SDF_Solid)),
        >= Noesis.Shader.Enum.Opacity_Solid and <= Noesis.Shader.Enum.Opacity_Pattern_Mirror => (Shape.Image, GetPaint(shader, Noesis.Shader.Enum.Opacity_Solid)),
        Noesis.Shader.Enum.Downsample => (Shape.Downsample, Paint.Color),
        Noesis.Shader.Enum.Upsample => (Shape.Upsample, Paint.Color),
        Noesis.Shader.Enum.Shadow => (Shape.Shadow, Paint.Color),
        Noesis.Shader.Enum.Blur => (Shape.Blur, Paint.Color),
        _ => throw new ArgumentOutOfRangeException(nameof(shader), shader, "Unknown Noesis shader."),
    };

    private static Paint GetPaint(Noesis.Shader.Enum shader, Noesis.Shader.Enum first) => (Paint) (shader - first);

    private static RDPipelineColorBlendStateAttachment CreateBlendState(Noesis.BlendMode mode, bool writeColor)
    {
        // The result of the shader is the source and has premultiplied alpha.
        (RenderingDevice.BlendFactor source, RenderingDevice.BlendFactor destination) = mode switch
        {
            Noesis.BlendMode.SrcOver_Multiply => (RenderingDevice.BlendFactor.DstColor, RenderingDevice.BlendFactor.OneMinusSrcAlpha),
            Noesis.BlendMode.SrcOver_Screen => (RenderingDevice.BlendFactor.One, RenderingDevice.BlendFactor.OneMinusSrcColor),
            Noesis.BlendMode.SrcOver_Additive => (RenderingDevice.BlendFactor.One, RenderingDevice.BlendFactor.One),
            _ => (RenderingDevice.BlendFactor.One, RenderingDevice.BlendFactor.OneMinusSrcAlpha),
        };
        return new RDPipelineColorBlendStateAttachment
        {
            EnableBlend = mode != Noesis.BlendMode.Src,
            SrcColorBlendFactor = source,
            DstColorBlendFactor = destination,
            SrcAlphaBlendFactor = RenderingDevice.BlendFactor.One,
            DstAlphaBlendFactor = RenderingDevice.BlendFactor.OneMinusSrcAlpha,
            WriteR = writeColor,
            WriteG = writeColor,
            WriteB = writeColor,
            WriteA = writeColor,
        };
    }

    private static RDPipelineDepthStencilState CreateStencilState(Noesis.StencilMode mode, int reference)
    {
        RenderingDevice.StencilOperation operation = mode switch
        {
            Noesis.StencilMode.Equal_Incr => RenderingDevice.StencilOperation.IncrementAndClamp,
            Noesis.StencilMode.Equal_Decr => RenderingDevice.StencilOperation.DecrementAndClamp,
            Noesis.StencilMode.Clear => RenderingDevice.StencilOperation.Zero,
            _ => RenderingDevice.StencilOperation.Keep,
        };
        RenderingDevice.CompareOperator compare = mode == Noesis.StencilMode.Clear ? RenderingDevice.CompareOperator.Always : RenderingDevice.CompareOperator.Equal;
        return new RDPipelineDepthStencilState
        {
            EnableStencil = mode != Noesis.StencilMode.Disabled,
            FrontOpCompare = compare,
            FrontOpPass = operation,
            FrontOpFail = RenderingDevice.StencilOperation.Keep,
            FrontOpDepthFail = RenderingDevice.StencilOperation.Keep,
            FrontOpCompareMask = 0xFF,
            FrontOpWriteMask = 0xFF,
            FrontOpReference = (uint) reference,
            BackOpCompare = compare,
            BackOpPass = operation,
            BackOpFail = RenderingDevice.StencilOperation.Keep,
            BackOpDepthFail = RenderingDevice.StencilOperation.Keep,
            BackOpCompareMask = 0xFF,
            BackOpWriteMask = 0xFF,
            BackOpReference = (uint) reference,
        };
    }

    private Rid GetTextureSet(uint set, Noesis.Texture texture, Noesis.SamplerState sampler, bool clampToEdge = false)
    {
        if (texture is GameTexture gameTexture)
        {
            _viewTarget.GameTextures.TryAdd(gameTexture, gameTexture.Version);
            if (!_device.TextureIsValid(gameTexture.Rid))
            {
                return _blankSets[set]; // there is nothing to show yet, or the game has just freed it
            }
        }

        if (texture is not DeviceTexture { Rid.IsValid: true } deviceTexture)
        {
            return _blankSets[set]; // no texture, or creating it failed
        }

        int key = (int) set | GetSamplerKey(sampler, clampToEdge) << 2;
        foreach ((int existingKey, Rid existingSet) in deviceTexture.UniformSets)
        {
            if (existingKey == key)
            {
                return existingSet;
            }
        }

        Rid created = CreateTextureSet(set, GetSampler(sampler, clampToEdge), deviceTexture.Rid);
        deviceTexture.UniformSets.Add((key, created));
        return created;
    }

    private static int GetSamplerKey(Noesis.SamplerState state, bool clampToEdge) =>
        (int) state.WrapMode | (int) state.MinMagFilter << 3 | (int) state.MipFilter << 4 | (clampToEdge ? 1 << 6 : 0);

    private Rid GetSampler(Noesis.SamplerState state, bool clampToEdge = false)
    {
        int key = GetSamplerKey(state, clampToEdge);
        if (_samplers.TryGetValue(key, out Rid sampler))
        {
            return sampler;
        }

        (RenderingDevice.SamplerRepeatMode repeatU, RenderingDevice.SamplerRepeatMode repeatV) = (clampToEdge ? Noesis.WrapMode.ClampToEdge : state.WrapMode) switch
        {
            Noesis.WrapMode.ClampToZero => (RenderingDevice.SamplerRepeatMode.ClampToBorder, RenderingDevice.SamplerRepeatMode.ClampToBorder),
            Noesis.WrapMode.Repeat => (RenderingDevice.SamplerRepeatMode.Repeat, RenderingDevice.SamplerRepeatMode.Repeat),
            Noesis.WrapMode.MirrorU => (RenderingDevice.SamplerRepeatMode.MirroredRepeat, RenderingDevice.SamplerRepeatMode.Repeat),
            Noesis.WrapMode.MirrorV => (RenderingDevice.SamplerRepeatMode.Repeat, RenderingDevice.SamplerRepeatMode.MirroredRepeat),
            Noesis.WrapMode.Mirror => (RenderingDevice.SamplerRepeatMode.MirroredRepeat, RenderingDevice.SamplerRepeatMode.MirroredRepeat),
            _ => (RenderingDevice.SamplerRepeatMode.ClampToEdge, RenderingDevice.SamplerRepeatMode.ClampToEdge),
        };
        RenderingDevice.SamplerFilter filter = state.MinMagFilter == Noesis.MinMagFilter.Linear ? RenderingDevice.SamplerFilter.Linear : RenderingDevice.SamplerFilter.Nearest;
        using var description = new RDSamplerState
        {
            MagFilter = filter,
            MinFilter = filter,
            MipFilter = state.MipFilter == Noesis.MipFilter.Linear ? RenderingDevice.SamplerFilter.Linear : RenderingDevice.SamplerFilter.Nearest,
            RepeatU = repeatU,
            RepeatV = repeatV,
            BorderColor = RenderingDevice.SamplerBorderColor.FloatTransparentBlack,
        };
        if (state.MipFilter == Noesis.MipFilter.Disabled)
        {
            description.MaxLod = 0f;
        }

        sampler = _device.SamplerCreate(description);
        _samplers.Add(key, sampler);
        return sampler;
    }

    private Rid CreateTextureSet(uint set, Rid sampler, Rid texture)
    {
        using var uniform = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 0 };
        uniform.AddId(sampler);
        uniform.AddId(texture);
        return _device.UniformSetCreate([uniform], _shader, set);
    }

    private Rid CreateGeometrySet(Rid vertices, Rid indices)
    {
        using var vertexUniform = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 0 };
        using var indexUniform = new RDUniform { UniformType = RenderingDevice.UniformType.StorageBuffer, Binding = 1 };
        vertexUniform.AddId(vertices);
        indexUniform.AddId(indices);
        return _device.UniformSetCreate([vertexUniform, indexUniform], _shader, GeometrySet);
    }

    private Surface GetSurface(DeviceTexture texture, uint level)
    {
        if (texture.Surfaces[level] == null)
        {
            Rid attachment = texture.Rid;
            if (texture.HasMipMaps)
            {
                using var view = new RDTextureView();
                attachment = _device.TextureCreateSharedFromSlice(view, texture.Rid, 0, level);
            }

            texture.Surfaces[level] = CreateSurface(Math.Max((int) texture.Width >> (int) level, 1), Math.Max((int) texture.Height >> (int) level, 1), attachment);
            texture.Surfaces[level].IsNew = true;
        }

        return texture.Surfaces[level];
    }

    private Surface CreateSurface(int width, int height, params Rid[] attachments)
    {
        Rid framebuffer = _device.FramebufferCreate([.. attachments]);
        return framebuffer.IsValid
            ? new Surface(framebuffer, _device.FramebufferGetFormat(framebuffer), width, height)
            : throw new InvalidOperationException($"Godot could not create a {width}x{height} framebuffer.");
    }

    private Rid CreateColorTexture(string label, uint width, uint height)
    {
        // The same usage for views and render targets, because it is part of the framebuffer format and each format needs its own pipelines.
        // Godot copies from the texture for Texture2D.GetImage().
        const RenderingDevice.TextureUsageBits usage = RenderingDevice.TextureUsageBits.SamplingBit | RenderingDevice.TextureUsageBits.ColorAttachmentBit | RenderingDevice.TextureUsageBits.CanCopyFromBit;
        return CreateDeviceTexture(label, width, height, 1, RenderingDevice.DataFormat.R8G8B8A8Unorm, usage, null);
    }

    private Rid CreateStencilTexture(string label, uint width, uint height) =>
        CreateDeviceTexture($"{label} stencil", width, height, 1, _stencilFormat, RenderingDevice.TextureUsageBits.DepthStencilAttachmentBit, null);

    private Rid CreateDeviceTexture(string label, uint width, uint height, uint levels, RenderingDevice.DataFormat format, RenderingDevice.TextureUsageBits usage, byte[] pixels, bool ignoreAlpha = false)
    {
        using var description = new RDTextureFormat { Format = format, Width = width, Height = height, Mipmaps = levels, UsageBits = usage };
        if (format == RenderingDevice.DataFormat.R8G8B8A8Unorm)
        {
            // Godot reads a view as sRGB in 3D scenes and in viewports with HDR 2D.
            description.AddShareableFormat(RenderingDevice.DataFormat.R8G8B8A8Unorm);
            description.AddShareableFormat(RenderingDevice.DataFormat.R8G8B8A8Srgb);
        }

        using var view = new RDTextureView();
        if (ignoreAlpha)
        {
            view.SwizzleA = RenderingDevice.TextureSwizzle.One;
        }

        Rid texture = _device.TextureCreate(description, view, pixels == null ? null : [pixels]);
        if (texture.IsValid)
        {
            _device.SetResourceName(texture, $"NoesisGUI {label}"); // for GPU debuggers
        }

        return texture;
    }

    /// <summary>Copies all mipmap levels into one array, the way Godot wants them.</summary>
    private static byte[] ReadMipmaps(IntPtr levels, uint width, uint height, uint count, int bytesPerPixel)
    {
        var size = 0;
        for (var level = 0; level < count; level++)
        {
            size += GetLevelSize(level);
        }

        var pixels = new byte[size];
        var position = 0;
        for (var level = 0; level < count; level++)
        {
            Marshal.Copy(Marshal.ReadIntPtr(levels, level * IntPtr.Size), pixels, position, GetLevelSize(level));
            position += GetLevelSize(level);
        }

        return pixels;

        int GetLevelSize(int level) => Math.Max((int) width >> level, 1) * Math.Max((int) height >> level, 1) * bytesPerPixel;
    }

    /// <summary>Godot also frees what was made from it: framebuffers, uniform sets, pipelines.</summary>
    private void Free(Rid rid)
    {
        if (rid.IsValid)
        {
            _device.FreeRid(rid);
        }
    }

    #endregion
}
