#nullable disable
using System;
using Godot;

namespace NoesisGodot;

/// <summary>
/// Translates Godot pointer events into Noesis view input. Positions from _GuiInput are in Control-local units; a Noesis view expects
/// pixels of its surface, so they are multiplied by the scale the view is rendered at. Keys and gamepads go through NoesisKeyRouter.
/// </summary>
internal static class NoesisInputMapper
{
    private const float WheelUnitsPerPixel = 120f / 48f; // Noesis moves its content by 48 pixels for one notch of the mouse wheel

    /// <summary>A Mac has Cmd and Option where the other systems have Ctrl. The tests turn this on to check it everywhere.</summary>
    internal static bool HasMacKeyboard { get; set; } = OperatingSystem.IsMacOS();

    /// <returns>true if the event was forwarded (caller should AcceptEvent()).</returns>
    public static bool Forward(Noesis.View view, InputEvent e, float scale = 1f)
    {
        switch (e)
        {
            case InputEventMouseMotion motion:
            {
                Vector2I p = ToSurface(motion.Position, scale);
                view.MouseMove(p.X, p.Y);
                return true;
            }

            case InputEventMouseButton button:
            {
                Vector2I p = ToSurface(button.Position, scale);
                if (ForwardWheel(view, button, p))
                {
                    return true;
                }

                Noesis.MouseButton nsButton = button.ButtonIndex switch
                {
                    MouseButton.Left => Noesis.MouseButton.Left,
                    MouseButton.Right => Noesis.MouseButton.Right,
                    MouseButton.Middle => Noesis.MouseButton.Middle,
                    MouseButton.Xbutton1 => Noesis.MouseButton.XButton1,
                    MouseButton.Xbutton2 => Noesis.MouseButton.XButton2,
                    _ => Noesis.MouseButton.Left,
                };

                if (button.Pressed)
                {
                    if (button.DoubleClick)
                    {
                        view.MouseDoubleClick(p.X, p.Y, nsButton);
                    }
                    else
                    {
                        view.MouseButtonDown(p.X, p.Y, nsButton);
                    }
                }
                else
                {
                    view.MouseButtonUp(p.X, p.Y, nsButton);
                }

                return true;
            }

            case InputEventScreenTouch touch:
            {
                Vector2I p = ToSurface(touch.Position, scale);
                if (touch.Pressed)
                {
                    view.TouchDown(p.X, p.Y, (ulong) touch.Index);
                }
                else
                {
                    view.TouchUp(p.X, p.Y, (ulong) touch.Index);
                }

                return true;
            }

            case InputEventScreenDrag drag:
            {
                Vector2I p = ToSurface(drag.Position, scale);
                view.TouchMove(p.X, p.Y, (ulong) drag.Index);
                return true;
            }

            case InputEventPanGesture pan:
                Pan(view, pan, ToSurface(pan.Position, scale));
                return true;
        }

        return false;
    }

    /// <summary>Whether the player clicks or taps, and does not just turn the mouse wheel.</summary>
    internal static bool IsPress(InputEvent e) => e switch
    {
        InputEventMouseButton button => button.Pressed && button.ButtonIndex is not (MouseButton.WheelUp or MouseButton.WheelDown or MouseButton.WheelLeft or MouseButton.WheelRight),
        InputEventScreenTouch touch => touch.Pressed,
        _ => false,
    };

    /// <summary>
    /// Godot sends a touch also as a mouse event, and with 'emulate_touch_from_mouse' a mouse event also as a touch. Returns true for such a mouse
    /// event. The UI must not get it, because a tap would open a drop-down and close it again.
    /// </summary>
    internal static bool IsAlsoTouch(InputEvent e) =>
        (e is InputEventMouseButton { ButtonIndex: MouseButton.Left } || e is InputEventMouseMotion motion && motion.ButtonMask.HasFlag(MouseButtonMask.Left)) &&
        (e.Device == InputEvent.DeviceIdEmulation || Input.EmulateTouchFromMouse);

    /// <summary>Scrolls with two fingers on a trackpad. macOS and Wayland report that as a gesture, the other systems as a mouse wheel.</summary>
    internal static void Pan(Noesis.View view, InputEventPanGesture pan, Vector2I position)
    {
        ScrollVertically(view, position, -pan.Delta.Y * WheelUnitsPerPixel);
        ScrollHorizontally(view, position, pan.Delta.X * WheelUnitsPerPixel);
    }

