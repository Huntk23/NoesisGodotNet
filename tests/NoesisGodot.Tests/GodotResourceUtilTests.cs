using NoesisGodot;

namespace NoesisGodot.Tests;

public sealed class GodotResourceUtilTests
{
    [Theory]
    [InlineData("res://examples/HelloNoesis/UI/MainMenu.xaml", "res://examples/HelloNoesis/UI/MainMenu.xaml")]
    [InlineData("Images\\logo.png", "Images/logo.png")]
    [InlineData("/Images/logo.png", "Images/logo.png")]
    [InlineData("https://example.test/UI/Main.xaml?theme=dark", "UI/Main.xaml")]
    [InlineData("https://example.test/Images/My Logo.png", "Images/My Logo.png")]
    public void GetRawPath_NormalizesSupportedUriForms(string value, string expected)
    {
        var uri = new Uri(value, UriKind.RelativeOrAbsolute);

        Assert.Equal(expected, GodotResourceUtil.GetRawPath(uri));
    }

    [Fact]
    public void GetRawPath_ReturnsEmptyStringForNullUri()
    {
        Assert.Equal(string.Empty, GodotResourceUtil.GetRawPath(null!));
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("\\UI\\Main.xaml", "UI/Main.xaml")]
    [InlineData("RES:////UI/Main.xaml", "res://UI/Main.xaml")]
    [InlineData("res:/UI/Main.xaml", "res://UI/Main.xaml")]
    [InlineData("res://", "res://")]
    [InlineData("res://MixedCase/Main.xaml", "res://MixedCase/Main.xaml")]
    [InlineData("/MyGame;component/Images/logo.png", "Images/logo.png")]
    [InlineData("res:///MyGame;component/Images/logo.png", "Images/logo.png")]
    public void NormalizePath_PreservesResourceIdentityWhileNormalizingSeparators(string? value, string expected)
    {
        Assert.Equal(expected, GodotResourceUtil.NormalizePath(value!));
    }

    [Theory]
    [InlineData("res://UI", "Main.xaml", "res://UI/Main.xaml")]
    [InlineData("res://UI/", "/Main.xaml", "res://UI/Main.xaml")]
    [InlineData("res://UI", "res://Shared/Main.xaml", "res://Shared/Main.xaml")]
    [InlineData("", "Main.xaml", "Main.xaml")]
    [InlineData("res://UI", "", "res://UI")]
    public void JoinPath_HandlesRootsAndAbsoluteOverrides(string root, string relative, string expected)
    {
        Assert.Equal(expected, GodotResourceUtil.JoinPath(root, relative));
    }

    [Theory]
    [InlineData("Main.xaml", "res://UI", "Main.xaml")]
    [InlineData("/Pages/Main.xaml", "res://UI", "Pages/Main.xaml")]
    [InlineData("res://UI/Main.xaml", "res://UI", "Main.xaml")]
    [InlineData("res://UI/Pages/Main.xaml", "res://UI/", "Pages/Main.xaml")]
    [InlineData("res://UI/Main.xaml", "res://", "UI/Main.xaml")]
    [InlineData("res://Shared/Main.xaml", "res://UI", "res:///Shared/Main.xaml")]
    [InlineData("res://Main.xaml", "res://UI", "res:///Main.xaml")]
    public void ToNoesisPath_IsRelativeInTheResourceRoot(string xaml, string root, string expected)
    {
        Assert.Equal(expected, GodotResourceUtil.ToNoesisPath(xaml, root));
    }

    [Theory]
    [InlineData("res://ui/Main.xaml", "res://UI/Main.xaml")]
    [InlineData("res://hud.xaml", "res://Hud.xaml")]
    [InlineData("res://art/Logo.png", "res://art/Logo.png")]
    [InlineData("res://missing/Main.xaml", "res://missing/Main.xaml")]
    public void RestoreCase_UsesTheNameInTheProject(string path, string expected)
    {
        Assert.Equal(expected, GodotResourceUtil.RestoreCase(path, ["Art", "art", "UI", "Hud.xaml"]));
    }

    [Theory]
    [InlineData("res://UI/Main.xaml", true)]
    [InlineData("RES://UI/Main.xaml", true)]
    [InlineData("user://UI/Main.xaml", false)]
    [InlineData("UI/Main.xaml", false)]
    [InlineData(null, false)]
    public void IsResPath_IsCaseInsensitiveAndNullSafe(string? path, bool expected)
    {
        Assert.Equal(expected, GodotResourceUtil.IsResPath(path!));
    }

    [Theory]
    [InlineData("res://UI/Images/logo.png", "res://UI", true)]
    [InlineData("res://UI/logo.png", "res://UI/", true)]
    [InlineData("res://ui/logo.png", "res://UI", true)]
    [InlineData("res://Art/logo.png", "res://", true)]
    [InlineData("res://UIKit/logo.png", "res://UI", false)]
    [InlineData("res://Art/UI/logo.png", "res://UI", false)]
    public void IsInFolder_ComparesWholeFolderNames(string path, string folder, bool expected)
    {
        Assert.Equal(expected, GodotResourceUtil.IsInFolder(path, folder));
    }
}
