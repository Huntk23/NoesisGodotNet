# NoesisGodotNet

Host [NoesisGUI](https://www.noesisengine.com/) XAML views in Godot 4 .NET. Build UI in Noesis Studio or Blend, bind it
to ordinary C# view models, and use it as screen-space or world-space Godot UI.

> Independent, unofficial community integration,
> [endorsed by Noesis Technologies in its developer/community forum](https://www.noesisengine.com/forums/viewtopic.php?p=545#p545).
> It is not developed by or affiliated with Noesis Technologies.

![NoesisGUI in Godot: a menu, themed controls and a 3D panel](.github/preview.gif)

The plugin supports MVVM binding and commands, styled controls, mouse, keyboard, touch and gamepad input, XAML
hot-reload, 2D controls, and 3D panels. The repository currently targets Godot 4.8 and NoesisGUI 3.2, and the addon works
with NoesisGUI 4.0 as well.

## Requirements and platforms

- Godot 4 .NET
- .NET 10 SDK
- An IDE that supports .NET 10, such as Visual Studio 2026 or a current JetBrains Rider (Visual Studio 2022 cannot open
  `net10.0` projects)
- A [NoesisGUI license](https://www.noesisengine.com/licensing.php) for licensed use

| Platform | Forward+ and Mobile renderers     | Compatibility renderer | Status              |
|----------|-----------------------------------|------------------------|---------------------|
| Windows  | Zero-copy, Direct3D 12 and Vulkan | Zero-copy, OpenGL      | Supported           |
| Linux    | Zero-copy, Vulkan                 | Zero-copy, OpenGL      | Supported           |
| macOS    | Zero-copy, Metal and Vulkan       | Not supported          | Not tested on a Mac |

This repository targets `net10.0`, which Godot 4.8 and later require. The addon is compiled into your own project, so
Godot 4.7 projects can use it too when they target `net10.0`; CI checks that it builds with the Godot 4.7 SDK.

## Install

1. Unzip a [release](https://github.com/Huntk23/NoesisGodotNet/releases) into the root of your Godot .NET project, or
   copy `addons/noesisgui/` there.
2. In your project file, set `TargetFramework` to `net10.0` and add `UseRidGraph` and the packages. Keep
   `EnableDynamicLoading`, which Godot has put there. Without it, the packages do not reach the game:

   ```xml
   <PropertyGroup>
     <TargetFramework>net10.0</TargetFramework>
     <EnableDynamicLoading>true</EnableDynamicLoading>
     <UseRidGraph>true</UseRidGraph>
   </PropertyGroup>

   <ItemGroup>
     <PackageReference Include="Noesis.GUI" Version="3.2.13" />
     <PackageReference Include="Noesis.App.Theme" Version="3.2.13" />
   </ItemGroup>
   ```

   For NoesisGUI 4.0, use version `4.0.1.18263` of `Noesis.GUI` and `4.0.1` of `Noesis.App.Theme`. Version `4.0.1` of
   `Noesis.GUI` has a bug that rules out native rendering.

3. Build once, then enable **NoesisGodotNet** under **Project Settings > Plugins**.
4. Configure your license as described in [License key](#license-key).
5. Set `noesis_gui/resources/root` to your UI folder, add a `NoesisView`, and choose its `Xaml` file.

### License key

Set the name and key in one of these places. Without them Noesis runs as a trial and stops drawing after 10 minutes.

- The `NOESIS_LICENSE_NAME` and `NOESIS_LICENSE_KEY` environment variables. This suits build servers.
- An `override.cfg` next to `project.godot` that is listed in `.gitignore`:

  ```ini
  [noesis_gui]
  license/name="Your name"
  license/key="Your key"
  ```

- `noesis_gui/license/name` and `noesis_gui/license/key` in **Project Settings**. These are saved in `project.godot`, so
  do not use them in a public repository.

When you export, the plugin copies the license into the exported game, whichever place it came from, and the export
dialog warns if there is none.

## Quick start

`NoesisView` is a Godot `TextureRect`. Assign any CLR object as its WPF-style `DataContext`:

```csharp
NoesisView view = GetNode<NoesisView>("NoesisView");
view.ViewModel = new MainMenuViewModel();
```

View models can use `INotifyPropertyChanged` and `ICommand` without depending on Godot types, so the same UI logic can
run in Noesis Studio and ordinary .NET tests. Change what a page shows only on Godot's main thread. Your code is there
again after an `await`, but not inside `Task.Run`.

Set another `Xaml` file to change the page. The old page stays visible until the new one is drawn. The `ViewModel` stays
too, so set it after `Xaml` if the new page has its own:

```csharp
view.Xaml = "Options.xaml";
view.ViewModel = new OptionsViewModel();
```

If your code works with the XAML elements themselves, connect it with the signal `PageLoaded`. Every page has new elements,
also after a hot reload and when the view returns to the scene tree, and each time the signal comes before the page is
drawn:

```csharp
view.PageLoaded += () =>
{
    if (view.Root.FindName("Start") is Noesis.Button start)
    {
        start.Click += (_, _) => StartGame();
    }
};
```

Noesis starts with the first view. If your code creates controls or parses XAML before that, for example in an autoload,
call `NoesisServer.EnsureInitialized()` first. A control that is created earlier crashes the game.

The default theme is `Theme/NoesisTheme.DarkBlue.xaml`. Change `noesis_gui/theme/xaml` to another embedded theme, your
own resource dictionary, or an empty value to disable it. Text without a `FontFamily` uses the font of the theme, PT Root
UI, on every platform.

### Showing textures and viewports of the game

XAML loads image files itself, for example `<Image Source="Icons/Sword.png" />`. `ToImageSource()` shows what is already
in Godot: a loaded texture, a picture that your code draws, or a `SubViewport` with a minimap or a 3D character.

```csharp
public sealed class InventoryViewModel(Texture2D icon, SubViewport character)
{
    public Noesis.ImageSource Icon { get; } = icon.ToImageSource();
    public Noesis.ImageSource Character { get; } = character.ToImageSource();
}
```

```xml
<Image Source="{Binding Icon}" Width="64" />
<Image Source="{Binding Character}" />
```

- The image follows its texture. When your code updates an `ImageTexture`, moves the region of an `AtlasTexture` or resizes
  the viewport, there is nothing else to do.
- A `SubViewport` with the update mode **When Visible**, which is the default, renders while the player sees it in a view.
  With the Compatibility renderer, it renders while any view is visible and a page has it.
- Nothing is copied, with one exception: the Compatibility renderer copies a texture with transparency through the CPU
  each time it changes. For a video, put the `VideoStreamPlayer` into a `SubViewport` and show that.
- Turn on **Mipmaps > Generate** in the Import dock for a texture that is shown much smaller than it is.

### Sharing input with the game

- Clicks, touches and wheel input on empty areas go through the view, to the controls behind it and to `_UnhandledInput`.
  As in WPF, an element without a `Background` is empty. Set `Background="Transparent"` to catch clicks there.
- Keys and gamepad buttons that the UI does not use reach `_UnhandledInput`, even while a XAML control has the focus. Turn
  off `Focusable` on the node for a HUD that should never take the keyboard.
- The D-pad and the left stick of a gamepad move the focus, and they go on while the player holds them. A `Slider` moves by
  its `SmallChange` each time. As in WPF, that is only 0.1 unless you set it.
- Text boxes work with the input method (IME) of the player, for example for Chinese, Japanese and Korean. As in WPF, a word
  is already part of `Text` while the player composes it.
- On a Mac, Cmd counts as Ctrl for the UI, in the shortcuts of text boxes and also in your own `KeyBinding`s.
- In a paused game, a view stands still and takes no input, like any other node. Set its `ProcessMode` to `Always` or
  `When Paused` for a pause menu. `Engine.TimeScale` does not change the speed of the UI.
- The UI is rendered at the size it has on screen, so it stays sharp with the `canvas_items` stretch mode.
- A view that leaves the scene tree frees its resources and loads its XAML again when it returns. It keeps its `ViewModel`,
  but not state that exists only in the XAML controls, such as text typed into an unbound text box.

### Project settings

The addon adds these settings to **Project Settings**, all of them under `noesis_gui/`:

| Setting                       | Default                           | Meaning                                                                                        |
|-------------------------------|-----------------------------------|------------------------------------------------------------------------------------------------|
| `license/name`, `license/key` | empty                             | Your license, see [License key](#license-key)                                                  |
| `resources/root`              | `res://UI`                        | The folder of your UI. XAML paths without `res://` start here                                  |
| `resources/fonts`             | `res://UI/Fonts`                  | The fonts that a XAML file in the root names without a folder, such as `./#Orbitron`           |
| `theme/xaml`                  | `Theme/NoesisTheme.DarkBlue.xaml` | The look of the standard controls. Empty for none                                              |
| `rendering/zero_copy`         | on                                | Off copies each frame through the CPU, see [Rendering](#rendering)                             |
| `logging/silence_hot_reload`  | off                               | On keeps the messages of the hot reload out of the log                                         |
| `editor/studio_path`          | empty                             | Path of Noesis Studio for the command in **Project > Tools**. Empty uses your system's default |

## Features and examples

- [HelloNoesis](examples/HelloNoesis/) - basic XAML, MVVM binding, and commands
- [ThemeShowcase](examples/ThemeShowcase/) - standard controls and theme variants
- [WorldSpace](examples/WorldSpace/) - `NoesisView3D` panels with ray-picked input
- [Hardening](examples/Hardening/) - interaction and lifecycle exercise scene

Editor runs watch the resource root for XAML changes. Successful saves rebuild affected views while preserving their
view models; invalid saves keep the last valid view and display the parse error. Exported builds do not run the watcher.

## Assets and exports

- The plugin exports all XAML files, the images and fonts under `noesis_gui/resources/root`, and those that a XAML file
  names, wherever they are. This works with every export mode of Godot. An image outside that folder that only your code
  names needs **Keep File (exported as is)** in the Import dock.
- Noesis needs the original files of fonts and images, so exports contain them next to the versions that Godot imported.
  Set a file that only the UI uses to **Keep File (exported as is)** to export it just once.
- Reference fonts by family, for example `FontFamily="./#Orbitron"`. Set `TextElement.FontFamily` on the root element to
  change the font of a whole page.
- Characters that a font does not have, such as Chinese ones, come from the fonts of the player's system. Ship a font
  for every language of your game, because these fonts differ from system to system.
- The Noesis Inspector can connect to debug builds only. Release exports do not open its network port.

## Rendering

Each view uses the first of these paths that works:

1. **Native**, with the Forward+ and Mobile renderers. Noesis draws with Godot's own graphics device, straight into a
   texture that Godot shows in the same frame. Nothing is copied. It is the same code for Vulkan, Direct3D 12 and Metal.
2. **Shared OpenGL**, with the Compatibility renderer on Windows and Linux. Noesis draws straight into a texture of
   Godot's OpenGL context, so nothing is copied here either.
3. **OpenGL readback**, everywhere else on Windows and Linux, also in headless mode. Noesis draws in an OpenGL context of
   its own, and each new frame is copied through the CPU.

The first two need Godot's default thread model, where rendering runs on the main thread. To rule them out while you
look for a problem, turn off `noesis_gui/rendering/zero_copy`. That has no effect on macOS, which has only the first path.

The selected path is logged once per view and is available to game diagnostics:

```csharp
GD.Print(view.RenderingStatus);
bool zeroCopy = view.RenderingStatus.IsZeroCopy;
```

A frame is rendered only when the UI changed, so a HUD or menu that stands still costs next to nothing.

Custom pixel shaders (`ShaderEffect` and `BrushShader`) are not supported. All other effects, brushes and blend modes of
Noesis are.

## Versioning

From 1.0 on, the addon follows [semantic versioning](https://semver.org). An update within 1.x does not change or remove
anything that is public: `NoesisView`, `NoesisView3D`, `NoesisServer`, `NoesisRenderingStatus`, `ToImageSource()` and the
project settings.

All other classes are `internal` and can change with every release. The addon is compiled into your own project, so the
compiler does not stop your code from using them.

## Run this repository

Open the repository in Godot 4.8 .NET, build it, configure a license or evaluation mode, and run
`examples/HelloNoesis/Main.tscn`.

Run the standalone tests with:

```powershell
dotnet test NoesisGodot.sln
```

See [CHANGELOG.md](CHANGELOG.md) for release history.

## Roadmap

- Testing on a real Mac
- Custom pixel shaders
- Optional GDExtension core for non-.NET projects

## Licensing

The plugin is MIT licensed. NoesisGUI is commercial software and remains governed by your Noesis license.
