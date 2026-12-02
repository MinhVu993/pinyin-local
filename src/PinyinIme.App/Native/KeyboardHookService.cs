using System.ComponentModel;
using System.Runtime.InteropServices;
using PinyinIme.Core.Models;

namespace PinyinIme.App.Native;

public sealed class KeyboardHookService : IDisposable
{
    private const int VkBack = 0x08;
    private const int VkReturn = 0x0D;
    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkCapital = 0x14;
    private const int VkEscape = 0x1B;
    private const int VkSpace = 0x20;
    private const int VkPrior = 0x21;
    private const int VkNext = 0x22;
    private const int VkLeft = 0x25;
    private const int VkUp = 0x26;
    private const int VkRight = 0x27;
    private const int VkDown = 0x28;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;
    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkOem1 = 0xBA;      // ; :
    private const int VkOemPlus = 0xBB;   // = +
    private const int VkOemComma = 0xBC;  // , <
    private const int VkOemMinus = 0xBD;  // - _
    private const int VkOemPeriod = 0xBE; // . >
    private const int VkOem2 = 0xBF;      // / ?
    private const int VkOem4 = 0xDB;      // [ {
    private const int VkOem5 = 0xDC;      // \ |
    private const int VkOem6 = 0xDD;      // ] }
    private const int VkOem7 = 0xDE;      // ' "

    private static readonly char[] ShiftedDigits = [')', '!', '@', '#', '$', '%', '^', '&', '*', '('];

    private readonly Win32Native.LowLevelHookProc _hookProc;
    private IntPtr _hookHandle;
    private bool _disposed;

    public event Func<ImeKeyEvent, bool>? KeyIntercepted;

    public KeyboardHookService()
    {
        _hookProc = HookCallback;
    }

    public void Install()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hookHandle != IntPtr.Zero)
        {
            return;
        }

        var moduleHandle = Win32Native.GetModuleHandle(null);
        _hookHandle = Win32Native.SetWindowsHookEx(Win32Native.WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);
        if (_hookHandle == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Failed to install low-level keyboard hook.");
        }
    }

    public void Uninstall()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            Win32Native.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Uninstall();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var kb = Marshal.PtrToStructure<Win32Native.KBDLLHOOKSTRUCT>(lParam);

            // Immediately pass through injected / self-injected events without any processing.
            if ((kb.flags & Win32Native.LLKHF_INJECTED) != 0 || kb.dwExtraInfo == Win32Native.SelfInjectExtraInfo)
            {
                return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
            }

            var msg = wParam.ToInt32();
            if (msg is Win32Native.WM_KEYDOWN or Win32Native.WM_KEYUP or Win32Native.WM_SYSKEYDOWN or Win32Native.WM_SYSKEYUP)
            {
                var isKeyDown = msg is Win32Native.WM_KEYDOWN or Win32Native.WM_SYSKEYDOWN;
                var shiftPressed = IsKeyDown(VkShift) || IsKeyDown(VkLShift) || IsKeyDown(VkRShift);
                var ctrlPressed = IsKeyDown(VkControl);
                var altPressed = IsKeyDown(VkMenu);
                var winPressed = IsKeyDown(VkLWin) || IsKeyDown(VkRWin);
                var capsLockOn = IsKeyToggled(VkCapital);

                var (key, character) = TranslateKey(kb.vkCode, shiftPressed, capsLockOn);
                var imeEvent = new ImeKeyEvent(
                    Key: key,
                    Character: character,
                    IsKeyDown: isKeyDown,
                    ShiftPressed: shiftPressed,
                    CtrlPressed: ctrlPressed,
                    AltPressed: altPressed,
                    WinPressed: winPressed,
                    CapsLockOn: capsLockOn,
                    TimestampMs: Environment.TickCount64);

                try
                {
                    if (KeyIntercepted?.Invoke(imeEvent) == true)
                    {
                        return (IntPtr)1;
                    }
                }
                catch
                {
                    // Fail open so low-level keyboard input is never blocked or unhooked.
                }
            }
        }

        return Win32Native.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static bool IsKeyDown(int vk) => (Win32Native.GetAsyncKeyState(vk) & 0x8000) != 0;

    private static bool IsKeyToggled(int vk) => (Win32Native.GetKeyState(vk) & 0x0001) != 0;

    private static (ImeKey Key, char? Character) TranslateKey(uint vkCode, bool shiftPressed, bool capsLockOn)
    {
        if (vkCode is >= 0x41 and <= 0x5A)
        {
            var key = ImeKey.A + (int)(vkCode - 0x41);
            var upper = shiftPressed ^ capsLockOn;
            var ch = upper ? (char)vkCode : (char)(vkCode + 32);
            return (key, ch);
        }

        if (vkCode is >= 0x30 and <= 0x39)
        {
            var digitIndex = (int)(vkCode - 0x30);
            var key = ImeKey.D0 + digitIndex;
            var ch = shiftPressed ? ShiftedDigits[digitIndex] : (char)vkCode;
            return (key, ch);
        }

        return (int)vkCode switch
        {
            VkSpace => (ImeKey.Space, ' '),
            VkReturn => (ImeKey.Enter, null),
            VkEscape => (ImeKey.Escape, null),
            VkBack => (ImeKey.Backspace, null),
            VkUp => (ImeKey.Up, null),
            VkDown => (ImeKey.Down, null),
            VkLeft => (ImeKey.Left, null),
            VkRight => (ImeKey.Right, null),
            VkPrior => (ImeKey.PageUp, null),
            VkNext => (ImeKey.PageDown, null),
            VkOemMinus => (ImeKey.Minus, shiftPressed ? '_' : '-'),
            VkOemPlus => (ImeKey.Equals, shiftPressed ? '+' : '='),
            VkOem7 => (ImeKey.Apostrophe, shiftPressed ? '"' : '\''),
            VkOemComma => (ImeKey.Comma, shiftPressed ? '<' : ','),
            VkOemPeriod => (ImeKey.Period, shiftPressed ? '>' : '.'),
            VkOem2 => (ImeKey.Slash, shiftPressed ? '?' : '/'),
            VkOem1 => (ImeKey.Semicolon, shiftPressed ? ':' : ';'),
            VkOem4 => (ImeKey.OpenBracket, shiftPressed ? '{' : '['),
            VkOem6 => (ImeKey.CloseBracket, shiftPressed ? '}' : ']'),
            VkOem5 => (ImeKey.Backslash, shiftPressed ? '|' : '\\'),
            VkShift or VkLShift or VkRShift => (ImeKey.Shift, null),
            _ => (ImeKey.Other, null)
        };
    }
}
