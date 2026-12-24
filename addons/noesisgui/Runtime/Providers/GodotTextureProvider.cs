#nullable disable
using System.IO;

namespace NoesisGodot;

/// <summary>
/// Serves images referenced from XAML (e.g. &lt;Image Source="Images/logo.png"/&gt;) out of res://.
/// FileTextureProvider handles decoding (png/jpg/dds/ktx...) and GPU upload through the active RenderDevice;
/// we only supply the byte stream. NoesisExportPlugin adds the original files to exported games.
/// </summary>
internal class GodotTextureProvider : Noesis.FileTextureProvider
{
    public override Stream OpenStream(System.Uri uri)
    {
        string resPath = GodotResourceUtil.ToResPath(uri);
        return GodotResourceUtil.OpenRead(resPath, "Texture");
    }
}
