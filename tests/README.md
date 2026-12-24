# Tests

## Pure .NET unit tests

These check resource paths, input mapping, the choice of the render path, and that the public API does not change by accident. They do not start Godot:

```shell
dotnet test tests/NoesisGodot.Tests/NoesisGodot.Tests.csproj -c Debug
```

## Tests in Godot

These scenes run the addon in the engine. Each one prints `PASS` and ends with exit code `0`, or prints what failed and ends with `1`. An error in the log counts as a failure too.

- `Smoke/SmokeRunner.tscn` creates a `NoesisView`, renders it, resizes it, reloads its XAML, and closes it. It also fails when the view uses a slower render path than it should.
- `Smoke/ViewInputRunner.tscn` checks how a view shares mouse, touch, keyboard and gamepad input with the game, that text boxes know the shortcuts of a Mac, how words of an input method get into a text box, how it follows the window scale and stands still in a paused game, that it survives leaving the scene tree, that its properties can change while it runs, and that it reports every new page.
- `Smoke/RenderingRunner.tscn` draws a page with every brush, effect and blend mode and compares it with `Smoke/UI/Rendering.png`, once with images that Noesis loads and once with textures of Godot.
- `Smoke/TextureRunner.tscn` shows textures and viewports of the game in XAML, changes them, and checks that the view follows.

Build the C# assembly, then run a scene from the repository root. The options choose what to test:

```shell
dotnet build NoesisGodot.csproj -c Debug
godot --path . res://tests/Smoke/RenderingRunner.tscn
godot --path . --rendering-driver vulkan res://tests/Smoke/RenderingRunner.tscn
godot --path . --rendering-driver d3d12 res://tests/Smoke/RenderingRunner.tscn
godot --path . --rendering-driver metal res://tests/Smoke/RenderingRunner.tscn
godot --path . --rendering-method gl_compatibility res://tests/Smoke/RenderingRunner.tscn
```

On Windows, use the `_console.exe` of Godot to see the output. `--headless` works on Windows and Linux when OpenGL is available, but there is no picture to compare then.

Add `-- --zero-copy=off` to test the copy through the CPU on Windows and Linux, which is otherwise only the fallback:

```shell
godot --path . res://tests/Smoke/RenderingRunner.tscn -- --zero-copy=off
```

`Rendering.png` comes from the OpenGL renderer that is part of Noesis, so the native renderer is compared with the original. After a Noesis update that changes the looks, or a change to `Rendering.xaml`, renew it with the Compatibility renderer:

```shell
godot --path . --rendering-method gl_compatibility res://tests/Smoke/RenderingRunner.tscn -- --save=tests/Smoke/UI/Rendering.png
```

The scenes are compiled only in the normal `Debug` configuration and are excluded from `ExportDebug` and `ExportRelease` assemblies.

## An exported game

An exported game reads its files in another way than the editor, so some mistakes show only there. `scripts/Test-ExportedGame.ps1` puts the game in `Game`, the scenes above and the release package of the addon into a new project, exports it and starts it many times. It needs PowerShell and the [export templates](https://docs.godotengine.org/en/stable/tutorials/export/exporting_projects.html#export-templates) of Godot:

```shell
pwsh scripts/Test-ExportedGame.ps1 -Godot <path of Godot>
pwsh scripts/Test-ExportedGame.ps1 -Godot <path of Godot> -OutputDirectory dist/game-4.0 -NoesisVersion 4.0.1.18263 -NoesisThemeVersion 4.0.1
```

The project, the game and the logs are in `dist/game` then. With `-Platform macOS`, `Windows` or `Linux`, it only exports the game for that system.

## Tests by hand

A virtual computer has no gamepad, touch screen or trackpad, so somebody has to test these on a real one. Start the exported game without arguments for that. It first runs the scenes above with every renderer that the system has, which takes one or two minutes. Then it lists what only a person can check, and makes a report to copy.

GitHub keeps this game for two weeks, for Windows and macOS. In the [list of runs](https://github.com/Huntk23/NoesisGodotNet/actions/workflows/build.yml), open the newest one and download it under "Artifacts". The game is not signed by a company that Apple knows, so macOS refuses to open it at first. After that, allow it in System Settings > Privacy & Security with "Open Anyway".
