using System;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Forms = System.Windows.Forms;

namespace ClassInk.Windows;

public static class ClipboardService
{
    private const uint Dib = 8;
    private const uint DibV5 = 17;
    private const uint UnicodeText = 13;
    private const int MaxTextLength = 100000;
    private const int MaxBytes = 256 * 1024 * 1024;

    public static void Write(byte[] png, string format, string metadata)
        => WriteContent(png, format, metadata, null);

    internal static void WriteContent(byte[] png, string format, string metadata, string? text)
    {
        using var input = new MemoryStream(png);
        using var source = Image.FromStream(input);
        using var bitmap = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.White);
            graphics.DrawImage(source, 0, 0, source.Width, source.Height);
        }
        using var bmp = new MemoryStream();
        bitmap.Save(bmp, ImageFormat.Bmp);
        var dib = bmp.ToArray().AsSpan(14).ToArray();
        var pngFormat = RegisteredFormat("PNG");
        var objectFormat = RegisteredFormat(format);
        using var pngMemory = new ClipboardMemory(png);
        using var dibMemory = new ClipboardMemory(dib);
        using var objectMemory = new ClipboardMemory(Encoding.UTF8.GetBytes(metadata + "\0"));
        using var textMemory = text is null ? null : new ClipboardMemory(Encoding.Unicode.GetBytes(text.ReplaceLineEndings("\r\n") + "\0"));
        using var owner = new ClipboardOwner();
        Open(owner.Handle);
        try
        {
            if (!EmptyClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error());
            // Transfer eagerly allocated bytes. Delayed OLE rendering can deadlock with clipboard listeners.
            pngMemory.Transfer(pngFormat);
            dibMemory.Transfer(Dib);
            objectMemory.Transfer(objectFormat);
            textMemory?.Transfer(UnicodeText);
        }
        finally { CloseClipboard(); }
    }

    public static (byte[]? Png, string? Metadata) Read(string format)
    {
        var content = ReadContent(format, false);
        return (content.Png, content.Metadata);
    }

    internal static (byte[]? Png, string? Metadata, string? Text) ReadContent(string format, bool includeText = true)
    {
        using var owner = new ClipboardOwner();
        byte[] dib;
        Open(owner.Handle);
        try
        {
            var objectFormat = RegisteredFormat(format);
            if (IsClipboardFormatAvailable(objectFormat))
                return (null, Encoding.UTF8.GetString(ReadBytes(objectFormat)).TrimEnd('\0'), null);
            var pngFormat = RegisteredFormat("PNG");
            if (IsClipboardFormatAvailable(pngFormat)) return (ReadBytes(pngFormat), null, null);
            var dibFormat = IsClipboardFormatAvailable(DibV5) ? DibV5 : Dib;
            if (!IsClipboardFormatAvailable(dibFormat))
                return (null, null, includeText && IsClipboardFormatAvailable(UnicodeText)
                    ? DecodeText(ReadBytes(UnicodeText, MaxTextLength * 2 + 256)) : null);
            dib = ReadBytes(dibFormat);
        }
        finally { CloseClipboard(); }
        return (DibToPng(dib), null, null);
    }

    internal static string DecodeText(byte[] bytes)
    {
        var length = bytes.Length;
        for (var i = 0; i + 1 < bytes.Length; i += 2)
            if (bytes[i] == 0 && bytes[i+1] == 0) { length = i; break; }
        if (length % 2 != 0) throw new InvalidDataException("クリップボードの文字データが不正です。");
        if (length / 2 > MaxTextLength) throw new InvalidDataException("貼り付ける文章は10万文字以内にしてください。");
        return new UnicodeEncoding(false, false, true).GetString(bytes, 0, length);
    }

    private static byte[] DibToPng(byte[] dib)
    {
        if (dib.Length < 40) throw new InvalidDataException("クリップボードの画像ヘッダーが不正です。");
        var header = BinaryPrimitives.ReadInt32LittleEndian(dib);
        if (header < 40 || header > dib.Length) throw new InvalidDataException("未対応の画像ヘッダーです。");
        var width = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(4));
        var height = BinaryPrimitives.ReadInt32LittleEndian(dib.AsSpan(8));
        if (width<=0 || height==0 || (long)width*Math.Abs((long)height)>64000000) throw new InvalidDataException("画像サイズが上限を超えています。");
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(dib.AsSpan(14));
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(16));
        var colors = BinaryPrimitives.ReadUInt32LittleEndian(dib.AsSpan(32));
        if (colors == 0 && bits <= 8) colors = 1u << bits;
        var masks = header == 40 ? compression == 3 ? 12 : compression == 6 ? 16 : 0 : 0;
        var offset = checked(14 + header + masks + (int)colors * 4);
        if (offset >= dib.Length + 14) throw new InvalidDataException("画像パレットが不正です。");
        var bmp = new byte[checked(dib.Length + 14)];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), offset);
        dib.CopyTo(bmp, 14);
        using var input = new MemoryStream(bmp);
        using var image = Image.FromStream(input);
        using var output = new MemoryStream();
        image.Save(output, ImageFormat.Png);
        return output.ToArray();
    }

    private static uint RegisteredFormat(string name)
    {
        var id = RegisterClipboardFormat(name);
        return id != 0 ? id : throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    private static void Open(IntPtr owner)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (OpenClipboard(owner)) return;
            if (attempt < 5) Thread.Sleep(30);
        }
        throw new InvalidOperationException("他のアプリがクリップボードを使用中です。少し待ってからもう一度お試しください。");
    }
    private static byte[] ReadBytes(uint format, int maxBytes = MaxBytes)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var size = GlobalSize(handle).ToUInt64();
        if (size == 0 || size > (ulong)maxBytes) throw new InvalidDataException("クリップボードの内容が大きすぎるか空です。");
        var pointer = GlobalLock(handle);
        if (pointer == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var bytes = new byte[(int)size];
            Marshal.Copy(pointer, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }
    private sealed class ClipboardOwner : Forms.NativeWindow, IDisposable
    {
        public ClipboardOwner() => CreateHandle(new Forms.CreateParams { Caption = "ClassInkClipboard", Parent = new IntPtr(-3) });
        public void Dispose() => DestroyHandle();
    }
    private sealed class ClipboardMemory : IDisposable
    {
        private IntPtr handle;
        public ClipboardMemory(byte[] bytes)
        {
            if (bytes.Length > MaxBytes) throw new InvalidOperationException("クリップボードの内容が大きすぎます。");
            handle = GlobalAlloc(2, new UIntPtr((uint)bytes.Length));
            if (handle == IntPtr.Zero) throw new OutOfMemoryException();
            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero) { GlobalFree(handle); handle = IntPtr.Zero; throw new Win32Exception(Marshal.GetLastWin32Error()); }
            try { Marshal.Copy(bytes, 0, pointer, bytes.Length); }
            finally { GlobalUnlock(handle); }
        }
        public void Transfer(uint format)
        {
            if (SetClipboardData(format, handle) == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            handle = IntPtr.Zero; // Windows now owns this allocation.
        }
        public void Dispose() { if (handle != IntPtr.Zero) { GlobalFree(handle); handle = IntPtr.Zero; } }
    }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr memory);
}
