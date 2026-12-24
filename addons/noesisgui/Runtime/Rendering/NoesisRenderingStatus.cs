#nullable disable
namespace NoesisGodot;

/// <summary>The render backend selected for a hosted Noesis view.</summary>
public enum NoesisRenderBackendKind
{
    /// <summary>The view does not draw: it has not started yet, or no backend works.</summary>
    None = 0,

    /// <summary>Draws with Godot's own graphics device: Vulkan, Direct3D 12 or Metal.</summary>
    Native,

    /// <summary>Draws in Godot's OpenGL context, straight into a texture that Godot shows.</summary>
    SharedOpenGl,

    /// <summary>Draws in an OpenGL context of its own on Windows. Each new frame is copied through the CPU.</summary>
    WindowsOpenGlReadback,

    /// <summary>Draws in an OpenGL context of its own on Linux. Each new frame is copied through the CPU.</summary>
    LinuxEglReadback,
}

/// <summary>How rendered pixels reach the Godot texture.</summary>
public enum NoesisRenderTransferMode
{
    /// <summary>The view does not draw.</summary>
    None = 0,

    /// <summary>Noesis draws straight into the texture that Godot shows.</summary>
    ZeroCopy,

    /// <summary>Each new frame is copied through the CPU.</summary>
    CpuReadback,
}

/// <summary>
/// Runtime information about the backend selected for a view. This is intended for diagnostics and support tooling;
/// games do not need to branch their UI behavior on it.
/// </summary>
public sealed class NoesisRenderingStatus
{
    internal static NoesisRenderingStatus NotInitialized { get; } = new(false, NoesisRenderBackendKind.None, NoesisRenderTransferMode.None, "Not initialized", "");

    /// <summary>Whether the view can draw.</summary>
    public bool IsReady { get; }

    /// <summary>Whether Noesis draws straight into the texture that Godot shows, without a copy through the CPU.</summary>
    public bool IsZeroCopy => TransferMode == NoesisRenderTransferMode.ZeroCopy;

    /// <summary>The selected backend.</summary>
    public NoesisRenderBackendKind Backend { get; }

    /// <summary>How the picture gets into the texture that Godot shows.</summary>
    public NoesisRenderTransferMode TransferMode { get; }

    /// <summary>The name of the backend for people, such as "Native Vulkan".</summary>
    public string BackendName { get; }

    /// <summary>Why this backend was selected, or why rendering is unavailable.</summary>
    public string Detail { get; }

    private NoesisRenderingStatus(bool isReady, NoesisRenderBackendKind backend, NoesisRenderTransferMode transferMode, string backendName, string detail)
    {
        IsReady = isReady;
        Backend = backend;
        TransferMode = transferMode;
        BackendName = backendName;
        Detail = detail ?? "";
    }

    /// <param name="driver">Godot's name of the graphics API that the native backend uses, such as "vulkan".</param>
    internal static NoesisRenderingStatus Ready(NoesisRenderBackendKind backend, string detail, string driver = "")
    {
        NoesisRenderTransferMode transferMode = IsZeroCopyBackend(backend) ? NoesisRenderTransferMode.ZeroCopy : NoesisRenderTransferMode.CpuReadback;

        return new NoesisRenderingStatus(true, backend, transferMode, GetBackendName(backend, driver), detail);
    }

    internal static NoesisRenderingStatus Unavailable(string detail) =>
        new(false, NoesisRenderBackendKind.None, NoesisRenderTransferMode.None, "Unavailable", detail);

    /// <summary>One line for a log, such as "Native Vulkan selected (zero-copy)", with the detail if there is one.</summary>
    public override string ToString()
    {
        if (!IsReady)
        {
            return string.IsNullOrWhiteSpace(Detail) ? BackendName : $"{BackendName}: {Detail}";
        }

        string transfer = TransferMode == NoesisRenderTransferMode.ZeroCopy ? "zero-copy" : "CPU readback";
        string summary = $"{BackendName} selected ({transfer})";
        return string.IsNullOrWhiteSpace(Detail) ? summary : $"{summary}. {Detail}";
    }

    internal static bool IsZeroCopyBackend(NoesisRenderBackendKind backend) => backend is NoesisRenderBackendKind.Native or NoesisRenderBackendKind.SharedOpenGl;

    internal static string GetBackendName(NoesisRenderBackendKind backend, string driver = "") => backend switch
    {
        NoesisRenderBackendKind.Native => $"Native {GetDriverName(driver)}",
        NoesisRenderBackendKind.SharedOpenGl => "Shared OpenGL",
        NoesisRenderBackendKind.WindowsOpenGlReadback => "Windows offscreen OpenGL",
        NoesisRenderBackendKind.LinuxEglReadback => "Linux EGL offscreen",
        _ => "Unavailable",
    };

    private static string GetDriverName(string driver) => driver switch
    {
        "vulkan" => "Vulkan",
        "d3d12" => "Direct3D 12",
        "metal" => "Metal",
        _ => "RenderingDevice",
    };
}
