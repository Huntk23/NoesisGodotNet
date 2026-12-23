using System;
using Godot;
using static NoesisGodot.GLFunctions;

namespace NoesisGodot;

/// <summary>
/// Zero-copy backend for Godot's Forward+/Mobile (Vulkan) renderers on Windows.
///
/// Pipeline:
///  1. A VkImage with exportable memory is allocated on GODOT'S Vulkan device (VulkanInterop, handles via RenderingDevice.GetDriverResource).
///  2. A private WGL context imports that memory (GL_EXT_memory_object_win32) into a GL texture — same GPU allocation, no copies.
///  3. Noesis renders into it via FBO; glFinish makes the results visible to Vulkan (conservative sync; exported semaphores are a future refinement).
///  4. Godot samples the VkImage through TextureCreateFromExtension + Texture2DRD.
///
/// Requires Godot's Vulkan device to expose VK_KHR_external_memory_win32 and the GL driver to expose GL_EXT_memory_object_win32; init throws otherwise
/// and the factory falls back to readback.
/// </summary>
internal sealed class VkSharedGLBackend : GLBackend
{
    private RenderingDevice _rd;
    private IntPtr _vkDevice;
    private IntPtr _vkPhysicalDevice;
    private VulkanInterop.ExportedImage _exported;
    private Rid _godotTextureRid;
    private Texture2Drd _texture;
    private uint _glMemoryObject;
    private uint _glTexture;

    // Entry points of GL_EXT_memory_object(_win32)
    private GenProc _glCreateMemoryObjectsEXT;
    private DeleteProc _glDeleteMemoryObjectsEXT;
    private ImportMemoryWin32HandleProc _glImportMemoryWin32HandleEXT;
    private TexStorageMem2DProc _glTexStorageMem2DEXT;

    public override Texture2D Texture => _texture;

    private static bool? _deviceSupportsExport;
    private static string _deviceSupportReason = "";

