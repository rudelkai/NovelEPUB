using System.Runtime.InteropServices;

namespace NovelEpub.WinForms;

internal static class WindowCaption
{
    private const int CaptionColor = 35;
    private const int TextColor = 36;

    internal static void Apply(IntPtr window)
    {
        if (SystemInformation.HighContrast || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            return;
        int background = ColorTranslator.ToWin32(Ui.Accent);
        int foreground = ColorTranslator.ToWin32(Color.White);
        _ = DwmSetWindowAttribute(window, CaptionColor, ref background, sizeof(int));
        _ = DwmSetWindowAttribute(window, TextColor, ref foreground, sizeof(int));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
