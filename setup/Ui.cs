using System.Runtime.InteropServices;

namespace NebulaCommander.Setup;

internal static class Ui
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private const uint YesNo = 0x4, IconQuestion = 0x20, IconInfo = 0x40, IconError = 0x10;

    public static bool Confirm(string text) => MessageBoxW(IntPtr.Zero, text, "Nebula Commander Setup", YesNo | IconQuestion) == 6;
    public static void Info(string text) => MessageBoxW(IntPtr.Zero, text, "Nebula Commander Setup", IconInfo);
    public static void Error(string text) => MessageBoxW(IntPtr.Zero, text, "Nebula Commander Setup", IconError);
}
