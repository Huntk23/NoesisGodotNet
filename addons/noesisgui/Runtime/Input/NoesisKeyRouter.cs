#nullable disable
using System.Collections.Generic;
using Godot;

namespace NoesisGodot;

/// <summary>
/// Sends keyboard and gamepad input to a Noesis view and reports whether the UI used it, so everything else still reaches the game.
/// View.KeyDown cannot answer that on its own: it returns true for every key as soon as a XAML element has keyboard focus.
/// </summary>
internal sealed class NoesisKeyRouter
{
    // Same actions and directions as Godot's own focus navigation.
    private static readonly (StringName Action, Noesis.Key Key)[] StickNavigation =
    [
        ("ui_left", Noesis.Key.GamepadLeft),
        ("ui_right", Noesis.Key.GamepadRight),
        ("ui_up", Noesis.Key.GamepadUp),
        ("ui_down", Noesis.Key.GamepadDown),
    ];

    private static bool _observingKeyDown;
    private static bool _keyDownRaised;
    private static bool _keyDownHandled;

    private readonly HashSet<Noesis.Key> _usedKeys = [];

    public NoesisInputMethod InputMethod { get; } = new();

    /// <summary>Forwards key, text and gamepad events. Returns false for keys the UI did not use and for all other events.</summary>
    public bool Forward(Noesis.View view, InputEvent @event)
    {
        switch (@event)
        {
            case InputEventKey key:
            {
                Noesis.Key nsKey = NoesisInputMapper.MapKey(key.Keycode);
                if (!key.Pressed)
                {
                    return KeyUp(view, nsKey);
                }

                if (NoesisClipboard.HandleKey(view, key))
                {
                    _usedKeys.Add(nsKey);
                    return true;
                }

                bool isMacText = NoesisInputMapper.HasMacKeyboard && view.Content.Keyboard.FocusedElement is Noesis.TextBox or Noesis.PasswordBox;
                bool used = isMacText ? MacKeyDown(view, nsKey, key) : KeyDown(view, nsKey);

                // Text input (TextBox etc.). On a Mac, Cmd+A comes with an 'a' that nobody wants to type.
                if (key.Unicode != 0 && !(isMacText && key.MetaPressed) && InputMethod.Type(view, (uint) key.Unicode))
                {
                    _usedKeys.Add(nsKey);
                    used = true;
                }

                return used;
            }

            case InputEventJoypadButton button:
            {
                Noesis.Key nsKey = NoesisInputMapper.MapJoyButton(button.ButtonIndex);
                return button.Pressed ? KeyDown(view, nsKey) : KeyUp(view, nsKey);
            }

            case InputEventJoypadMotion:
            {
                foreach ((StringName action, Noesis.Key nsKey) in StickNavigation)
                {
                    // One step per push of the stick, like Godot's own focus navigation.
                    if (@event.IsActionPressed(action) && Input.IsActionJustPressed(action))
                    {
                        bool used = KeyDown(view, nsKey);
                        KeyUp(view, nsKey);
                        return used;
                    }
                }

                return false;
            }

            default:
                return false;
        }
    }

    /// <summary>Forgets keys that are still held, and turns the input method off, for example because the view lost the focus.</summary>
    public void Reset()
    {
        _usedKeys.Clear();
        InputMethod.Close();
    }

    private bool KeyDown(Noesis.View view, Noesis.Key key)
    {
        if (key == Noesis.Key.None)
        {
            return false;
        }

        ObserveKeyDown();
        Noesis.Keyboard keyboard = view.Content.Keyboard;
        Noesis.UIElement focusedBefore = keyboard.FocusedElement;
        _keyDownRaised = false;
        _keyDownHandled = false;

        // Without a KeyDown event Noesis used the key itself, for example to open a drop-down or to focus the first element.
        bool used = view.KeyDown(key) && (!_keyDownRaised || _keyDownHandled || !Equals(focusedBefore, keyboard.FocusedElement));
        if (used)
        {
            _usedKeys.Add(key);
        }

        return used;
    }

    /// <summary>Presses the keys that Noesis has for a shortcut of the Mac, and then goes back to those that the player holds.</summary>
    private bool MacKeyDown(Noesis.View view, Noesis.Key key, InputEventKey e)
    {
        bool ctrlIsDown = e.MetaPressed || e.CtrlPressed; // MapKey() makes both of them Ctrl
        (Noesis.Key shortcut, bool ctrl, bool shift) = NoesisInputMapper.MapMacShortcut(key, e.MetaPressed, e.AltPressed, e.CtrlPressed, e.ShiftPressed);
        ChangeKey(view, Noesis.Key.LeftCtrl, ctrlIsDown, ctrl);
        ChangeKey(view, Noesis.Key.LeftShift, e.ShiftPressed, shift);
        bool used = KeyDown(view, shortcut);
        if (shortcut != key)
        {
            KeyUp(view, shortcut);
            if (used)
            {
                _usedKeys.Add(key);
            }
        }

        ChangeKey(view, Noesis.Key.LeftCtrl, ctrl, ctrlIsDown);
        ChangeKey(view, Noesis.Key.LeftShift, shift, e.ShiftPressed);
        return used;

        static void ChangeKey(Noesis.View view, Noesis.Key key, bool isDown, bool down)
        {
            if (down && !isDown)
            {
                view.KeyDown(key);
            }
            else if (isDown && !down)
            {
                view.KeyUp(key);
            }
        }
    }

    private bool KeyUp(Noesis.View view, Noesis.Key key)
    {
        if (key == Noesis.Key.None)
        {
            return false;
        }

        bool used = view.KeyUp(key);
        return _usedKeys.Remove(key) || used; // the game must not see the release of a key press it never got
    }

    private static void ObserveKeyDown()
    {
        if (_observingKeyDown)
        {
            return;
        }

        _observingKeyDown = true;
        // Called for each element the event passes, handled or not. The last call comes from the topmost element and has the final result.
        Noesis.EventManager.RegisterClassHandler(typeof(Noesis.FrameworkElement), Noesis.UIElement.KeyDownEvent, new Noesis.KeyEventHandler((_, args) =>
        {
            _keyDownRaised = true;
            _keyDownHandled = args.Handled;
        }), true);
    }
}