    /// <summary>Forwards wheel buttons as standard 120-unit notches. Returns false for other mouse buttons.</summary>
    internal static bool ForwardWheel(Noesis.View view, InputEventMouseButton button, Vector2I position)
    {
        float delta = WheelDelta(button);
        switch (button.ButtonIndex)
        {
            case MouseButton.WheelUp:
                if (button.Pressed) ScrollVertically(view, position, delta);
                return true;
            case MouseButton.WheelDown:
                if (button.Pressed) ScrollVertically(view, position, -delta);
                return true;
            case MouseButton.WheelLeft:
                if (button.Pressed) ScrollHorizontally(view, position, -delta);
                return true;
            case MouseButton.WheelRight:
                if (button.Pressed) ScrollHorizontally(view, position, delta);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Moves the pointer off the view, so nothing stays highlighted after the mouse left.</summary>
    internal static void MouseLeave(Noesis.View view) => view.MouseMove(-100000, -100000);

    internal static Vector2I ToSurface(Vector2 position, float scale) => (Vector2I) (position * scale).Floor();

    /// <summary>Standard 120-unit wheel notch, scaled by a precision-scroll factor.</summary>
    private static float WheelDelta(InputEventMouseButton b) => 120f * (b.Factor > 0f ? b.Factor : 1f);

    private static void ScrollVertically(Noesis.View view, Vector2I position, float units)
    {
        if (Mathf.RoundToInt(units) is var delta and not 0)
        {
            view.MouseWheel(position.X, position.Y, delta);
            view.Content.UpdateLayout(); // Noesis 3.2 scrolls once per layout, so of several steps in a frame it would do only one
        }
    }

    private static void ScrollHorizontally(Noesis.View view, Vector2I position, float units)
    {
        if (Mathf.RoundToInt(units) is var delta and not 0)
        {
            view.MouseHWheel(position.X, position.Y, delta);
            view.Content.UpdateLayout();
        }
    }

    /// <summary>Noesis cursor request → Godot cursor shape. NOTE: 3.2 managed passes a Cursor object with a Type property; if your
    /// SDK version passes the enum directly, switch on 'cursor' instead.</summary>
    public static Control.CursorShape MapCursor(Noesis.Cursor cursor) => cursor.Type switch
    {
        Noesis.CursorType.IBeam => Control.CursorShape.Ibeam,
        Noesis.CursorType.Hand => Control.CursorShape.PointingHand,
        Noesis.CursorType.SizeWE => Control.CursorShape.Hsize,
        Noesis.CursorType.SizeNS => Control.CursorShape.Vsize,
        Noesis.CursorType.SizeNWSE => Control.CursorShape.Fdiagsize,
        Noesis.CursorType.SizeNESW => Control.CursorShape.Bdiagsize,
        Noesis.CursorType.SizeAll => Control.CursorShape.Move,
        Noesis.CursorType.Wait => Control.CursorShape.Wait,
        Noesis.CursorType.AppStarting => Control.CursorShape.Busy,
        Noesis.CursorType.Cross => Control.CursorShape.Cross,
        Noesis.CursorType.Help => Control.CursorShape.Help,
        Noesis.CursorType.No => Control.CursorShape.Forbidden,
        _ => Control.CursorShape.Arrow,
    };

    /// <summary>Godot joypad button → Noesis gamepad key (drives keyboard-style navigation: focus movement, accept/cancel, paging).</summary>
    public static Noesis.Key MapJoyButton(JoyButton button) => button switch
    {
        JoyButton.A => Noesis.Key.GamepadAccept,
        JoyButton.B => Noesis.Key.GamepadCancel,
        JoyButton.X => Noesis.Key.GamepadContext1,
        JoyButton.Y => Noesis.Key.GamepadContext2,
        JoyButton.DpadUp => Noesis.Key.GamepadUp,
        JoyButton.DpadDown => Noesis.Key.GamepadDown,
        JoyButton.DpadLeft => Noesis.Key.GamepadLeft,
        JoyButton.DpadRight => Noesis.Key.GamepadRight,
        JoyButton.LeftShoulder => Noesis.Key.GamepadPageLeft,
        JoyButton.RightShoulder => Noesis.Key.GamepadPageRight,
        JoyButton.Start => Noesis.Key.GamepadMenu,
        JoyButton.Back => Noesis.Key.GamepadView,
        _ => Noesis.Key.None,
    };

    /// <summary>
    /// The shortcuts for text on a Mac, with the keys that Noesis has for them: Option moves the caret by words, Cmd moves it to the ends of the
    /// line, and Cmd+Shift+Z brings back what Cmd+Z took away.
    /// </summary>
    public static (Noesis.Key Key, bool Ctrl, bool Shift) MapMacShortcut(Noesis.Key key, bool cmd, bool option, bool ctrl, bool shift) => key switch
    {
        Noesis.Key.Left when cmd => (Noesis.Key.Home, false, shift),
        Noesis.Key.Right when cmd => (Noesis.Key.End, false, shift),
        Noesis.Key.Z when cmd && shift => (Noesis.Key.Y, true, false),
        Noesis.Key.Left or Noesis.Key.Right or Noesis.Key.Back or Noesis.Key.Delete when option => (key, true, shift),
        _ => (key, cmd || ctrl, shift),
    };

    public static Noesis.Key MapKey(Key key) => key switch
    {
        Key.Escape => Noesis.Key.Escape,
        Key.Tab => Noesis.Key.Tab,
        Key.Backspace => Noesis.Key.Back,
        Key.Enter => Noesis.Key.Enter,
        Key.KpEnter => Noesis.Key.Enter,
        Key.Insert => Noesis.Key.Insert,
        Key.Delete => Noesis.Key.Delete,
        Key.Pause => Noesis.Key.Pause,
        Key.Home => Noesis.Key.Home,
        Key.End => Noesis.Key.End,
        Key.Left => Noesis.Key.Left,
        Key.Up => Noesis.Key.Up,
        Key.Right => Noesis.Key.Right,
        Key.Down => Noesis.Key.Down,
        Key.Pageup => Noesis.Key.PageUp,
        Key.Pagedown => Noesis.Key.PageDown,
        Key.Shift => Noesis.Key.LeftShift,
        Key.Ctrl => Noesis.Key.LeftCtrl,
        Key.Meta when HasMacKeyboard => Noesis.Key.LeftCtrl, // Cmd+C, Cmd+A and so on
        Key.Alt => Noesis.Key.LeftAlt,
        Key.Capslock => Noesis.Key.CapsLock,
        Key.Numlock => Noesis.Key.NumLock,
        Key.Scrolllock => Noesis.Key.Scroll,
        Key.Space => Noesis.Key.Space,
        Key.Apostrophe => Noesis.Key.OemQuotes,
        Key.Comma => Noesis.Key.OemComma,
        Key.Minus => Noesis.Key.OemMinus,
        Key.Period => Noesis.Key.OemPeriod,
        Key.Slash => Noesis.Key.OemQuestion,
        Key.Semicolon => Noesis.Key.OemSemicolon,
        Key.Equal => Noesis.Key.OemPlus,
        Key.Bracketleft => Noesis.Key.OemOpenBrackets,
        Key.Backslash => Noesis.Key.OemBackslash,
        Key.Bracketright => Noesis.Key.OemCloseBrackets,
        Key.Quoteleft => Noesis.Key.OemTilde,

        Key.Key0 => Noesis.Key.D0,
        Key.Key1 => Noesis.Key.D1,
        Key.Key2 => Noesis.Key.D2,
        Key.Key3 => Noesis.Key.D3,
        Key.Key4 => Noesis.Key.D4,
        Key.Key5 => Noesis.Key.D5,
        Key.Key6 => Noesis.Key.D6,
        Key.Key7 => Noesis.Key.D7,
        Key.Key8 => Noesis.Key.D8,
        Key.Key9 => Noesis.Key.D9,

        Key.A => Noesis.Key.A,
        Key.B => Noesis.Key.B,
        Key.C => Noesis.Key.C,
        Key.D => Noesis.Key.D,
        Key.E => Noesis.Key.E,
        Key.F => Noesis.Key.F,
        Key.G => Noesis.Key.G,
        Key.H => Noesis.Key.H,
        Key.I => Noesis.Key.I,
        Key.J => Noesis.Key.J,
        Key.K => Noesis.Key.K,
        Key.L => Noesis.Key.L,
        Key.M => Noesis.Key.M,
        Key.N => Noesis.Key.N,
        Key.O => Noesis.Key.O,
        Key.P => Noesis.Key.P,
        Key.Q => Noesis.Key.Q,
        Key.R => Noesis.Key.R,
        Key.S => Noesis.Key.S,
        Key.T => Noesis.Key.T,
        Key.U => Noesis.Key.U,
        Key.V => Noesis.Key.V,
        Key.W => Noesis.Key.W,
        Key.X => Noesis.Key.X,
        Key.Y => Noesis.Key.Y,
        Key.Z => Noesis.Key.Z,

        Key.Kp0 => Noesis.Key.NumPad0,
        Key.Kp1 => Noesis.Key.NumPad1,
        Key.Kp2 => Noesis.Key.NumPad2,
        Key.Kp3 => Noesis.Key.NumPad3,
        Key.Kp4 => Noesis.Key.NumPad4,
        Key.Kp5 => Noesis.Key.NumPad5,
        Key.Kp6 => Noesis.Key.NumPad6,
        Key.Kp7 => Noesis.Key.NumPad7,
        Key.Kp8 => Noesis.Key.NumPad8,
        Key.Kp9 => Noesis.Key.NumPad9,
        Key.KpMultiply => Noesis.Key.Multiply,
        Key.KpAdd => Noesis.Key.Add,
        Key.KpSubtract => Noesis.Key.Subtract,
        Key.KpDivide => Noesis.Key.Divide,
        Key.KpPeriod => Noesis.Key.Decimal,

        Key.F1 => Noesis.Key.F1,
        Key.F2 => Noesis.Key.F2,
        Key.F3 => Noesis.Key.F3,
        Key.F4 => Noesis.Key.F4,
        Key.F5 => Noesis.Key.F5,
        Key.F6 => Noesis.Key.F6,
        Key.F7 => Noesis.Key.F7,
        Key.F8 => Noesis.Key.F8,
        Key.F9 => Noesis.Key.F9,
        Key.F10 => Noesis.Key.F10,
        Key.F11 => Noesis.Key.F11,
        Key.F12 => Noesis.Key.F12,

        _ => Noesis.Key.None,
    };
}
