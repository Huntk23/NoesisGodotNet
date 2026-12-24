using System.Reflection;

namespace NoesisGodot.Tests;

public sealed class PublicApiTests
{
    // Everything that games may rely on. From 1.0 on, a line can change or go only in a new major version, and a new line needs a new minor
    // version. Classes that only the addon uses are internal.
    private const string Expected = """
        NoesisRenderBackendKind : System.Enum
          None = 0
          Native = 1
          SharedOpenGl = 2
          WindowsOpenGlReadback = 3
          LinuxEglReadback = 4
        NoesisRenderTransferMode : System.Enum
          None = 0
          ZeroCopy = 1
          CpuReadback = 2
        NoesisRenderingStatus : System.Object
          Boolean IsReady { get; }
          Boolean IsZeroCopy { get; }
          NoesisGodot.NoesisRenderBackendKind Backend { get; }
          NoesisGodot.NoesisRenderTransferMode TransferMode { get; }
          System.String BackendName { get; }
          System.String Detail { get; }
        NoesisServer : System.Object
          Boolean IsInitialized { get; }
          Void EnsureInitialized()
        NoesisTextureExtensions : System.Object
          Noesis.ImageSource ToImageSource(Godot.SubViewport)
          Noesis.ImageSource ToImageSource(Godot.Texture2D)
        NoesisView : Godot.TextureRect
          Boolean AlwaysRender { get; set; }
          Boolean Focusable { get; set; }
          Noesis.FrameworkElement Root { get; }
          Noesis.View View { get; }
          NoesisGodot.NoesisRenderingStatus RenderingStatus { get; }
          System.Object ViewModel { get; set; }
          System.String Xaml { get; set; }
          Void .ctor()
          Void ReloadXaml()
          Void RequestRedraw()
          event PageLoaded()
        NoesisView3D : Godot.StaticBody3D
          Boolean DoubleSided { get; set; }
          Boolean Unshaded { get; set; }
          Godot.Vector2 PanelSize { get; set; }
          Int32 PixelsPerMeter { get; set; }
          Noesis.FrameworkElement Root { get; }
          Noesis.View View { get; }
          NoesisGodot.NoesisRenderingStatus RenderingStatus { get; }
          System.Object ViewModel { get; set; }
          System.String Xaml { get; set; }
          Void .ctor()
          Void ReloadXaml()
          event PageLoaded()
        """;

    [Fact]
    public void PublicApi_DoesNotChangeByAccident()
    {
        string actual = string.Join('\n', typeof(NoesisView).Assembly.GetExportedTypes()
            .Where(type => type.Namespace == nameof(NoesisGodot) && !IsGenerated(type) && !type.IsSubclassOf(typeof(Delegate)))
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .SelectMany(Describe));

        Assert.True(Expected.ReplaceLineEndings("\n") == actual, $"The public API changed. If that is on purpose, it is now:\n{actual}");
    }

    /// <summary>Godot adds these classes to every node.</summary>
    private static bool IsGenerated(Type type) => type is { IsNested: true, Name: "MethodName" or "PropertyName" or "SignalName" };

    private static IEnumerable<string> Describe(Type type)
    {
        const BindingFlags declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        IEnumerable<string> members = type.IsEnum
            ? Enum.GetValues(type).Cast<Enum>().Select(value => $"{value} = {value:D}")
            : type.GetMembers(declared).Where(member => IsVisible(member) && !IsAccessor(member)).Select(Describe).Order(StringComparer.Ordinal);
        return members.Select(member => $"  {member}").Prepend($"{type.Name} : {type.BaseType}");
    }

    private static string Describe(MemberInfo member) => member switch
    {
        PropertyInfo property => $"{property} {{ {(IsVisible(property.GetMethod) ? "get; " : "")}{(IsVisible(property.SetMethod) ? "set; " : "")}}}",
        EventInfo @event => $"event {@event.Name}({string.Join<Type>(", ", @event.EventHandlerType!.GetMethod("Invoke")!.GetParameters().Select(parameter => parameter.ParameterType))})",
        _ => member.ToString()!,
    };

    /// <summary>Whether a game can use the member, and the class of Godot or .NET that it extends does not have it already.</summary>
    private static bool IsVisible(MemberInfo? member) => member switch
    {
        PropertyInfo property => IsVisible(property.GetMethod) || IsVisible(property.SetMethod),
        EventInfo @event => IsVisible(@event.AddMethod),
        FieldInfo field => field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly,
        MethodBase method => (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly) && !IsOverride(method) && !IsGenerated(method),
        _ => false,
    };

    /// <summary>Godot adds such a method for every signal.</summary>
    private static bool IsGenerated(MethodBase method) => method.Name.StartsWith("EmitSignal", StringComparison.Ordinal);

    private static bool IsOverride(MethodBase method) => method is MethodInfo info && info.GetBaseDefinition() != info;

    private static bool IsAccessor(MemberInfo member) => member is MethodInfo { IsSpecialName: true };
}
