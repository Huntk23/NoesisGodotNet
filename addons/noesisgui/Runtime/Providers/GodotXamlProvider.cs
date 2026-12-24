#nullable disable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Godot;

namespace NoesisGodot;

/// <summary>
/// Serves XAML files to Noesis from the Godot virtual filesystem (res://), so XAML ships inside the exported PCK like any other asset.
///
/// URIs are resolved against ProjectSettings 'noesis_gui/resources/root' unless they are already absolute res:// paths.
///
/// Two load paths:
///  - Raw file (editor runs): direct read, hot-reload friendly.
///  - Imported XamlFile resource (exported builds): the raw .xaml isn't in the PCK, but the artifact produced by XamlImportPlugin is.
/// </summary>
internal class GodotXamlProvider : Noesis.XamlProvider
{
    // Games can load pages on several threads at the same time, and Noesis then asks for the files on these threads.
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, bool>> _uris = new(StringComparer.OrdinalIgnoreCase); // what Noesis calls each file

    // The files of an exported game stay loaded. Otherwise the garbage collector frees them on its own thread, and Godot sometimes fails to
    // load a file at that moment ("Could not create C# script").
    private readonly ConcurrentDictionary<string, XamlFile> _importedFiles = new();

    public override Stream LoadXaml(System.Uri uri)
    {
        string resPath = GodotResourceUtil.ToResPath(uri);
        _uris.GetOrAdd(resPath, _ => new ConcurrentDictionary<string, bool>())[uri.OriginalString] = true;
        if (Godot.FileAccess.FileExists(resPath))
        {
            return GodotResourceUtil.OpenRead(resPath, "XAML");
        }

        Stream importedFile = OpenImported(resPath);
        if (importedFile != null)
        {
            return importedFile;
        }

        // Embedded official theme (Noesis.App.Theme assembly), e.g. "Theme/NoesisTheme.DarkBlue.xaml" and the dictionaries it merges.
        Stream themeStream = NoesisThemeResources.OpenXaml(GodotResourceUtil.GetRawPath(uri));
        if (themeStream != null)
        {
            return themeStream;
        }

        GD.PushWarning($"[NoesisGUI] XAML not found: {resPath}");
        return null;
    }

    /// <summary>Reads a file from the resource that exported games have instead of it. Returns null if there is none.</summary>
    internal Stream OpenImported(string resPath)
    {
        if (!_importedFiles.TryGetValue(resPath, out XamlFile file))
        {
            file = ResourceLoader.Exists(resPath) ? ResourceLoader.Load(resPath) as XamlFile : null;
            if (file == null)
            {
                return null;
            }

            _importedFiles[resPath] = file;
        }

        return new MemoryStream(Encoding.UTF8.GetBytes(file.Source), writable: false);
    }

    /// <summary>
    /// Makes Noesis read a file again. It keeps a file once for every URI that XAML refers to it with, for example "Styles.xaml",
    /// "res://ui/Styles.xaml" and "/MyGame;component/Styles.xaml".
    /// </summary>
    internal void RaiseFileChanged(string resPath)
    {
        if (_uris.TryGetValue(resPath, out ConcurrentDictionary<string, bool> uris))
        {
            foreach (string uri in uris.Keys) // a copy, because Noesis loads the file again in between
            {
                RaiseXamlChanged(new System.Uri(uri, UriKind.RelativeOrAbsolute));
            }
        }
    }
}

/// <summary>Shared res:// resolution helpers for the providers.</summary>
internal static class GodotResourceUtil
{
    private const string ResPrefix = "res://";
    private const string WpfComponent = ";component/";

    internal static string ResourceRoot => NoesisServer.GetSetting("noesis_gui/resources/root", "res://UI");

    public static string ToResPath(System.Uri uri)
    {
        // Noesis passes relative URIs like "MainMenu.xaml" or "Images/logo.png", possibly with a leading '/'. Absolute res:// paths pass through.
        return ToResPath(GetRawPath(uri));
    }

    /// <summary>
    /// Normalizes a Noesis URI while preserving the authority portion of Godot's res:// scheme.
    /// System.Uri.AbsolutePath alone would turn "res://UI/Main.xaml" into "/Main.xaml" and lose "UI".
    /// </summary>
    public static string GetRawPath(System.Uri uri)
    {
        if (uri == null)
        {
            return "";
        }

        // WPF's pack URIs are absolute, too. The path of "pack://application:,,,/Images/My Logo.png" is "/Images/My%20Logo.png".
        bool isGodotPath = !uri.IsAbsoluteUri || uri.Scheme.Equals("res", StringComparison.OrdinalIgnoreCase);
        string raw = isGodotPath ? uri.OriginalString : Uri.UnescapeDataString(uri.AbsolutePath);
        return NormalizePath(raw);
    }

