#nullable disable
using System;
using System.Linq;
using Godot;

namespace NoesisGodot;

/// <summary>
/// Input methods (IME), to type Chinese, Japanese and Korean. On Linux, letters with accents need them as well. The input method of a window is
/// on while a text box has the keyboard. The word that the player composes is the selected text of the box, as in WPF. When the word is
/// finished, its characters arrive as key events, like those of a normal keyboard. A password box does not show words that are not finished.
/// </summary>
internal sealed class NoesisInputMethod
{
    private const ulong RefreshInterval = 500; // milliseconds

    private static readonly bool IsSupported = DisplayServer.HasFeature(DisplayServer.Feature.Ime);

    private int _window;
    private ulong _refreshTime;
    private bool _windowHasFocus = true;
    private Noesis.TextBox _box; // the player composes a word here
    private string _word;
    private string _replacedText;
    private int _start;
    private int _otherLength; // of the text around the word

    /// <summary>Returns the word that the player composes, or an empty text. The tests replace this.</summary>
    internal Func<string> ReadWord { get; set; } = () => IsSupported ? DisplayServer.ImeGetText() : "";

    /// <summary>Whether the input method of the window is on for this view.</summary>
    internal bool IsOpen { get; private set; }

    /// <summary>The caret, or the word that the player composes, in pixels of the window. The input method shows its own window next to it.</summary>
    internal Rect2I Line { get; private set; }

    /// <summary>Call this with every notification that the node gets.</summary>
    public void Notify(long notification)
    {
        if (notification == Node.NotificationWMWindowFocusOut)
        {
            _windowHasFocus = false;
        }
        else if (notification == Node.NotificationWMWindowFocusIn || notification == Node.NotificationEnterTree)
        {
            _windowHasFocus = true;
        }
    }

    /// <summary>
    /// Finds the caret, or the word that is being composed, in pixels of the view. Returns null if the player cannot type there. Call this in
    /// every frame, and Open() with the result.
    /// </summary>
    public Rect2? FindLine(Noesis.View view, bool hasKeyboard)
    {
        Noesis.FrameworkElement box = hasKeyboard && _windowHasFocus ? GetTextBox(view) ?? GetPasswordBox(view) : null;
        if (box == null || (_box != null && !Equals(_box, box)))
        {
            Close();
        }

        if (box == null)
        {
            return null;
        }

        EndChangedWord();
        if (box is Noesis.TextBox { TextView: { } text } textBox)
        {
            int start = textBox.SelectionStart;
            return ToRect(text, textBox.GetRangeBounds((uint) start, (uint) (start + textBox.SelectionLength)));
        }

        return ToRect(box, new Noesis.Rect(0f, 0f, box.ActualWidth, box.ActualHeight)); // a password, or a template without the usual parts
    }

    /// <summary>Turns the input method on. Its own window, for example with a list of characters, appears next to this line of text.</summary>
    /// <param name="line">In the coordinates of the viewport.</param>
    public void Open(Viewport viewport, Rect2 line)
    {
        Window window = viewport.GetWindow();
        // A SubViewport without a container can be anywhere. Godot would warn about that, so pretend that it is in the corner of the window.
        bool isElsewhere = viewport is SubViewport && viewport.GetParent() is not SubViewportContainer;
        Transform2D toWindow = isElsewhere ? window.GetScreenTransform() * viewport.GetFinalTransform() : viewport.GetScreenTransform();
        var windowLine = (Rect2I) (toWindow * line);

        // Godot's own text fields repeat this as well, with every blink of their caret. The system can ignore the first call, for example when
        // the window is just getting the focus, and another text field in the same window can turn the input method off.
        ulong time = Time.GetTicksMsec();
        bool refresh = !IsOpen || time >= _refreshTime;
        if (!refresh && windowLine == Line)
        {
            return;
        }

        IsOpen = true;
        Line = windowLine;
        _window = window.GetWindowId();
        if (!CanReachWindow())
        {
            return;
        }

        if (refresh)
        {
            _refreshTime = time + RefreshInterval;
            DisplayServer.WindowSetImeActive(true, _window);
        }

        SetPosition(new Vector2I(windowLine.Position.X, windowLine.End.Y), windowLine);
    }

