using System.Runtime.InteropServices;

namespace PinyinIme.App.Native;

public sealed class UnicodeTextInjector
{
    private const int MaxCursorLeftSteps = 16_384;

    public bool SendText(string text) => SendText(text, 0);

    public bool SendText(string text, int cursorLeftSteps)
    {
        if (string.IsNullOrEmpty(text) && cursorLeftSteps <= 0)
        {
            return true;
        }

        var normalized = string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

        var leftSteps = Math.Clamp(cursorLeftSteps, 0, MaxCursorLeftSteps);

        var releaseLShift = leftSteps > 0 && IsKeyPressed(Win32Native.VK_LSHIFT);
        var releaseRShift = leftSteps > 0 && IsKeyPressed(Win32Native.VK_RSHIFT);
        var shiftReleaseCount = (releaseLShift ? 1 : 0) + (releaseRShift ? 1 : 0);

        var totalInputsLong = ((long)normalized.Length + leftSteps) * 2L + shiftReleaseCount;
        if (totalInputsLong > int.MaxValue)
        {
            return false;
        }

        var inputs = new Win32Native.INPUT[(int)totalInputsLong];
        var index = 0;

        for (var i = 0; i < normalized.Length; i++)
        {
            var ch = normalized[i];
            if (ch == '\n')
            {
                AppendVirtualKey(inputs, ref index, Win32Native.VK_RETURN, isExtendedKey: false);
            }
            else
            {
                AppendUnicodeChar(inputs, ref index, ch);
            }
        }

        if (releaseLShift)
        {
            AppendVirtualKeyUp(inputs, ref index, Win32Native.VK_LSHIFT);
        }

        if (releaseRShift)
        {
            AppendVirtualKeyUp(inputs, ref index, Win32Native.VK_RSHIFT);
        }

        for (var i = 0; i < leftSteps; i++)
        {
            AppendVirtualKey(inputs, ref index, Win32Native.VK_LEFT, isExtendedKey: true);
        }

        var sent = Win32Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Native.INPUT>());
        return sent == (uint)inputs.Length;
    }

    private static bool IsKeyPressed(ushort virtualKey) =>
        (Win32Native.GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private static void AppendVirtualKey(
        Win32Native.INPUT[] inputs,
        ref int index,
        ushort virtualKey,
        bool isExtendedKey)
    {
        var baseFlags = isExtendedKey ? Win32Native.KEYEVENTF_EXTENDEDKEY : 0u;

        inputs[index++] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_KEYBOARD,
            U = new Win32Native.InputUnion
            {
                ki = new Win32Native.KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = 0,
                    dwFlags = baseFlags,
                    time = 0,
                    dwExtraInfo = Win32Native.SelfInjectExtraInfo
                }
            }
        };

        inputs[index++] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_KEYBOARD,
            U = new Win32Native.InputUnion
            {
                ki = new Win32Native.KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = 0,
                    dwFlags = baseFlags | Win32Native.KEYEVENTF_KEYUP,
                    time = 0,
                    dwExtraInfo = Win32Native.SelfInjectExtraInfo
                }
            }
        };
    }

    private static void AppendVirtualKeyUp(
        Win32Native.INPUT[] inputs,
        ref int index,
        ushort virtualKey)
    {
        inputs[index++] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_KEYBOARD,
            U = new Win32Native.InputUnion
            {
                ki = new Win32Native.KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = 0,
                    dwFlags = Win32Native.KEYEVENTF_KEYUP,
                    time = 0,
                    dwExtraInfo = Win32Native.SelfInjectExtraInfo
                }
            }
        };
    }

    private static void AppendUnicodeChar(
        Win32Native.INPUT[] inputs,
        ref int index,
        char ch)
    {
        var codeUnit = (ushort)ch;

        inputs[index++] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_KEYBOARD,
            U = new Win32Native.InputUnion
            {
                ki = new Win32Native.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = codeUnit,
                    dwFlags = Win32Native.KEYEVENTF_UNICODE,
                    time = 0,
                    dwExtraInfo = Win32Native.SelfInjectExtraInfo
                }
            }
        };

        inputs[index++] = new Win32Native.INPUT
        {
            type = Win32Native.INPUT_KEYBOARD,
            U = new Win32Native.InputUnion
            {
                ki = new Win32Native.KEYBDINPUT
                {
                    wVk = 0,
                    wScan = codeUnit,
                    dwFlags = Win32Native.KEYEVENTF_UNICODE | Win32Native.KEYEVENTF_KEYUP,
                    time = 0,
                    dwExtraInfo = Win32Native.SelfInjectExtraInfo
                }
            }
        };
    }
}
