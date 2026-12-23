using NoesisGodot;

namespace NoesisGodot.Tests;

public sealed class NoesisRenderBackendFactoryTests
{
    public static TheoryData<int, bool, bool, bool, NoesisRenderBackendKind[]> CandidateCases => new()
    {
        {
            (int) NoesisHostPlatform.Windows, true, true, false,
            [NoesisRenderBackendKind.Native, NoesisRenderBackendKind.WindowsOpenGlReadback]
        },
        {
            (int) NoesisHostPlatform.Windows, true, false, true,
            [NoesisRenderBackendKind.SharedOpenGl, NoesisRenderBackendKind.WindowsOpenGlReadback]
        },
        {
            (int) NoesisHostPlatform.Windows, true, true, true,
            [
                NoesisRenderBackendKind.Native,
                NoesisRenderBackendKind.SharedOpenGl,
                NoesisRenderBackendKind.WindowsOpenGlReadback,
            ]
        },
        {
            (int) NoesisHostPlatform.Windows, true, false, false,
            [NoesisRenderBackendKind.WindowsOpenGlReadback]
        },
        {
            (int) NoesisHostPlatform.Windows, false, true, true,
            [NoesisRenderBackendKind.WindowsOpenGlReadback]
        },
        {
            (int) NoesisHostPlatform.Linux, true, true, false,
            [NoesisRenderBackendKind.Native, NoesisRenderBackendKind.LinuxEglReadback]
        },
        {
            (int) NoesisHostPlatform.Linux, true, false, true,
            [NoesisRenderBackendKind.SharedOpenGl, NoesisRenderBackendKind.LinuxEglReadback]
        },
        {
            (int) NoesisHostPlatform.Linux, true, false, false,
            [NoesisRenderBackendKind.LinuxEglReadback]
        },
        {
            (int) NoesisHostPlatform.Linux, false, true, true,
            [NoesisRenderBackendKind.LinuxEglReadback]
        },
        {
            (int) NoesisHostPlatform.MacOs, true, true, false,
            [NoesisRenderBackendKind.Native]
        },
        {
            // There is nothing to fall back to, so the setting cannot be followed.
            (int) NoesisHostPlatform.MacOs, false, true, false,
            [NoesisRenderBackendKind.Native]
        },
        {
            (int) NoesisHostPlatform.MacOs, true, false, true,
            []
        },
        {
            (int) NoesisHostPlatform.Unsupported, true, true, false,
            [NoesisRenderBackendKind.Native]
        },
        {
            (int) NoesisHostPlatform.Unsupported, true, false, false,
            []
        },
    };

    [Theory]
    [MemberData(nameof(CandidateCases))]
    public void GetCandidateOrder_ReturnsDeterministicFallbackOrder(int platformValue, bool zeroCopyEnabled,
        bool nativeSupported, bool sharedOpenGlSupported, NoesisRenderBackendKind[] expected)
    {
        IReadOnlyList<NoesisRenderBackendKind> actual = NoesisRenderBackendFactory.GetCandidateOrder(
            (NoesisHostPlatform) platformValue, zeroCopyEnabled, nativeSupported, sharedOpenGlSupported);

        Assert.Equal(expected, actual);
    }
}
