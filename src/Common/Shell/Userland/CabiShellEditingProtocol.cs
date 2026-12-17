// BSD-3-Clause. Draft console editing wire codec, shared with the kernel provider.
using System;

namespace Cosmospolitan.Shell;

internal static class CabiShellEditingProtocol
{
    public const int KeyBytes = 8;
    public const int CursorBytes = 24;
    public const uint ShowLatest = 0, PageUp = 1, PageDown = 2, MoveLeft = 3, MoveRight = 4, Flush = 5;
    private static readonly uint[] Palette = { 0, 0x000080, 0x008000, 0x008080, 0x800000, 0x800080, 0x808000, 0xc0c0c0,
        0x808080, 0x5555ff, 0x55ff55, 0x55ffff, 0xff5555, 0xff55ff, 0xffff55, 0xffffff };
    public static uint ToRgb(ConsoleColor color) => (uint)color < Palette.Length
        ? Palette[(int)color] : throw new ArgumentOutOfRangeException(nameof(color));
    public static bool TryColor(uint rgb, out ConsoleColor color)
    {
        for (int i = 0; i < Palette.Length; ++i)
        {
            if (Palette[i] == rgb) { color = (ConsoleColor)i; return true; }
        }
        color = default;
        return false;
    }
    // Explicit stable wire values, independent of enum ordering and scan codes.
    public static uint Encode(ShellEditKey key) => key switch
    {
        ShellEditKey.Character => 0, ShellEditKey.Enter => 1, ShellEditKey.Backspace => 2,
        ShellEditKey.Delete => 3, ShellEditKey.Left => 4, ShellEditKey.Right => 5,
        ShellEditKey.Home => 6, ShellEditKey.End => 7, ShellEditKey.Up => 8,
        ShellEditKey.Down => 9, ShellEditKey.PageUp => 10, ShellEditKey.PageDown => 11,
        _ => throw new ArgumentOutOfRangeException(nameof(key)),
    };
    public static bool TryDecode(uint key, uint character, out ShellEditEvent result)
    {
        // The scoped provider remains ASCII. A zero character represents an
        // ignored non-text key; named keys always carry zero, never text.
        result = default;
        if (key > 11 || (key != 0 && character != 0) || (key == 0 && character != 0 && (character < 32 || character > 126))) { return false; }
        ShellEditKey action = key switch
        {
            0 => ShellEditKey.Character, 1 => ShellEditKey.Enter, 2 => ShellEditKey.Backspace,
            3 => ShellEditKey.Delete, 4 => ShellEditKey.Left, 5 => ShellEditKey.Right,
            6 => ShellEditKey.Home, 7 => ShellEditKey.End, 8 => ShellEditKey.Up,
            9 => ShellEditKey.Down, 10 => ShellEditKey.PageUp, _ => ShellEditKey.PageDown,
        };
        result = new ShellEditEvent(action, (char)character);
        return true;
    }
}
