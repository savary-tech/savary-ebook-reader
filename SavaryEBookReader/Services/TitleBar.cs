using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace SavaryEBookReader.Services;

/// <summary>
/// Colors a window's title bar using the Desktop Window Manager (DWM),
/// the part of Windows that draws window frames.
///
/// Windows 11: custom background, text and border colors.
/// Windows 10: those settings are ignored, but the dark title bar
///             request still works, which suits the brown toolbar.
/// </summary>
public static class TitleBar
{
    // Attribute numbers from Windows' dwmapi.h.
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20; // dark frame + white caption buttons (Win10 20H1+)
    private const int DWMWA_BORDER_COLOR = 34; // 1-pixel window border (Win11)
    private const int DWMWA_CAPTION_COLOR = 35; // title bar background (Win11)
    private const int DWMWA_TEXT_COLOR = 36; // title text (Win11)

    /// <summary>
    /// The Windows function that sets frame attributes.
    /// Returns an HRESULT error code; we ignore it, because a failure only
    /// means this Windows version doesn't support that attribute.
    /// </summary>
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>
    /// Applies the colors. The window must already have its native handle,
    /// i.e. call this from SourceInitialized or later.
    /// </summary>
    public static void Apply(Window window, Color background, Color text, Color border)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
            return; // window not created yet

        SetAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, 1);
        SetAttribute(hwnd, DWMWA_CAPTION_COLOR, ToColorRef(background));
        SetAttribute(hwnd, DWMWA_TEXT_COLOR, ToColorRef(text));
        SetAttribute(hwnd, DWMWA_BORDER_COLOR, ToColorRef(border));
    }

    private static void SetAttribute(IntPtr hwnd, int attribute, int value)
    {
        DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int));
    }

    /// <summary>
    /// Windows stores colors as 0x00BBGGRR ("COLORREF"): blue in the high
    /// byte, red in the low byte, the reverse of the usual #RRGGBB.
    /// </summary>
    private static int ToColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);
}