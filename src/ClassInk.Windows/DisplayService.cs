using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace ClassInk.Windows;

public sealed record DisplayInfo(string DeviceName, int X, int Y, int Width, int Height, bool Primary)
{
    public string Label => $"{DeviceName.Replace(@"\\.\", "")}  ·  {Width} × {Height}{(Primary ? "  メイン" : "")}";
}
public static class DisplayService
{
    public static IReadOnlyList<DisplayInfo> GetDisplays() => System.Windows.Forms.Screen.AllScreens
        .Select(s => new DisplayInfo(s.DeviceName, s.Bounds.X, s.Bounds.Y, s.Bounds.Width, s.Bounds.Height, s.Primary)).ToList();
    public static DisplayInfo AtCursor()
    {
        GetCursorPos(out var position);
        return GetDisplays().FirstOrDefault(s => position.X >= s.X && position.X < s.X + s.Width && position.Y >= s.Y && position.Y < s.Y + s.Height)
            ?? GetDisplays().First();
    }
    public static BitmapSource Capture(DisplayInfo display)
    {
        var previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
        try
        {
            using var bitmap = new Bitmap(display.Width, display.Height, PixelFormat.Format24bppRgb);
            using (var graphics = Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(display.X, display.Y, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png); stream.Position = 0;
            var result = new BitmapImage(); result.BeginInit(); result.CacheOption = BitmapCacheOption.OnLoad;
            result.StreamSource = stream; result.EndInit(); result.Freeze();
            return result;
        }
        finally { SetThreadDpiAwarenessContext(previous); }
    }
    public static void PlaceWindow(Window window, DisplayInfo display)
    {
        if (!SetWindowPos(new WindowInteropHelper(window).Handle, new IntPtr(-1), display.X, display.Y, display.Width, display.Height, 0x0040))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public static void RestoreForegroundWindow(IntPtr handle)
    {
        if (handle != IntPtr.Zero && IsWindow(handle)) SetForegroundWindow(handle);
    }
    public static void EnableInputPassthrough(Window window)
    {
        if (!window.AllowsTransparency) throw new InvalidOperationException("透過ウィンドウのみ入力透過にできます。");
        var handle = new WindowInteropHelper(window).Handle;
        var style = GetWindowLongPtr(handle, -20).ToInt64();
        Marshal.SetLastPInvokeError(0);
        var previous = SetWindowLongPtr(handle, -20, new IntPtr(style | 0x00080000L | 0x00000020L | 0x08000000L));
        if (previous == IntPtr.Zero && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
    }
    public static bool HasInputPassthrough(Window window)
    {
        var style = GetWindowLongPtr(new WindowInteropHelper(window).Handle, -20).ToInt64();
        return (style & 0x08080020L) == 0x08080020L;
    }
    public static void PlaceControls(Window window, DisplayInfo display)
    {
        var handle = new WindowInteropHelper(window).Handle;
        // Move onto the target monitor first so WPF obtains that monitor's DPI.
        if (!SetWindowPos(handle, new IntPtr(-1), display.X + 20, display.Y + 20, 0, 0, 0x0041))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X; public int Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
