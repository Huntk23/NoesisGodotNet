#nullable disable
using System;
using System.Text;
using Godot;

namespace NoesisGodot;

/// <summary>Copy, cut and paste in text boxes on Linux and macOS. Noesis has no clipboard on Linux, and on a Mac it does not know Cmd.</summary>
internal static class NoesisClipboard
{
    /// <summary>Returns false when the key is not one of these shortcuts or no text box has the focus.</summary>
    public static bool HandleKey(Noesis.View view, InputEventKey key)
    {
        if (OperatingSystem.IsWindows() || !DisplayServer.HasFeature(DisplayServer.Feature.Clipboard))
        {
            return false;
        }

        bool cut = key.IsAction("ui_cut", true);
        bool copy = cut || key.IsAction("ui_copy", true);
        if (!copy && !key.IsAction("ui_paste", true))
        {
            return false;
        }

        switch (view.Content.Keyboard.FocusedElement)
        {
            case Noesis.TextBox box when copy:
                Copy(box, cut && !box.IsReadOnly);
                return true;

            case Noesis.TextBox box:
                Paste(box);
                return true;

            case Noesis.PasswordBox when !copy:
                foreach (Rune rune in DisplayServer.ClipboardGet().EnumerateRunes())
                {
                    view.Char((uint) rune.Value);
                }

                return true;

            default:
                return false;
        }
    }

    private static void Copy(Noesis.TextBox box, bool cut)
    {
        if (box.SelectionLength == 0)
        {
            return;
        }

        DisplayServer.ClipboardSet(box.SelectedText);
        if (cut)
        {
            box.SelectedText = "";
        }
    }

    private static void Paste(Noesis.TextBox box)
    {
        string text = DisplayServer.ClipboardGet();
        if (box.IsReadOnly || text.Length == 0)
        {
            return;
        }

        if (!box.AcceptsReturn)
        {
            text = text.Split('\n')[0].TrimEnd('\r'); // like WPF
        }

        box.SelectedText = text;
        box.Select(box.SelectionStart + box.SelectionLength, 0);
    }
}
