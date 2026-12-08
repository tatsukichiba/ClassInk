using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Input;

namespace ClassInk.Tests;

internal static class TestDesktop
{
    internal static string OriginalName { get; private set; } = "";
    internal static string CurrentName => Name(GetThreadDesktop(GetCurrentThreadId()));
    internal static int RunIsolated()
    {
        const uint readObjects = 0x0001, createWindow = 0x0002, createMenu = 0x0004,
            hookControl = 0x0008, enumerate = 0x0040, writeObjects = 0x0080;
        var name = $"ClassInkTests_{Guid.NewGuid():N}";
        var original = Convert.ToBase64String(Encoding.UTF8.GetBytes(CurrentName));
        var desktop = CreateDesktop(name,IntPtr.Zero,IntPtr.Zero,0,
            readObjects | createWindow | createMenu | hookControl | enumerate | writeObjects,IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(),"テスト専用デスクトップを作成できません。");
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("テスト実行ファイルの場所を取得できません。");
            var command = $"\"{executable}\"";
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
                command += $" \"{typeof(TestDesktop).Assembly.Location}\"";
            command += $" --isolated-test {original}";
            const uint useStandardHandles = 0x0100, createNoWindow = 0x08000000;
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name, Flags = useStandardHandles,
                Input = GetStdHandle(-10), Output = GetStdHandle(-11), Error = GetStdHandle(-12) };
            // The STA runtime can create HWNDs before Main; assign the desktop at process creation instead.
            if (!CreateProcess(executable,new StringBuilder(command),IntPtr.Zero,IntPtr.Zero,true,createNoWindow,
                IntPtr.Zero,null,ref startup,out var process)) throw new Win32Exception(Marshal.GetLastWin32Error(),"分離したテストプロセスを起動できません。");
            CloseHandle(process.Thread);
            try
            {
                if (WaitForSingleObject(process.Process,uint.MaxValue) != 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (!GetExitCodeProcess(process.Process,out var result)) throw new Win32Exception(Marshal.GetLastWin32Error());
                return unchecked((int)result);
            }
            finally { CloseHandle(process.Process); }
        }
        finally
        {
            if (!CloseDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error(),"テスト専用デスクトップを解放できません。");
        }
    }
    internal static void Enter(string[] args)
    {
        if (args.Length != 2 || args[0] != "--isolated-test") throw new ArgumentException("テストプロセスの起動引数が不正です。");
        OriginalName = Encoding.UTF8.GetString(Convert.FromBase64String(args[1]));
        if (CurrentName == OriginalName || !CurrentName.StartsWith("ClassInkTests_",StringComparison.Ordinal))
            throw new InvalidOperationException("通常のデスクトップ上では自動テストを実行しません。");
        Console.WriteLine($"TEST DESKTOP: {CurrentName} (isolated; input desktop is unchanged)");
    }
    private static string Name(IntPtr desktop)
    {
        var name = new StringBuilder(256);
        if (!GetUserObjectInformation(desktop,2,name,name.Capacity*sizeof(char),out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
        return name.ToString();
    }
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",EntryPoint="CreateDesktopW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr attributes);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll",EntryPoint="GetUserObjectInformationW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool GetUserObjectInformation(IntPtr handle,int index,StringBuilder information,int length,out int needed);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved, Desktop, Title;
        public uint X, Y, Width, Height, XChars, YChars, Fill, Flags;
        public ushort ShowWindow, ReservedSize;
        public IntPtr ReservedData, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { public IntPtr Process, Thread; public uint ProcessId, ThreadId; }
    [DllImport("kernel32.dll",EntryPoint="CreateProcessW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern bool CreateProcess(string application,StringBuilder command,IntPtr processAttributes,IntPtr threadAttributes,
        bool inheritHandles,uint flags,IntPtr environment,string? directory,ref StartupInfo startup,out ProcessInfo process);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int number);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern uint WaitForSingleObject(IntPtr handle,uint milliseconds);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern bool GetExitCodeProcess(IntPtr process,out uint code);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}

internal sealed class TestKeyboardState : IDisposable
{
    private readonly byte[] previous = new byte[256];
    internal TestKeyboardState(ModifierKeys modifiers)
    {
        if (!GetKeyboardState(previous)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var state = new byte[256];
        // This changes only this thread's input table; it does not send keys to the user's desktop.
        void Set(ModifierKeys modifier,int key,int leftKey)
        {
            if (modifiers.HasFlag(modifier)) state[key] = state[leftKey] = 0x80;
        }
        Set(ModifierKeys.Shift,0x10,0xA0); Set(ModifierKeys.Control,0x11,0xA2); Set(ModifierKeys.Alt,0x12,0xA4);
        Set(ModifierKeys.Windows,0x5B,0x5B);
        if (!SetKeyboardState(state)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Dispose()
    {
        if (!SetKeyboardState(previous)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    [DllImport("user32.dll",SetLastError=true)] private static extern bool GetKeyboardState([Out] byte[] state);
    [DllImport("user32.dll",SetLastError=true)] private static extern bool SetKeyboardState(byte[] state);
}
