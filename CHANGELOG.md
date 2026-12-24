# Changelog

## 1.0.0-beta.2

This beta completes the features of 1.0 and settles what is public. XAML can
show textures of the game now, and text boxes accept Chinese, Japanese and
Korean. Most fixes are for touch screens, trackpads, the keyboard of a Mac,
paused games, and views that open, close or change their size. When you come
from 0.10, read the
[notes of 1.0.0-beta.1](https://github.com/Huntk23/NoesisGodotNet/releases/tag/v1.0.0-beta.1)
as well.

### Upgrading from 1.0.0-beta.1

- Only `NoesisView`, `NoesisView3D`, `NoesisServer`, `NoesisRenderingStatus` with
  its two enums, and `ToImageSource()` are public now. 1.0 will keep them stable.
  What the addon needs just for itself is `internal`: `NoesisViewHost`,
  `NoesisInputMapper`, `NoesisHotReload`, `GodotResourceUtil`, `XamlFile`, the
  providers for XAML, images and fonts, and the editor plugins. A public class
  or member of your own that uses one of these types no longer compiles
- `XamlFile` is no longer in the editor's list of resources to create. It only
  holds an imported XAML file

### New

- `ToImageSource()` shows textures and viewports of the game in XAML, for example
  an icon, a minimap or a 3D character. The image follows every change
- Text boxes work with input methods (IME), for example for Chinese, Japanese
  and Korean
- Text boxes know the shortcuts of a Mac: Cmd+C, Cmd+V, Cmd+A and so on, and
  Option or Cmd with the arrow keys
- Two fingers on a trackpad scroll the UI, also on macOS and on Linux with
  Wayland
- The signal `PageLoaded` of both views tells the game about every new page, also
  after a hot reload and when the view returns to the scene tree. Event handlers
  for XAML elements that were added just once stopped working then
- `Xaml` changes the page of a running view. The old page stays visible until
  the new one is drawn, and the `ViewModel` stays as well. If the new page has
  its own, set it after `Xaml`. Before, nothing happened until the view entered
  the scene tree again
- `Focusable`, `PanelSize`, `PixelsPerMeter`, `Unshaded` and `DoubleSided` can
  change while the game runs, too
- Added `ReloadXaml()` to `NoesisView3D`
- The README lists all project settings, and every public member has a
  description

### Fixed

- The addon compiles in projects with `<ImplicitUsings>`, and projects with
  `<Nullable>` no longer get warnings about its code
- A tap on a touch screen counts once. The UI got it as a touch and as a mouse
  click, so a drop-down closed again at once
- A direction that is held on a gamepad goes on, for example to move a slider or
  to go through a list. Before, every step needed a new push
- One push of the stick is always one step. With gamepads that send their
  position several times per frame, the focus could skip elements
- On Linux, letters with accents that take two keys, such as é, come out right
  in text boxes and password boxes. The accent was missing before
- When the mouse wheel turns fast, every step counts. Noesis 3.2 scrolled only
  once per frame
- The mouse wheel no longer takes the focus from another control
- A new view is visible from its first frame on. Before, the game flashed
  through for one frame when one UI scene replaced another
- A view stays visible while a tween or a container changes its size. It was
  blank until its next frame, so it disappeared during such an animation
- The game no longer gets the key or gamepad button with which a UI closes
  itself. With Escape, for example, the menu could open again at once
- A paused view stands still, and after the pause it goes on where it was. Its
  animations jumped ahead before, so a message could be gone at once
- A view shows changes while the game is paused. A button that paused the game
  looked pressed for the whole pause, and a view that was opened in a paused
  game stayed empty
- UI animations have the right speed in videos of Godot's Movie Maker mode
- Games can create views on several threads at the same time, for example while
  they load scenes in the background
- A click on a 3D panel takes the keyboard from the Godot control that has it.
  Before, what the player typed for the panel still went into that control
- When a text field or the 2D UI takes the focus from a 3D panel, the caret of
  the panel stops blinking. The panel also no longer gets the keys that the UI
  does not use
- A 3D panel can close itself with a click or a key without an error in the log
- Closing a 3D panel while a mouse button is down no longer clicks the button
  under the mouse
- Hot reload also brings up a page that had an error when the game started
- A game closes even if the player quits soon after the start. Before, it could
  freeze, because Godot waits forever when shaders still have to be compiled
- On Linux, the UI starts even if other programs use up all file watchers. Only
  hot reload does not work then. Before, the first view stayed empty
- The error for a page that cannot be loaded names the reason. It always said
  that the file was not found
- A view without a `Xaml` file logs a warning instead of an error, because the
  game can set it later

## 1.0.0-beta.1

The first beta of 1.0. It includes the changes of 0.11.0, which was never
released on its own.

### Upgrading from 0.10

- The addon requires .NET 10, and the project itself uses Godot 4.8. A Godot 4.7
  project can use the addon after you set its `TargetFramework` to `net10.0`
- The release archive puts everything in `addons/noesisgui/`, including the
  README, changelog, and license
- Clicks on empty areas of a view now reach the game. Give an element
  `Background="Transparent"` to catch them, as in WPF
- The mouse wheel scrolls three lines per notch, the Windows default. It
  scrolled almost five times as far before
- Text without a `FontFamily` uses PT Root UI, the font of the Noesis theme. It
  was Arial on Windows and a system font on Linux. Set `TextElement.FontFamily`
  on the root element to choose another one
- `NoesisInputMapper.Forward` handles pointer events only and takes a scale
  instead of a source control. `OffscreenGLBackend` is no longer public

### Rendering

- With the Forward+ and Mobile renderers, Noesis now draws with Godot's own
  graphics device, straight into the texture that Godot shows: Vulkan on Windows
  and Linux, Direct3D 12 on Windows, and Metal on macOS, which nobody has tested
  on a real Mac yet. Before, every new frame was copied through the CPU.
  OpenGL is still there for the Compatibility renderer and as the fallback
- This replaces the Vulkan/OpenGL interop, which waited for a change in Godot
- The edges of shapes are smooth
- A view fades out with `Modulate`. It glowed instead
- Half transparent colors look like in Godot's own controls and materials. They
  were too dark on 3D panels and in viewports with HDR 2D
- Fog and reflections no longer show where a 3D panel is empty
- Fixed crashes and corrupted pictures in other views when one view closes
- Fixed the Compatibility renderer on Linux with X11. With X11 and with Wayland,
  it now draws without a copy through the CPU, as on Windows
- With the Compatibility renderer, textures and viewports that an event handler
  of the UI creates for the game no longer show a wrong picture
- The OpenGL fallback on Linux works without an X server
- A frame is drawn only when the UI changed, so an idle view costs next to
  nothing. `RequestRedraw()` still forces a frame
- Added `RenderingStatus` to `NoesisView` and `NoesisView3D`. It names the
  render path of a view and says why that path was chosen; the same text is
  logged once per view
- Exceptions in event handlers, converters and bindings show up in the log.
  They used to disappear
- A UI can close or replace its own view, for example when an animation ends
- Chinese, Japanese and Korean characters come from the fonts of the system when
  the font of the text does not have them. macOS has its own list of fonts; the
  old one named only fonts that a Mac does not have

### Input and layout

- The UI is rendered at its size on screen, so it stays sharp and receives
  clicks in the right place with the `canvas_items` stretch mode
- Keys and gamepad buttons that the UI does not use reach the game
- The D-pad and left stick no longer move the focus twice
- Hover effects end when the mouse leaves the view
- A button in the middle of a new view no longer looks hovered before the mouse
  has moved. This happened when the view got its size after it was added, for
  example from a container
- Keys and mouse buttons no longer stay pressed in the UI when the window loses
  the focus, the game is paused, or the view is hidden while they are down.
  Before, the UI took every key for Alt plus that key after an Alt+Tab
- Added `Focusable`, for views that should never take the keyboard
- Copy, cut and paste work in text boxes on Linux
- Web and mail links in the UI open in the browser and the mail program
- A view that is moved in the scene tree, or removed and added again, loads its
  XAML again instead of staying blank
- `Material` set in the scene is no longer replaced

### XAML files

- Full paths such as `res://UI/Main.xaml` work in exported games and on Linux.
  XAML, images and fonts were not found there when the first folder had a
  capital letter
- The first folder of a full path can have any name. A space, as in
  `res://Game UI/Main.xaml`, was an error
- Paths as WPF writes them, such as `/MyGame;component/Images/logo.png`, lead to
  the UI folder
- `Xaml` has a file dialog in the inspector
- Hot reload updates styles and other dictionaries in every view that uses them,
  whatever kind of path the XAML has for them
- A missing XAML file is logged with the name of the node that needs it

### Exports

- The Noesis license is copied into exported games, and the export dialog warns
  when there is none. Environment variables and `override.cfg` used to work only
  in the editor, so exported games ran as a trial
- Images and fonts are exported automatically when they are in the UI folder or a
  XAML file names them. Exported games could not find them, even with the include
  filter that the README suggested
- The UI is also there when only selected scenes are exported
- Fixed exported games that sometimes started without one of their pages. It
  depended on when the garbage collector ran
- Release exports no longer open the network port of the Noesis Inspector

### Project

- NoesisGUI 4.0 works as well as 3.2. It needs the package `Noesis.GUI`
  4.0.1.18263, because 4.0.1 has a bug
- CI runs the addon in Godot on Linux with Vulkan, OpenGL, and headless, on
  Windows with Direct3D 12, and on macOS with Metal. It compares a page with
  every brush, effect, and blend mode to the picture that Noesis's own OpenGL
  renderer draws
- Versions with a suffix such as `-beta.1` are published as prereleases, after
  all checks pass

## 0.10.1 - Test foundation

- Added a standalone xUnit suite for `res://` path normalization and
  Godot-to-Noesis keyboard/gamepad mappings
- Added an opt-in Godot lifecycle smoke scene covering view creation,
  rendering, resize, XAML reload, and disposal
- Fixed `NoesisView` retaining its last render texture after leaving the scene tree
- CI now builds the solution and runs the pure .NET tests on Windows and
  Linux; smoke-test code remains Debug-only and is excluded from export
  assemblies
- Tag releases now publish the matching changelog section and fail when the
  tag, plugin version, or changelog entry disagree

## 0.10.0 - Stability hardening

- Made view initialization, XAML reload, renderer shutdown, and backend
  disposal transactional and failure-safe
- Preserved activation and the last valid view across hot reloads, with safer
  watcher and callback cleanup
- Hardened `res://` URI normalization so absolute Godot resource paths keep
  their full path and casing
- Removed the extra CPU row-flip copy from Windows and Linux readback backends
  and tightened GL/EGL context, resize, and cleanup handling
- Improved world-space input capture, cursor reset, edge clamping, and
  teardown behavior

## 0.9.2

- Release infrastructure: MIT LICENSE, this changelog, CI build checks
  (Windows + Linux), tag-triggered addon packaging
- Vulkan interop: capability is probed before any GL/Noesis objects are
  created; unsupported devices log one informative line instead of a
  per-view warning (and no longer risk side effects on the fallback backend)
- Fixed theme font loading: embedded font manifest names are recorded at
  enumeration instead of reconstructed (PT Root UI now actually loads -
  previously silently substituted by system fonts since 0.4)
- Platform-aware font fallbacks (Noto/DejaVu/Liberation on Linux)
- Documentation sync

## 0.9-0.9.1 - Vulkan zero-copy interop (engine-gated)

- `VkSharedGLBackend` + `VulkanInterop`: allocates an exportable VkImage on
  Godot's own Vulkan device, imports the memory into a private GL context
  (`GL_EXT_memory_object_win32`), Noesis renders into it, Godot samples it via
  `TextureCreateFromExtension` + `Texture2DRD` - zero copies
- Currently inactive on stock Godot: the device lacks
  `VK_KHR_external_memory_win32` (see godot-proposals #15210); automatic
  fallback to readback

## 0.8 - Linux support

- `EglOffscreenBackend`: headless EGL pbuffer readback, works under every
  Godot renderer on X11 and Wayland (dual EGL/GLX context save-restore)
- Platform-aware backend selection; clear error on unsupported platforms

## 0.7 - Zero-copy rendering (Compatibility)

- `INoesisRenderBackend` abstraction
- `SharedGLBackend`: GL context shared with Godot's via wglShareLists renders
  straight into a Godot-owned texture (no per-frame CPU copy)
- Automatic fallback to readback (Forward+, threaded GL, init failure)

## 0.6 - Editor & UX polish

- On-screen overlay for invalid XAML during hot-reload
- Mouse cursor forwarding (I-beam over text, hand over links; hover-scoped in 3D)
- Gamepad navigation (D-pad focus, accept/cancel, paging)
- Tools menu: "Open Selected XAML in Noesis Studio"
- Hot-reload detects Noesis's lenient parser errors via the log channel

## 0.5 - World-space UI

- `NoesisViewHost`: shared view lifecycle core
- `NoesisView3D`: XAML on 3D quads with ray-picked mouse input and
  keyboard-focus ownership

## 0.4 - Official theme

- `Noesis.App.Theme` integration: embedded theme XAML + fonts resolved
  through the providers; `noesis_gui/theme/xaml` setting
- Themed showcase example (TextBox, Slider, ComboBox, ScrollViewer, ProgressBar)

## 0.3 - Hardening

- View activation wired to focus (caret, selection visuals)
- Container-friendly sizing (ExpandMode fix)
- Hot-reload parse validation keeps the last good view on broken saves
- Verified: both renderers, export builds, input/focus/resize

## 0.2 - XAML dev workflow

- Runtime hot-reload (file watcher + in-place view rebuild, ViewModel preserved)
- `.xaml` import plugin: FileSystem dock visibility + automatic export inclusion

## 0.1 - First light

- First known NoesisGUI <-> Godot integration: XAML rendering, MVVM data
  binding, input forwarding, res:// resource providers, offscreen GL readback
