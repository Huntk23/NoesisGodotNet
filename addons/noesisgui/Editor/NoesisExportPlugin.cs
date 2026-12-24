#nullable disable
#if TOOLS
using System;
using System.Collections.Generic;
using Godot;

namespace NoesisGodot;

/// <summary>Ships what Noesis needs with exported games: the license, the XAML files, and the original files of images and fonts.</summary>
[Tool]
internal partial class NoesisExportPlugin : EditorExportPlugin
{
    private readonly HashSet<string> _namedInXaml = [];
    private readonly HashSet<string> _added = [];

    public override string _GetName() => "NoesisGUI";

    public override void _ExportBegin(string[] features, bool isDebug, string path, uint flags)
    {
        _namedInXaml.Clear();
        _added.Clear();
        List<(string Path, string Type)> files = [];
        ListFiles(EditorInterface.Singleton.GetResourceFilesystem().GetFilesystem(), files);
        foreach ((string file, _) in files)
        {
            if (IsXaml(file))
            {
                _namedInXaml.UnionWith(XamlReferences.Find(Godot.FileAccess.GetFileAsString(file), file));
            }
        }

        // With these filters, Godot exports what the selected scenes depend on. It does not know that a scene with a view needs XAML files.
        if (GetExportPreset().GetExportFilter() is EditorExportPreset.ExportFilter.ExportSelectedScenes or EditorExportPreset.ExportFilter.ExportSelectedResources)
        {
            foreach ((string file, string type) in files)
            {
                if (IsXaml(file) || IsUsedByNoesis(file, type))
                {
                    AddOriginal(file);
                }
            }
        }

        AddLicense();
    }

    /// <summary>
    /// Noesis reads the original files of images and fonts. When Godot has imported them, it exports only the result of the import, even if the
    /// include filter names the original.
    /// </summary>
    public override void _ExportFile(string path, string type, string[] features)
    {
        // Without a type, the file is set to Keep File, and Godot exports the original itself.
        if (type != "" && IsUsedByNoesis(path, type) && Godot.FileAccess.FileExists($"{path}.import"))
        {
            AddOriginal(path);
        }
    }

    private bool IsUsedByNoesis(string path, string type)
    {
        bool isFont = ClassDB.IsParentClass(type, "Font");
        if (type != "" && type != "Image" && !isFont && !ClassDB.IsParentClass(type, "Texture2D"))
        {
            return false;
        }

        return GodotResourceUtil.IsInFolder(path, GodotResourceUtil.ResourceRoot)
            || GodotResourceUtil.IsInFolder(path, NoesisServer.GetSetting("noesis_gui/resources/fonts", "res://UI/Fonts"))
            || _namedInXaml.Contains(path)
            || (isFont && _namedInXaml.Contains(path[..(path.LastIndexOf('/') + 1)]));
    }

    private void AddOriginal(string path)
    {
        if (_added.Add(path))
        {
            AddFile(path, Godot.FileAccess.GetFileAsBytes(path), false);
        }
    }

    private void AddLicense()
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

    private static bool IsXaml(string path) => path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);

    private static void ListFiles(EditorFileSystemDirectory folder, List<(string Path, string Type)> files)
    {
        for (int index = 0; index < folder.GetFileCount(); index++)
        {
            files.Add((folder.GetFilePath(index), folder.GetFileType(index)));
        }

        for (int index = 0; index < folder.GetSubdirCount(); index++)
        {
            ListFiles(folder.GetSubdir(index), files);
        }
    }
}
#endif
