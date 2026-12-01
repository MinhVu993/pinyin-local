namespace PinyinIme.Core.Models;

public sealed record ImeKeyEvent(
    ImeKey Key,
    char? Character,
    bool IsKeyDown,
    bool ShiftPressed,
    bool CtrlPressed,
    bool AltPressed,
    bool WinPressed,
    bool CapsLockOn,
    long TimestampMs);
