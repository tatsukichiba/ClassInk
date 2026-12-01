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
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr handle);
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X; public int Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
}
