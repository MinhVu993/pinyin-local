using System.Runtime.InteropServices;

namespace PinyinIme.App.Native;

public sealed class UnicodeTextInjector
{
    public bool SendText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return true;
        }

        var inputs = new Win32Native.INPUT[text.Length * 2];
        for (var i = 0; i < text.Length; i++)
        {
            var codeUnit = (ushort)text[i];

            inputs[i * 2] = new Win32Native.INPUT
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

            inputs[i * 2 + 1] = new Win32Native.INPUT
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

        var sent = Win32Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32Native.INPUT>());
        return sent == (uint)inputs.Length;
    }
}
