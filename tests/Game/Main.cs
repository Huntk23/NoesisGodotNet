using System.Linq;
using Godot;

namespace TestGame;

/// <summary>Starts the test scene that the command line names with "-- --scene=SmokeRunner", or else the page for a person who tests by hand.</summary>
public partial class Main : Node
{
    public override void _Ready()
    {
        const string option = "--scene=";
        string scene = OS.GetCmdlineUserArgs().FirstOrDefault(argument => argument.StartsWith(option));
        string path = scene == null ? "res://TestPage.tscn" : $"res://tests/Smoke/{scene[option.Length..]}.tscn";
        GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, path);
    }
}
