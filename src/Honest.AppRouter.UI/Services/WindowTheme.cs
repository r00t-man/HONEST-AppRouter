using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Honest.AppRouter.UI.Services;

/// <summary>Тёмная рамка окна в стиле Windows 10/11 (DWM immersive dark mode).</summary>
public static class WindowTheme
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;
    private const int DwmwaWindowCornerPreference = 33;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void ApplyDarkTitleBar(Window window)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;

            if (handle == IntPtr.Zero)
            {
                window.SourceInitialized += (_, _) => ApplyDarkTitleBar(window);
                return;
            }

            var enabled = 1;

            if (DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkModeLegacy, ref enabled, sizeof(int));
            }

            // Скруглённые углы Windows 11; на Windows 10 вызов просто игнорируется.
            var cornerPreference = 2;
            DwmSetWindowAttribute(handle, DwmwaWindowCornerPreference, ref cornerPreference, sizeof(int));
        }
        catch
        {
            // оформление не критично для работы
        }
    }
}
