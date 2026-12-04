namespace Blitz.Net.Input;

/// <summary>Keyboard keys, independent of the host's windowing system. Hosts translate their own codes.</summary>
public enum Keys : byte
{
    None = 0,
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    Space, Enter, Escape, Tab, Backspace, Delete, Insert, Home, End, PageUp, PageDown,
    Left, Right, Up, Down,
    LeftShift, RightShift, LeftControl, RightControl, LeftAlt, RightAlt,
    Minus, Plus, Comma, Period, Slash, Semicolon, Quote, LeftBracket, RightBracket, Backslash, Grave,
    NumPad0, NumPad1, NumPad2, NumPad3, NumPad4, NumPad5, NumPad6, NumPad7, NumPad8, NumPad9,
    Count,
}

public enum MouseButton : byte { Left, Right, Middle }

/// <summary>Standard gamepad buttons (Xbox naming).</summary>
public enum GamepadButton : byte { A, B, X, Y, LeftShoulder, RightShoulder, Back, Start, LeftStick, RightStick, DPadUp, DPadDown, DPadLeft, DPadRight, Count }
