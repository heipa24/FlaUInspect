using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FlaUInspect.Core;

public static class WindowThemeHelper {
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    // DWMWA_USE_IMMERSIVE_DARK_MODE (Win10 1809+)
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    // DWMWA_BORDER_COLOR (Win11 22H2+)
    private const int DWMWA_BORDER_COLOR = 34;
    // DWMWA_CAPTION_COLOR (Win11 22H2+)
    private const int DWMWA_CAPTION_COLOR = 35;

    public static void ApplyTheme(Window window, bool isDark) {
        if (window == null) {
            return;
        }

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) {
            return;
        }

        // 使标题栏与边框跟随应用深色模式
        int useDark = isDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));

        // COLORREF 格式为 0x00BBGGRR
        int borderColor = isDark ? 0x00423D3A : 0x00DDDDDD; // 深色 #3A3D42 / 浅色 #DDDDDD
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));

        int captionColor = isDark ? 0x001E1E1E : 0x00DDDDDD; // 深色 #1E1E1E / 浅色 #DDDDDD
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
    }
}
