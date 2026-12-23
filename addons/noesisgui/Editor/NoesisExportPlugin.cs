#if TOOLS
using Godot;

namespace NoesisGodot;

/// <summary>Ships what Noesis needs with exported games: the license, and the original files of images and fonts.</summary>
[Tool]
public partial class NoesisExportPlugin : EditorExportPlugin
{
    public override string _GetName() => "NoesisGUI";

    public override void _ExportBegin(string[] features, bool isDebug, string path, uint flags)
    {
        NoesisLicense license = NoesisLicense.FindForExport();
        if (license.IsComplete)
        {
            AddFile(NoesisLicense.ExportedFile, license.ToExportedFile(), false);
            return;
        }

        GetExportPlatform().AddMessage(EditorExportPlatform.ExportMessageType.Warning, "NoesisGUI",
            "No Noesis license was found, so the exported game runs as a trial and its UI stops after 10 minutes. Set the license in Project Settings, " +
            "in an untracked override.cfg, or with the NOESIS_LICENSE_NAME and NOESIS_LICENSE_KEY environment variables, then export again.");
    }

    /// <summary>
    /// Noesis reads the original files of images and fonts. When Godot has imported them, it exports only the result of the import, even if the
    /// include filter names the original.
    /// </summary>
    public override void _ExportFile(string path, string type, string[] features)
    {
        bool isImageOrFont = type == "Image" || ClassDB.IsParentClass(type, "Texture2D") || ClassDB.IsParentClass(type, "Font");
        bool isUsedByNoesis = GodotResourceUtil.IsInFolder(path, NoesisServer.GetSetting("noesis_gui/resources/root", "res://UI"))
            || GodotResourceUtil.IsInFolder(path, NoesisServer.GetSetting("noesis_gui/resources/fonts", "res://UI/Fonts"));
        if (isImageOrFont && isUsedByNoesis && FileAccess.FileExists($"{path}.import"))
        {
            AddFile(path, FileAccess.GetFileAsBytes(path), false);
        }
    }
}
#endif
