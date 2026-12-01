using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace ClassInk.Windows;

public sealed class HotkeyService : IDisposable
{
    private readonly HwndSource source;
    private readonly List<int> registered = new();
    public event Action<int>? Pressed;
    public HotkeyService(IntPtr handle)
    {
        source = HwndSource.FromHwnd(handle) ?? throw new InvalidOperationException("ウィンドウがありません。");
        source.AddHook(Hook);
    }
    public IReadOnlyList<string> Configure(string[] gestures)
    {
        if (gestures.Length != 4) throw new ArgumentException("4個のショートカットが必要です。");
        var converter = new KeyGestureConverter();
        var parsed = gestures.Select(s => converter.ConvertFromInvariantString(s) as KeyGesture ?? throw new ArgumentException($"無効なキー: {s}")).ToArray();
        if (parsed.Select(g => (g.Key, g.Modifiers)).Distinct().Count() != 4) throw new ArgumentException("同じショートカットを複数の機能に割り当てられません。");
        if (parsed.Any(g => g.Modifiers == ModifierKeys.None)) throw new ArgumentException("修飾キーを含めてください。");
        UnregisterAll();
        var errors = new List<string>();
        for (var i = 0; i < parsed.Length; i++)
        {
            var gesture = parsed[i]; uint modifiers = 0x4000; // MOD_NOREPEAT
            if (gesture.Modifiers.HasFlag(ModifierKeys.Alt)) modifiers |= 1;
            if (gesture.Modifiers.HasFlag(ModifierKeys.Control)) modifiers |= 2;
            if (gesture.Modifiers.HasFlag(ModifierKeys.Shift)) modifiers |= 4;
            if (gesture.Modifiers.HasFlag(ModifierKeys.Windows)) modifiers |= 8;
            if (RegisterHotKey(source.Handle, 0x5100 + i, modifiers, (uint)KeyInterop.VirtualKeyFromKey(gesture.Key))) registered.Add(0x5100 + i);
            else errors.Add($"{gestures[i]} を登録できません（競合またはOS予約、エラー {Marshal.GetLastWin32Error()}）。");
        }
        return errors;
    }
    private IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0312 && registered.Contains(wParam.ToInt32())) { handled = true; Pressed?.Invoke(wParam.ToInt32() - 0x5100); }
        return IntPtr.Zero;
    }
    private void UnregisterAll() { foreach (var id in registered) UnregisterHotKey(source.Handle, id); registered.Clear(); }
    public void Dispose() { UnregisterAll(); source.RemoveHook(Hook); }
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
