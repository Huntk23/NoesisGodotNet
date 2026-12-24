#nullable disable
using Godot;

namespace NoesisGodot;

/// <summary>
/// Finds the Noesis license. Project Settings come first; the other places keep the key out of version control: an untracked
/// res://override.cfg, or the NOESIS_LICENSE_NAME and NOESIS_LICENSE_KEY environment variables.
///
/// Neither of those reaches a player's machine, so NoesisExportPlugin writes the license it finds into the exported game.
/// </summary>
internal readonly record struct NoesisLicense(string Name, string Key)
{
    private const string NameSetting = "noesis_gui/license/name";
    private const string KeySetting = "noesis_gui/license/key";

    /// <summary>Exists only inside exported games.</summary>
    internal const string ExportedFile = "res://addons/noesisgui/license.cfg";

    public bool IsComplete => !string.IsNullOrEmpty(Name) && !string.IsNullOrEmpty(Key);

    /// <summary>The license for the running game.</summary>
    public static NoesisLicense Find()
    {
        // Godot already applied override.cfg to the settings here.
        NoesisLicense license = FromSettings();
        if (!license.IsComplete && Godot.FileAccess.FileExists(ExportedFile))
        {
            license = FromConfig(ExportedFile, "license", "name", "key");
        }

        return license.IsComplete ? license : FromEnvironment();
    }

#if TOOLS
    /// <summary>The license to ship with an exported game. The editor does not apply override.cfg to its settings, so read it here.</summary>
    public static NoesisLicense FindForExport()
    {
        NoesisLicense license = FromSettings();
        if (!license.IsComplete)
        {
            license = FromConfig("res://override.cfg", "noesis_gui", "license/name", "license/key");
        }

        return license.IsComplete ? license : FromEnvironment();
    }

    public byte[] ToExportedFile()
    {
        var config = new ConfigFile();
        config.SetValue("license", "name", Name);
        config.SetValue("license", "key", Key);
        return config.EncodeToText().ToUtf8Buffer();
    }
#endif

    private static NoesisLicense FromSettings() => new(NoesisServer.GetSetting(NameSetting, ""), NoesisServer.GetSetting(KeySetting, ""));

    private static NoesisLicense FromEnvironment() =>
        new(System.Environment.GetEnvironmentVariable("NOESIS_LICENSE_NAME"), System.Environment.GetEnvironmentVariable("NOESIS_LICENSE_KEY"));

    private static NoesisLicense FromConfig(string path, string section, string nameEntry, string keyEntry)
    {
        var config = new ConfigFile();
        return Godot.FileAccess.FileExists(path) && config.Load(path) == Error.Ok
            ? new NoesisLicense((string) config.GetValue(section, nameEntry, ""), (string) config.GetValue(section, keyEntry, ""))
            : default;
    }
}
