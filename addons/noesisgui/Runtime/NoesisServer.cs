#nullable disable
#if !NET10_0_OR_GREATER
#error NoesisGodotNet needs .NET 10. Set TargetFramework to net10.0 in your project file.
#endif

using System;
using System.Threading;
using Godot;

namespace NoesisGodot;

/// <summary>
/// Global NoesisGUI initialization: license, log routing, resource providers. Called lazily by the first NoesisView; safe to call multiple times.
/// </summary>
public static class NoesisServer
{
    private static readonly Lock Lock = new();
    private static bool _initialized;
    private static GodotXamlProvider _xamlProvider;

    /// <summary>Whether Noesis runs. It is false until the first view starts or EnsureInitialized() is called.</summary>
    public static bool IsInitialized
    {
        get
        {
            lock (Lock) return _initialized;
        }
    }

    /// <summary>
    /// Starts Noesis unless it runs already. A view does this itself. Call it if your code creates controls or parses XAML before the first
    /// view, for example in an autoload. A control that is created before Noesis runs crashes the game.
    /// </summary>
    public static void EnsureInitialized()
    {
        lock (Lock)
        {
            if (_initialized)
            {
                return;
            }

            // License -------------------------------------------------
            NoesisLicense license = NoesisLicense.Find();
            if (!license.IsComplete)
            {
                GD.PushWarning("[NoesisGUI] No license configured. Set 'noesis_gui/license/name' and " + "'noesis_gui/license/key' in Project Settings, or the NOESIS_LICENSE_NAME / " +
                               "NOESIS_LICENSE_KEY environment variables. Noesis will run in evaluation mode " + "or refuse to start depending on SDK build.");
            }

            // Logging -------------------------------------------------
            Noesis.Log.SetLogCallback((level, channel, message) =>
            {
                switch (level)
                {
                    case Noesis.LogLevel.Error:
                        // Tracked so hot-reload can detect lenient parse errors: Noesis logs (not throws) on e.g., a malformed tag and
                        // returns a truncated tree.
                        LogErrorCount++;
                        LastLogError = message;
                        GD.PushError($"[Noesis] {message}");
                        break;
                    case Noesis.LogLevel.Warning:
                        GD.PushWarning($"[Noesis] {message}");
                        break;
                    default:
                        GD.Print($"[Noesis:{channel}] {message}");
                        break;
                }
            });

            // Exceptions in .NET code that Noesis calls (event handlers, converters, bindings) do not reach the caller. Without this they are lost.
            Noesis.Error.SetUnhandledCallback(exception => GD.PushError($"[NoesisGUI] {exception}"));

            if (!OS.IsDebugBuild())
            {
                // Both are development tools. The Inspector opens a network port that anyone on the player's network could connect to.
                Noesis.GUI.DisableInspector();
                Noesis.GUI.DisableHotReload();
            }

            Noesis.GUI.SetLicense(license.Name ?? "", license.Key ?? "");
            Noesis.GUI.Init();

            // Resource providers ---------------------------------------
            // All XAML/image/font URIs resolve against res:// paths, so assets live inside the Godot project and ship in the PCK.
            // Without this, .NET rejects a full path when its first folder could not be the name of a web server, for example "res://Game UI/".
            if (!UriParser.IsKnownScheme("res"))
            {
                UriParser.Register(new GenericUriParser(GenericUriParserOptions.GenericAuthority | GenericUriParserOptions.AllowEmptyAuthority), "res", -1);
            }

            _xamlProvider = new GodotXamlProvider();
            Noesis.GUI.SetXamlProvider(_xamlProvider);
            Noesis.GUI.SetTextureProvider(new GodotTextureProvider());
            Noesis.GUI.SetFontProvider(new GodotFontProvider());

            // Cursor forwarding: the UI tells us which mouse cursor it wants (I-beam over text boxes, hand over hyperlinks); the owning host
            // routes it to its Godot node.
            Noesis.GUI.SetCursorCallback((view, cursor) => { NoesisHotReload.FindByView(view)?.NotifyCursor(NoesisInputMapper.MapCursor(cursor)); });

            // Web and mail links in the UI open outside of the game. Any other kind of link could start a program, which matters when the UI shows
            // text from other players.
            Noesis.GUI.SetOpenUrlCallback(url =>
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) && uri.Scheme is "http" or "https" or "mailto")
                {
                    OS.ShellOpen(uri.AbsoluteUri);
                }
                else
                {
                    GD.PushWarning($"[NoesisGUI] The link '{url}' was not opened. Only http, https and mailto links are.");
                }
            });

            // Theme: implicit styles/templates for all controls. Without one, untemplated controls render as Noesis's pink fallback.
            // Default is the official theme embedded in Noesis.GUI.Extensions; set the project setting to "" to opt out, or point it at your own
            // ResourceDictionary (res:// paths work through the providers). Read directly (not GetSetting): an explicit EMPTY value means
            // "no theme", which GetSetting would override with the fallback.
            string theme = ProjectSettings.HasSetting("noesis_gui/theme/xaml") ? (string) ProjectSettings.GetSetting("noesis_gui/theme/xaml") : "Theme/NoesisTheme.DarkBlue.xaml";
            bool hasTheme = !string.IsNullOrEmpty(theme);
            Noesis.GUI.SetFontFallbacks(GetFontFallbacks(hasTheme));
            Noesis.GUI.SetFontDefaultProperties(15.0f, Noesis.FontWeight.Normal, Noesis.FontStretch.Normal, Noesis.FontStyle.Normal);
            if (hasTheme)
            {
                try
                {
                    Noesis.GUI.LoadApplicationResources(theme);
                }
                catch (Exception e)
                {
                    GD.PushWarning($"[NoesisGUI] Failed to load theme '{theme}': {e.Message}. " + "Controls without explicit templates will render pink.");
                }
            }

            _initialized = true;
            GD.Print("[NoesisGUI] Initialized.");
        }

        NoesisHotReload.Start(_xamlProvider);
        Callable.From(ListenForQuit).CallDeferred(); // this can be another thread, or too early for the scene tree
    }

    private static void ListenForQuit()
    {
        if (Engine.GetMainLoop() is SceneTree tree)
        {
            tree.Root.TreeExiting += WaitForBackgroundTasks;
        }
    }

    /// <summary>
    /// Godot 4.8 never ends when tasks are still waiting for a free thread while it closes (https://github.com/godotengine/godot/issues/126038).
    /// It compiles shaders in such tasks, also the ones of the views, so this happens to players who quit soon after the start. The task here is
    /// the last one, so nothing waits any more when it is done.
    /// </summary>
    private static void WaitForBackgroundTasks()
    {
        long task = WorkerThreadPool.AddTask(new Callable(Engine.Singleton, Engine.MethodName.GetFramesDrawn)); // does nothing
        ulong timeLimit = Time.GetTicksMsec() + 10_000; // a task of the game can occupy the thread forever
        while (!WorkerThreadPool.IsTaskCompleted(task) && Time.GetTicksMsec() < timeLimit)
        {
            OS.DelayMsec(1);
        }
    }

    /// <summary>
    /// The fonts for text without a FontFamily, and for characters that its font does not have. The first one comes with the theme. The others
    /// belong to the player's system, so every platform has its own. A character that none of them has shows as a box.
    /// </summary>
    private static string[] GetFontFallbacks(bool hasTheme)
    {
        string[] systemFonts = OS.GetName() switch
        {
            "Windows" => ["Arial", "Segoe UI Emoji", "Microsoft Sans Serif", "Microsoft YaHei", "Malgun Gothic"],
            "macOS" => ["Arial", "Arial Unicode MS"],
            _ => ["Noto Sans", "DejaVu Sans", "Liberation Sans", "Noto Color Emoji", "Noto Sans CJK SC", "Noto Sans CJK KR", "Noto Sans CJK JP"],
        };
        return hasTheme ? ["Theme/Fonts/#PT Root UI", .. systemFonts] : systemFonts;
    }

    internal static int LogErrorCount;
    internal static string LastLogError = "";

    internal static bool GetSettingBool(string name, bool fallback)
    {
        if (ProjectSettings.HasSetting(name))
        {
            return (bool) ProjectSettings.GetSetting(name);
        }

        return fallback;
    }

    internal static string GetSetting(string name, string fallback)
    {
        if (ProjectSettings.HasSetting(name))
        {
            string value = (string) ProjectSettings.GetSetting(name);
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return fallback;
    }
}
