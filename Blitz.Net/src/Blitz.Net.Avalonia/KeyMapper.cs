using AvKey = Avalonia.Input.Key;
using Blitz.Net.Input;

namespace Blitz.Net.Avalonia;

/// <summary>Translates Avalonia key codes to engine <see cref="Keys"/>.</summary>
public static class KeyMapper
{
    public static Keys Map(AvKey key) => key switch
    {
        >= AvKey.A and <= AvKey.Z => (Keys)((int)Keys.A + (key - AvKey.A)),
        >= AvKey.D0 and <= AvKey.D9 => (Keys)((int)Keys.D0 + (key - AvKey.D0)),
        >= AvKey.F1 and <= AvKey.F12 => (Keys)((int)Keys.F1 + (key - AvKey.F1)),
        >= AvKey.NumPad0 and <= AvKey.NumPad9 => (Keys)((int)Keys.NumPad0 + (key - AvKey.NumPad0)),
        AvKey.Space => Keys.Space,
        AvKey.Enter => Keys.Enter,
        AvKey.Escape => Keys.Escape,
        AvKey.Tab => Keys.Tab,
        AvKey.Back => Keys.Backspace,
        AvKey.Delete => Keys.Delete,
        AvKey.Insert => Keys.Insert,
        AvKey.Home => Keys.Home,
        AvKey.End => Keys.End,
        AvKey.PageUp => Keys.PageUp,
        AvKey.PageDown => Keys.PageDown,
        AvKey.Left => Keys.Left,
        AvKey.Right => Keys.Right,
        AvKey.Up => Keys.Up,
        AvKey.Down => Keys.Down,
        AvKey.LeftShift => Keys.LeftShift,
        AvKey.RightShift => Keys.RightShift,
        AvKey.LeftCtrl => Keys.LeftControl,
        AvKey.RightCtrl => Keys.RightControl,
        AvKey.LeftAlt => Keys.LeftAlt,
        AvKey.RightAlt => Keys.RightAlt,
        AvKey.OemMinus => Keys.Minus,
        AvKey.OemPlus => Keys.Plus,
        AvKey.OemComma => Keys.Comma,
        AvKey.OemPeriod => Keys.Period,
        AvKey.OemQuestion => Keys.Slash,
        AvKey.OemSemicolon => Keys.Semicolon,
        AvKey.OemQuotes => Keys.Quote,
        AvKey.OemOpenBrackets => Keys.LeftBracket,
        AvKey.OemCloseBrackets => Keys.RightBracket,
        AvKey.OemPipe => Keys.Backslash,
        AvKey.OemTilde => Keys.Grave,
        _ => Keys.None,
    };
}