    public static string ToResPath(string raw)
    {
        raw = NormalizePath(raw);

        if (IsResPath(raw))
        {
            return RestoreCase(raw, GetProjectEntries());
        }

        return JoinPath(ResourceRoot, raw);
    }

    /// <summary>
    /// The path that Noesis should load a view from. A file in the resource root gets its relative path, so that Noesis knows each file by one
    /// name only. For the others, the third slash keeps Noesis from taking the first folder for a host, see RestoreCase().
    /// </summary>
    public static string ToNoesisPath(string xaml, string root)
    {
        string path = NormalizePath(xaml);
        if (!IsResPath(path))
        {
            return path;
        }

        return IsInFolder(path, root) ? path[NormalizePath(root).TrimEnd('/').Length..].TrimStart('/') : $"{ResPrefix}/{path[ResPrefix.Length..]}";
    }

    public static string NormalizePath(string raw)
    {
        string normalized = (raw ?? "").Replace('\\', '/');

        // WPF names the assembly too, as in "/MyGame;component/Images/logo.png". Here, every such file is in the resource root.
        int component = normalized.IndexOf(WpfComponent, StringComparison.OrdinalIgnoreCase);
        if (component >= 0)
        {
            normalized = normalized[(component + WpfComponent.Length)..];
        }

        if (normalized.StartsWith("res:/", StringComparison.OrdinalIgnoreCase)) // Noesis leaves out a slash when it reloads a file
        {
            return ResPrefix + normalized["res:/".Length..].TrimStart('/');
        }

        return normalized.TrimStart('/');
    }

    public static bool IsResPath(string path) =>
        path?.StartsWith(ResPrefix, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Noesis takes the first name after "res://" for a host, as in "https://", and makes it lower case: "res://UI/Main.xaml" arrives as
    /// "res://ui/Main.xaml". Windows finds that anyway, but Linux and exported games do not.
    /// </summary>
    /// <param name="projectEntries">The names of the files and folders directly in res://.</param>
    public static string RestoreCase(string path, IEnumerable<string> projectEntries)
    {
        int end = path.IndexOf('/', ResPrefix.Length);
        string name = end < 0 ? path[ResPrefix.Length..] : path[ResPrefix.Length..end];
        string restored = name;
        foreach (string entry in projectEntries)
        {
            if (entry == name)
            {
                return path;
            }

            if (entry.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                restored = entry;
            }
        }

        return ResPrefix + restored + (end < 0 ? "" : path[end..]);
    }

    private static IEnumerable<string> GetProjectEntries()
    {
        foreach (string folder in DirAccess.GetDirectoriesAt(ResPrefix))
        {
            yield return folder;
        }

        foreach (string file in DirAccess.GetFilesAt(ResPrefix))
        {
            yield return file.TrimSuffix(".import"); // an exported game has only this one of an imported file
        }
    }

    /// <summary>Whether a file is in a folder or in one of its subfolders.</summary>
    public static bool IsInFolder(string path, string folder) =>
        NormalizePath(path).StartsWith(NormalizePath(folder).TrimEnd('/') + '/', StringComparison.OrdinalIgnoreCase);

    public static string JoinPath(string basePath, string relativePath)
    {
        basePath = NormalizePath(basePath);
        relativePath = NormalizePath(relativePath);

        if (IsResPath(relativePath) || string.IsNullOrEmpty(basePath))
        {
            return relativePath;
        }

        if (string.IsNullOrEmpty(relativePath))
        {
            return basePath;
        }

        return basePath.EndsWith('/') ? basePath + relativePath : $"{basePath}/{relativePath}";
    }

    public static Stream OpenRead(string resPath, string kind)
    {
        if (!Godot.FileAccess.FileExists(resPath))
        {
            string hint = ResourceLoader.Exists(resPath) ? ". The game has only the version that Godot imported. Move the file to 'noesis_gui/resources/root', or set it to Keep File in the Import dock" : "";
            GD.PushWarning($"[NoesisGUI] {kind} not found: {resPath}{hint}");
            return null; // Noesis treats null as "not found"
        }

        byte[] bytes = Godot.FileAccess.GetFileAsBytes(resPath);
        return new MemoryStream(bytes, writable: false);
    }
}
