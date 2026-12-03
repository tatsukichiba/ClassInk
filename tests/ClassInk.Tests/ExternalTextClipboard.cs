using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;

namespace ClassInk.Tests;

// Produce standard text independently of ClassInk's reader and its custom object format.
internal static class ExternalTextClipboard
{
    public static void SetText(string text)
    {
        using var owner = new HwndSource(new HwndSourceParameters("ClassInk.TestClipboard") { ParentWindow = new IntPtr(-3) });
        var bytes = Encoding.Unicode.GetBytes(text + "\0");
        var memory = GlobalAlloc(2, new UIntPtr((uint)bytes.Length));
        if (memory == IntPtr.Zero) throw new OutOfMemoryException();
        var opened = false;
        try
        {
            var pointer = GlobalLock(memory);
            if (pointer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { Marshal.Copy(bytes,0,pointer,bytes.Length); }
            finally { GlobalUnlock(memory); }
            for (var attempt = 0; attempt < 6; attempt++)
            {
                if (OpenClipboard(owner.Handle)) { opened = true; break; }
                Thread.Sleep(30);
            }
            if (!opened) throw new Win32Exception(Marshal.GetLastWin32Error(), "試験用の文章を投入するためのOpenClipboardに失敗しました。");
            if (!EmptyClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (SetClipboardData(13, memory) == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            memory = IntPtr.Zero;
        }
        finally
        {
            if (opened) CloseClipboard();
            if (memory != IntPtr.Zero) GlobalFree(memory);
        }
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
}
