using NoesisGodot;

namespace NoesisGodot.Tests;

public sealed class XamlReferencesTests
{
    [Theory]
    [InlineData("<Image Source=\"Icon.png\" />", "res://Hud/Icon.png")]
    [InlineData("<Image Source=\"./My Icon.png\" />", "res://Hud/My Icon.png")]
    [InlineData("<Image Source=\"../Shared/Icon.png\" />", "res://Shared/Icon.png")]
    [InlineData("<Image Source=\"Icons\\Icon.png\" />", "res://Hud/Icons/Icon.png")]
    [InlineData("<Image Source=\"/Shared/Icon.png\" />", "res://Shared/Icon.png")]
    [InlineData("<Image Source=\"res://Shared/Icon.png\" />", "res://Shared/Icon.png")]
    [InlineData("<Image Source=\"{Binding Icon, FallbackValue='res://Shared/Icon.png'}\" />", "res://Shared/Icon.png")]
    [InlineData("<BitmapImage>Icon.png</BitmapImage>", "res://Hud/Icon.png")]
    [InlineData("<TextBlock FontFamily=\"Fonts/#My Font\" />", "res://Hud/Fonts/")]
    [InlineData("<TextBlock FontFamily=\"Arial, ../Shared/#My Font\" />", "res://Shared/")]
    [InlineData("<TextBlock FontFamily=\"#My Font\" />", "res://Hud/")]
    public void Find_ResolvesPathsLikeNoesis(string xaml, string expected)
    {
        Assert.Contains(expected, XamlReferences.Find(xaml, "res://Hud/Hud.xaml"));
    }

    [Theory]
    [InlineData("<Image Source=\"Icon.png\" />", "res://Icon.png")]
    [InlineData("<Image Source=\"../Icon.png\" />", "res://Icon.png")]
    public void Find_ResolvesPathsInTheProjectFolder(string xaml, string expected)
    {
        Assert.Contains(expected, XamlReferences.Find(xaml, "res://Overlay.xaml"));
    }

    [Theory]
    [InlineData("<TextBlock Text=\"Start\">Options</TextBlock>")]
    [InlineData("<Image Source=\"/MyGame;component/Icon.png\" />")]
    [InlineData("<TextBlock FontFamily=\"/MyGame;component/#My Font\" />")]
    public void Find_IgnoresTextAndFilesInTheResourceRoot(string xaml)
    {
        Assert.Empty(XamlReferences.Find(xaml, "res://Hud/Hud.xaml"));
    }

    [Fact]
    public void Find_ReadsWhatItCanFromBrokenXaml()
    {
        Assert.Equal(["res://Hud/Icon.png"], XamlReferences.Find("<Grid><Image Source=\"Icon.png\" /></Gri", "res://Hud/Hud.xaml"));
    }
}
