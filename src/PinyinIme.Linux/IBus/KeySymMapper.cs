using PinyinIme.Core.Models;

namespace PinyinIme.Linux.IBus;

/// <summary>
/// Pure <c>net8.0</c> mapper converting X11/IBus key events (<c>keyval</c>, <c>keycode</c>, <c>state</c>)
/// into platform-independent <see cref="ImeKeyEvent"/> instances consumed by <c>PinyinIme.Core</c>.
/// </summary>
public static class KeySymMapper
{
    // Standard IBus / GDK modifier masks
    public const uint ShiftMask = 1u << 0;      // 0x0001
    public const uint LockMask = 1u << 1;       // 0x0002 (CapsLock)
    public const uint ControlMask = 1u << 2;    // 0x0004
    public const uint Mod1Mask = 1u << 3;       // 0x0008 (Alt)
    public const uint Mod4Mask = 1u << 6;       // 0x0040 (Super/Meta on some X11 setups)
    public const uint SuperMask = 1u << 26;     // 0x04000000
    public const uint ReleaseMask = 1u << 30;   // 0x40000000

    // X11 KeySym constants
    public const uint KeySymSpace = 0x0020;
    public const uint KeySymBackSpace = 0xff08;
    public const uint KeySymReturn = 0xff0d;
    public const uint KeySymEscape = 0xff1b;
    public const uint KeySymLeft = 0xff51;
    public const uint KeySymUp = 0xff52;
    public const uint KeySymRight = 0xff53;
    public const uint KeySymDown = 0xff54;
    public const uint KeySymPageUp = 0xff55;
    public const uint KeySymPageDown = 0xff56;
    public const uint KeySymShiftL = 0xffe1;
    public const uint KeySymShiftR = 0xffe2;

    public static ImeKeyEvent Map(uint keyval, uint keycode, uint state, long? timestampMs = null)
    {
        _ = keycode;

        var isKeyDown = (state & ReleaseMask) == 0;
        var shiftPressed = (state & ShiftMask) != 0;
        var capsLockOn = (state & LockMask) != 0;
        var ctrlPressed = (state & ControlMask) != 0;
        var altPressed = (state & Mod1Mask) != 0;
        var winPressed = (state & (SuperMask | Mod4Mask)) != 0;

        var (key, character) = MapKeySym(keyval);

        return new ImeKeyEvent(
            Key: key,
            Character: character,
            IsKeyDown: isKeyDown,
            ShiftPressed: shiftPressed,
            CtrlPressed: ctrlPressed,
            AltPressed: altPressed,
            WinPressed: winPressed,
            CapsLockOn: capsLockOn,
            TimestampMs: timestampMs ?? Environment.TickCount64);
    }

    private static (ImeKey Key, char? Character) MapKeySym(uint keyval)
    {
        // Lowercase a..z (0x0061..0x007a)
        if (keyval is >= 0x0061 and <= 0x007a)
        {
            var offset = (int)(keyval - 0x0061);
            return ((ImeKey)((int)ImeKey.A + offset), (char)keyval);
        }

        // Uppercase A..Z (0x0041..0x005a)
        if (keyval is >= 0x0041 and <= 0x005a)
        {
            var offset = (int)(keyval - 0x0041);
            return ((ImeKey)((int)ImeKey.A + offset), (char)keyval);
        }

        // Digits 0..9 (0x0030..0x0039)
        if (keyval is >= 0x0030 and <= 0x0039)
        {
            var offset = (int)(keyval - 0x0030);
            return ((ImeKey)((int)ImeKey.D0 + offset), (char)keyval);
        }

        return keyval switch
        {
            KeySymSpace => (ImeKey.Space, ' '),
            KeySymReturn => (ImeKey.Enter, null),
            KeySymEscape => (ImeKey.Escape, null),
            KeySymBackSpace => (ImeKey.Backspace, null),
            KeySymUp => (ImeKey.Up, null),
            KeySymDown => (ImeKey.Down, null),
            KeySymLeft => (ImeKey.Left, null),
            KeySymRight => (ImeKey.Right, null),
            KeySymPageUp => (ImeKey.PageUp, null),
            KeySymPageDown => (ImeKey.PageDown, null),
            KeySymShiftL or KeySymShiftR => (ImeKey.Shift, null),

            // Punctuation (unshifted and common shifted ASCII symbols)
            ',' => (ImeKey.Comma, ','),
            '<' => (ImeKey.Comma, '<'),
            '.' => (ImeKey.Period, '.'),
            '>' => (ImeKey.Period, '>'),
            '/' => (ImeKey.Slash, '/'),
            '?' => (ImeKey.Slash, '?'),
            ';' => (ImeKey.Semicolon, ';'),
            ':' => (ImeKey.Semicolon, ':'),
            '\'' => (ImeKey.Apostrophe, '\''),
            '"' => (ImeKey.Apostrophe, '"'),
            '[' => (ImeKey.OpenBracket, '['),
            '{' => (ImeKey.OpenBracket, '{'),
            ']' => (ImeKey.CloseBracket, ']'),
            '}' => (ImeKey.CloseBracket, '}'),
            '\\' => (ImeKey.Backslash, '\\'),
            '|' => (ImeKey.Backslash, '|'),
            '-' => (ImeKey.Minus, '-'),
            '_' => (ImeKey.Minus, '_'),
            '=' => (ImeKey.Equals, '='),
            '+' => (ImeKey.Equals, '+'),

            // Other printable ASCII characters (e.g., ! @ # $ % ^ & * ( ) ` ~)
            >= 0x0021 and <= 0x007e => (ImeKey.Other, (char)keyval),
            _ => (ImeKey.Other, null)
        };
    }
}
