#nullable disable
#if TOOLS
using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace NoesisGodot;

/// <summary>Finds the images and fonts that a XAML file names, so that exported games contain them.</summary>
internal static class XamlReferences
{
    /// <summary>
    /// Returns the full path of every value that could name a file, and with a slash at the end, the folders of the font families as in
    /// "Fonts/#My Font". Many of these paths do not exist, because a value such as "0.5" looks like a file name, too.
    /// </summary>
    public static HashSet<string> Find(string xaml, string xamlPath)
    {
        var paths = new HashSet<string>();
        string folder = xamlPath[..(xamlPath.LastIndexOf('/') + 1)];
        try
        {
            using var reader = XmlReader.Create(new StringReader(xaml));
            while (reader.Read())
            {
                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA)
                {
                    AddPaths(paths, folder, reader.Value);
                }

                while (reader.MoveToNextAttribute())
                {
                    AddPaths(paths, folder, reader.Value);
                }
            }
        }
        catch (XmlException)
        {
            // Noesis logs what is wrong with the file when a view loads it.
        }

        return paths;
    }

    private static void AddPaths(HashSet<string> paths, string folder, string value)
    {
        // A list of fonts has commas, and a markup extension has the other characters.
        foreach (string part in value.Split([',', '=', '{', '}', '\''], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            int family = part.IndexOf('#');
            bool isInResourceRoot = part.Contains(";component/"); // the paths of WPF, and that folder is exported anyway
            if ((family >= 0 || part.Contains('.')) && !isInResourceRoot)
            {
                paths.Add(Resolve(folder, family < 0 ? part : part[..family]));
            }
        }
    }

    /// <summary>Does what Noesis does with a path in a XAML file: it starts in the folder of the file, or in res:// after a leading slash.</summary>
    private static string Resolve(string folder, string path)
    {
        path = path.Replace('\\', '/');
        string full = GodotResourceUtil.IsResPath(path) ? path : path.StartsWith('/') ? $"res:/{path}" : folder + path;
        var names = new List<string>();
        foreach (string name in GodotResourceUtil.NormalizePath(full)["res://".Length..].Split('/'))
        {
            if (name == ".." && names.Count > 0)
            {
                names.RemoveAt(names.Count - 1);
            }
            else if (name is not "." and not "..")
            {
                names.Add(name);
            }
        }

        return "res://" + string.Join('/', names);
    }
}
#endif
