using System;
using System.Collections.Generic;
using Godot;

namespace NoesisGodot;

internal enum NoesisHostPlatform
{
    Unsupported = 0,
    Windows,
    Linux,
    MacOs,
}

internal readonly record struct NoesisBackendProbe(bool IsSupported, string Reason)
{
    public static NoesisBackendProbe Supported() => new(true, "");

    public static NoesisBackendProbe Unsupported(string reason) => new(false, reason);
}

internal sealed class NoesisRenderBackendResult
{
    public INoesisRenderBackend Backend { get; }

    public NoesisRenderingStatus Status { get; }

    public Exception Error { get; }

    public bool Succeeded => Backend != null;

    private NoesisRenderBackendResult(INoesisRenderBackend backend, NoesisRenderingStatus status, Exception error)
    {
        Backend = backend;
        Status = status;
        Error = error;
    }

    public static NoesisRenderBackendResult Success(INoesisRenderBackend backend, NoesisRenderingStatus status) =>
        new(backend, status, null);

    public static NoesisRenderBackendResult Failure(NoesisRenderingStatus status, Exception error) => new(null, status, error);
}

/// <summary>Owns backend capability probing, deterministic candidate ordering, initialization, and fallback.</summary>
internal static class NoesisRenderBackendFactory
{
    internal static IReadOnlyList<NoesisRenderBackendKind> GetCandidateOrder(NoesisHostPlatform platform, bool zeroCopyEnabled, bool nativeSupported, bool sharedOpenGlSupported)
    {
        var candidates = new List<NoesisRenderBackendKind>(3);

        // Without zero-copy, the native backend is still better than nothing on platforms that have no other one.
        bool hasReadback = platform is NoesisHostPlatform.Windows or NoesisHostPlatform.Linux;
        if (nativeSupported && (zeroCopyEnabled || !hasReadback))
        {
            candidates.Add(NoesisRenderBackendKind.Native);
        }

        if (platform == NoesisHostPlatform.Windows)
        {
            if (zeroCopyEnabled && sharedOpenGlSupported)
            {
                candidates.Add(NoesisRenderBackendKind.SharedOpenGl);
            }

            candidates.Add(NoesisRenderBackendKind.WindowsOpenGlReadback);
        }
        else if (platform == NoesisHostPlatform.Linux)
        {
            candidates.Add(NoesisRenderBackendKind.LinuxEglReadback);
        }

        return candidates;
    }

    public static NoesisRenderBackendResult Create(int width, int height, string ownerName, bool zeroCopyEnabled)
    {
        NoesisHostPlatform platform = DetectPlatform();
        NoesisBackendProbe native = GodotRenderDevice.Probe();
        NoesisBackendProbe sharedOpenGl = platform == NoesisHostPlatform.Windows && zeroCopyEnabled
            ? SharedGLBackend.Probe()
            : NoesisBackendProbe.Unsupported("Shared OpenGL was not probed.");

        IReadOnlyList<NoesisRenderBackendKind> candidates = GetCandidateOrder(platform, zeroCopyEnabled, native.IsSupported, sharedOpenGl.IsSupported);
        if (candidates.Count == 0)
        {
            string detail = $"This platform has no OpenGL fallback, and native rendering is unavailable: {native.Reason}";
            var status = NoesisRenderingStatus.Unavailable(detail);
            return NoesisRenderBackendResult.Failure(status, new PlatformNotSupportedException(detail));
        }

        string driver = RenderingServer.GetCurrentRenderingDriverName();
        var failures = new List<string>();
        Exception lastError = null;

        for (var index = 0; index < candidates.Count; index++)
        {
            NoesisRenderBackendKind kind = candidates[index];
            INoesisRenderBackend backend = CreateBackend(kind);
            try
            {
                backend.Init(width, height);
            }
            catch (Exception exception)
            {
                lastError = exception;
                failures.Add($"{NoesisRenderingStatus.GetBackendName(kind, driver)} initialization failed: {exception.Message}");
                TryDispose(backend, ownerName);

                if (index + 1 < candidates.Count)
                {
                    string nextName = NoesisRenderingStatus.GetBackendName(candidates[index + 1], driver);
                    GD.PushWarning($"[NoesisGUI] {ownerName}: {failures[^1]}; trying {nextName}.");
                }

                continue;
            }

            string detail = BuildSelectionDetail(platform, zeroCopyEnabled, native, sharedOpenGl, kind, failures);
            NoesisRenderingStatus status = NoesisRenderingStatus.Ready(kind, detail, driver);
            GD.Print($"[NoesisGUI] {ownerName}: {status}");
            return NoesisRenderBackendResult.Success(backend, status);
        }

        string failureDetail = $"No render backend could be initialized. {string.Join(" ", failures)}";
        var failureStatus = NoesisRenderingStatus.Unavailable(failureDetail);
        var error = new InvalidOperationException(failureDetail, lastError);
        return NoesisRenderBackendResult.Failure(failureStatus, error);
    }

    private static string BuildSelectionDetail(NoesisHostPlatform platform, bool zeroCopyEnabled, NoesisBackendProbe native, NoesisBackendProbe sharedOpenGl, NoesisRenderBackendKind selected, IReadOnlyCollection<string> failures)
    {
        var details = new List<string>(failures);
        if (!NoesisRenderingStatus.IsZeroCopyBackend(selected))
        {
            if (!zeroCopyEnabled)
            {
                details.Add("Zero-copy is disabled by 'noesis_gui/rendering/zero_copy'.");
            }
            else
            {
                if (!native.IsSupported)
                {
                    details.Add($"Native rendering unavailable: {native.Reason}");
                }

                if (platform == NoesisHostPlatform.Windows && !sharedOpenGl.IsSupported)
                {
                    details.Add($"Shared OpenGL unavailable: {sharedOpenGl.Reason}");
                }
            }
        }

        return string.Join(" ", details);
    }

    private static INoesisRenderBackend CreateBackend(NoesisRenderBackendKind kind) => kind switch
    {
        NoesisRenderBackendKind.Native => new RenderingDeviceBackend(),
        NoesisRenderBackendKind.SharedOpenGl => new SharedGLBackend(),
        NoesisRenderBackendKind.WindowsOpenGlReadback => new GLReadbackBackend(WglContext.GetIsolated),
        NoesisRenderBackendKind.LinuxEglReadback => new GLReadbackBackend(EglContext.Get),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown Noesis render backend."),
    };

    private static NoesisHostPlatform DetectPlatform()
    {
        if (OperatingSystem.IsWindows())
        {
            return NoesisHostPlatform.Windows;
        }

        if (OperatingSystem.IsLinux())
        {
            return NoesisHostPlatform.Linux;
        }

        if (OperatingSystem.IsMacOS())
        {
            return NoesisHostPlatform.MacOs;
        }

        return NoesisHostPlatform.Unsupported;
    }

    private static void TryDispose(INoesisRenderBackend backend, string ownerName)
    {
        try
        {
            backend.Dispose();
        }
        catch (Exception exception)
        {
            GD.PushWarning($"[NoesisGUI] {ownerName}: failed backend initialization cleanup: {exception.Message}");
        }
    }
}
