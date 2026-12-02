using System.Runtime.InteropServices;

namespace PinyinIme.App.Native;

public sealed class UnicodeTextInjector
{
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

        var leftSteps = Math.Max(0, cursorLeftSteps);
        var inputs = new List<Win32Native.INPUT>((normalized.Length + leftSteps) * 2);

        for (var i = 0; i < normalized.Length; i++)
        {
            var ch = normalized[i];
            if (ch == '\n')
            {
                AppendVirtualKey(inputs, Win32Native.VK_RETURN);
            }
            else
            {
                AppendUnicodeChar(inputs, ch);
            }
        }

        for (var i = 0; i < leftSteps; i++)
        {
            AppendVirtualKey(inputs, Win32Native.VK_LEFT);
        }

        if (inputs.Count == 0)
        {
            return true;
        }

        var payload = inputs.ToArray();
        var sent = Win32Native.SendInput((uint)payload.Length, payload, Marshal.SizeOf<Win32Native.INPUT>());
        return sent == (uint)payload.Length;
    }

    private static void AppendVirtualKey(List<Win32Native.INPUT> inputs, ushort virtualKey)
    {
        inputs.Add(new Win32Native.INPUT
        {
            type = Win32Native.INPUT_KEYBOARD,
            U = new Win32Native.InputUnion
            {
                ki = new Win32Native.KEYBDINPUT
                {
                    wVk = virtualKey,
                    wScan = 0,
                    dwFlags = 0,
                    time = 0,
                    dwExtraInfo = Win32Native.SelfInjectExtraInfo
                }
            }
        });

        inputs.Add(new Win32Native.INPUT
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
        });
    }

    private static void AppendUnicodeChar(List<Win32Native.INPUT> inputs, char ch)
    {
        var codeUnit = (ushort)ch;

        inputs.Add(new Win32Native.INPUT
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
        });

        inputs.Add(new Win32Native.INPUT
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
        });
    }
}
