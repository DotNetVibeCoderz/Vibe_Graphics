using Blitz.Net.Input;

namespace Blitz.Net.Blazor;

/// <summary>Maps DOM <c>KeyboardEvent.code</c> values to engine keys (layout independent, like a gamepad).</summary>
public static class KeyCodes
{
    public static Keys Map(string code)
    {
        if (code.Length == 4 && code.StartsWith("Key", StringComparison.Ordinal)) return (Keys)((int)Keys.A + (code[3] - 'A'));
        if (code.Length == 6 && code.StartsWith("Digit", StringComparison.Ordinal)) return (Keys)((int)Keys.D0 + (code[5] - '0'));
        if (code.StartsWith("Numpad", StringComparison.Ordinal) && code.Length == 7 && char.IsDigit(code[6])) return (Keys)((int)Keys.NumPad0 + (code[6] - '0'));
        if (code.Length is 2 or 3 && code[0] == 'F' && int.TryParse(code.AsSpan(1), out int f) && f is >= 1 and <= 12) return (Keys)((int)Keys.F1 + f - 1);
        return code switch
        {
            "Space" => Keys.Space, "Enter" => Keys.Enter, "NumpadEnter" => Keys.Enter, "Escape" => Keys.Escape, "Tab" => Keys.Tab,
            "Backspace" => Keys.Backspace, "Delete" => Keys.Delete, "Insert" => Keys.Insert, "Home" => Keys.Home, "End" => Keys.End,
            "PageUp" => Keys.PageUp, "PageDown" => Keys.PageDown,
            "ArrowLeft" => Keys.Left, "ArrowRight" => Keys.Right, "ArrowUp" => Keys.Up, "ArrowDown" => Keys.Down,
            "ShiftLeft" => Keys.LeftShift, "ShiftRight" => Keys.RightShift, "ControlLeft" => Keys.LeftControl, "ControlRight" => Keys.RightControl,
            "AltLeft" => Keys.LeftAlt, "AltRight" => Keys.RightAlt,
            "Minus" => Keys.Minus, "Equal" => Keys.Plus, "Comma" => Keys.Comma, "Period" => Keys.Period, "Slash" => Keys.Slash,
            "Semicolon" => Keys.Semicolon, "Quote" => Keys.Quote, "BracketLeft" => Keys.LeftBracket, "BracketRight" => Keys.RightBracket,
            "Backslash" => Keys.Backslash, "Backquote" => Keys.Grave,
            _ => Keys.None,
        };
    }
}
