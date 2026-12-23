#if TOOLS
using Godot;

namespace NoesisGodot;

/// <summary>Ships the Noesis license with exported games, and says so when there is none.</summary>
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
}
#endif