    /// <summary>Turns the input method off. A word that is not finished stays in the text as it is.</summary>
    public void Close()
    {
        if (_box is { } box)
        {
            _box = null; // first, because the game can get events now
            box.EndComposition();
            if (IsWordSelected(box))
            {
                box.CaretIndex = _start + box.SelectionLength;
            }
        }

        if (IsOpen && CanReachWindow())
        {
            SetPosition(Vector2I.Zero, new Rect2I());
            DisplayServer.WindowSetImeActive(false, _window);
        }

        IsOpen = false;
    }

    /// <summary>Shows the word as it is now. Call this when the system has changed it.</summary>
    public void UpdateWord(Noesis.View view)
    {
        EndChangedWord();
        string word = IsOpen ? ReadWord() : ""; // otherwise the player types in another view or control
        if (word == "")
        {
            RemoveWord();
        }
        else if (_box == null || word != _word)
        {
            ShowWord(view, word);
        }
    }

    /// <summary>
    /// Types a character. Its order is not certain: the system can report the next word, or that there is none, before or after the characters
    /// of a finished word.
    /// </summary>
    public bool Type(Noesis.View view, uint character)
    {
        EndChangedWord();
        RemoveWord();
        bool used = view.Char(character);
        UpdateWord(view);
        return used;
    }

    private void ShowWord(Noesis.View view, string word)
    {
        Noesis.TextBox box = _box ?? GetTextBox(view);
        if (box == null)
        {
            return;
        }

        if (_box == null)
        {
            _replacedText = box.SelectedText;
            box.BeginComposition();
            _box = box;
        }

        _word = word;
        _start = box.SelectionStart;
        _otherLength = GetOtherLength(box);
        box.SelectedText = word;
        EndChangedWord();
    }

    /// <summary>Takes the word out of the text again. What it replaced is back and selected.</summary>
    private void RemoveWord()
    {
        if (_box is not { } box)
        {
            return;
        }

        _box = null; // first, because the game can get events now
        box.CancelComposition();
        if (box.SelectedText != _replacedText)
        {
            box.SelectedText = _replacedText; // Noesis 3.2
        }
    }

    /// <summary>The player can click somewhere else in the text, and the game can change it. Then the word is finished as it is.</summary>
    private void EndChangedWord()
    {
        if (_box != null && !IsWordSelected(_box))
        {
            Close(); // so that the system forgets the word as well
        }
    }

    private bool IsWordSelected(Noesis.TextBox box) => box.SelectionStart == _start && GetOtherLength(box) == _otherLength;

    private static int GetOtherLength(Noesis.TextBox box) => box.Text.Length - box.SelectedText.Length;

    private static Noesis.TextBox GetTextBox(Noesis.View view) => view.Content.Keyboard.FocusedElement is Noesis.TextBox { IsReadOnly: false } box ? box : null;

    /// <summary>
    /// Outside of Windows, a password with an accent needs the input method, too. So do the characters ^ and ~ where the keyboard has them only
    /// as accents. Windows types these without one, and like WPF, the view does not let its input methods see a password.
    /// </summary>
    private static Noesis.FrameworkElement GetPasswordBox(Noesis.View view) => OperatingSystem.IsWindows() ? null : view.Content.Keyboard.FocusedElement as Noesis.PasswordBox;

    private static Rect2 ToRect(Noesis.Visual visual, Noesis.Rect rect)
    {
        Noesis.Point start = visual.PointToScreen(new Noesis.Point(rect.X, rect.Y));
        Noesis.Point end = visual.PointToScreen(new Noesis.Point(rect.X + rect.Width, rect.Y + rect.Height));
        return new Rect2(start.X, start.Y, end.X - start.X, end.Y - start.Y);
    }

    /// <summary>A popup window can be gone already.</summary>
    private bool CanReachWindow() => IsSupported && DisplayServer.GetWindowList().Contains(_window);

    private void SetPosition(Vector2I position, Rect2I line)
    {
        DisplayServer.WindowSetImePosition(position, _window);
#if GODOT4_8_OR_GREATER
        DisplayServer.WindowSetImeRect(line, _window); // Windows does not cover this area with the list of characters
#endif
    }
}

/// <summary>
/// Since Noesis 4.0, a TextBox has these methods itself, and C# prefers those. They make one step for Undo out of a whole word, and Cancel also
/// restores the text.
/// </summary>
file static class TextBoxComposition
{
    public static void BeginComposition(this Noesis.TextBox _)
    {
    }

    public static void EndComposition(this Noesis.TextBox _)
    {
    }

    public static void CancelComposition(this Noesis.TextBox _)
    {
    }
}