    public static NoesisBackendProbe Probe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return NoesisBackendProbe.Unsupported("Win32 external-memory handles require Windows.");
        }

        RenderingDevice rd = RenderingServer.GetRenderingDevice();
        if (rd == null)
        {
            return NoesisBackendProbe.Unsupported("Godot is using the Compatibility renderer, so no RenderingDevice is available.");
        }

        // The driver resources below are Vulkan handles only on the Vulkan driver; new Windows projects default to Direct3D 12.
        string driver = RenderingServer.GetCurrentRenderingDriverName();
        if (driver != "vulkan")
        {
            return NoesisBackendProbe.Unsupported($"Godot is rendering with '{driver}', not Vulkan.");
        }

        // Probe the export extension BEFORE any GL/Noesis objects exist: a half-initialized attempt is wasted work and risks side effects
        // on the fallback backend created right after. Cached per process.
        if (_deviceSupportsExport == null)
        {
            try
            {
                IntPtr device = (IntPtr) (long) (ulong) rd.GetDriverResource(RenderingDevice.DriverResource.LogicalDevice, default, 0);
                _deviceSupportsExport = VulkanInterop.SupportsWin32HandleExport(device);
                if (_deviceSupportsExport == false)
                {
                    _deviceSupportReason = "Godot's Vulkan device does not expose VK_KHR_external_memory_win32.";
                }
            }
            catch (Exception exception)
            {
                _deviceSupportsExport = false;
                _deviceSupportReason = $"Vulkan capability probing failed: {exception.Message}";
            }
        }

        return _deviceSupportsExport == true ? NoesisBackendProbe.Supported() : NoesisBackendProbe.Unsupported(_deviceSupportReason);
    }

    protected override GLContext GetContext()
    {
        _rd = RenderingServer.GetRenderingDevice();
        if (_rd == null)
        {
            throw new InvalidOperationException("No RenderingDevice (Compatibility renderer).");
        }

        // If these enum members don't exist in your Godot version, the older
        // names are DriverResource.VulkanDevice / VulkanPhysicalDevice.
        _vkDevice = (IntPtr) (long) _rd.GetDriverResource(RenderingDevice.DriverResource.LogicalDevice, default, 0);
        _vkPhysicalDevice = (IntPtr) (long) _rd.GetDriverResource(RenderingDevice.DriverResource.PhysicalDevice, default, 0);
        if (_vkDevice == IntPtr.Zero || _vkPhysicalDevice == IntPtr.Zero)
        {
            throw new InvalidOperationException("Could not obtain Vulkan device handles from Godot.");
        }

        return WglContext.GetIsolated();
    }

    protected override uint CreateOutput(GLFunctions gl, int width, int height)
    {
        _glCreateMemoryObjectsEXT = gl.Load<GenProc>("glCreateMemoryObjectsEXT");
        _glDeleteMemoryObjectsEXT = gl.Load<DeleteProc>("glDeleteMemoryObjectsEXT");
        _glImportMemoryWin32HandleEXT = gl.Load<ImportMemoryWin32HandleProc>("glImportMemoryWin32HandleEXT");
        _glTexStorageMem2DEXT = gl.Load<TexStorageMem2DProc>("glTexStorageMem2DEXT");

        // 1. Vulkan image with exportable memory, on Godot's device.
        _exported = VulkanInterop.CreateExportedImage(_vkDevice, _vkPhysicalDevice, (uint) width, (uint) height);

        // 2. Import into GL as a texture backed by the same memory.
        _glMemoryObject = Gen(_glCreateMemoryObjectsEXT);
        _glImportMemoryWin32HandleEXT(_glMemoryObject, _exported.AllocationSize, GL_HANDLE_TYPE_OPAQUE_WIN32_EXT, _exported.Win32Handle);

        _glTexture = Gen(gl.GenTextures);
        gl.BindTexture(GL_TEXTURE_2D, _glTexture);
        gl.TexParameter(GL_TEXTURE_2D, GL_TEXTURE_TILING_EXT, (int) GL_OPTIMAL_TILING_EXT);
        _glTexStorageMem2DEXT(GL_TEXTURE_2D, 1, GL_RGBA8, width, height, _glMemoryObject, 0);

        // 3. Hand the VkImage to Godot as a sampleable texture.
        _godotTextureRid = _rd.TextureCreateFromExtension(RenderingDevice.TextureType.Type2D, RenderingDevice.DataFormat.R8G8B8A8Unorm, RenderingDevice.TextureSamples.Samples1,
            RenderingDevice.TextureUsageBits.SamplingBit | RenderingDevice.TextureUsageBits.CanCopyFromBit, _exported.Image, (ulong) width, (ulong) height, 1, 1);
        _texture = new Texture2Drd { TextureRdRid = _godotTextureRid };
        return _glTexture;
    }

    protected override void DestroyOutput(GLFunctions gl)
    {
        if (_godotTextureRid.IsValid)
        {
            _rd.FreeRid(_godotTextureRid);
            _godotTextureRid = default;
        }

        _texture = null;
        Delete(gl.DeleteTextures, ref _glTexture);
        Delete(_glDeleteMemoryObjectsEXT, ref _glMemoryObject);
        VulkanInterop.DestroyExportedImage(_vkDevice, in _exported);
        _exported = default;
    }

    // Conservative cross-API sync: the GL work must be complete before Godot's Vulkan queue samples the image this frame.
    protected override void FinishFrame(GLFunctions gl, GLRenderTarget target) => gl.Finish();

    private delegate void ImportMemoryWin32HandleProc(uint memory, ulong size, uint handleType, IntPtr handle);

    private delegate void TexStorageMem2DProc(uint target, int levels, uint internalFormat, int width, int height, uint memory, ulong offset);

    private const uint GL_TEXTURE_TILING_EXT = 0x9580;
    private const uint GL_OPTIMAL_TILING_EXT = 0x9584;
    private const uint GL_HANDLE_TYPE_OPAQUE_WIN32_EXT = 0x9587;
}
