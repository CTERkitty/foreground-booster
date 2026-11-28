using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Fb.Core;

namespace Fb.App.Services;

/// <summary>
/// 全局热键 Ctrl+Alt+Shift+R = 紧急全部恢复。注册失败必须提示用户，不能静默。
/// 用 HwndSource 挂在主窗上；主窗隐藏到托盘时句柄仍有效，热键继续工作。
/// </summary>
public sealed class HotKeyService : IDisposable
{
    private const int HotKeyId = 0xFB01;
    private const int WmHotKey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint VkR = 0x52;

    private HwndSource? _source;
    private bool _registered;

    public event EventHandler? Pressed;

    public string GestureText => "Ctrl+Alt+Shift+R";

    public bool TryRegister(Window window, out string message)
    {
        try
        {
            var helper = new WindowInteropHelper(window);
            var hwnd = helper.EnsureHandle();
            _source ??= HwndSource.FromHwnd(hwnd);
            _source?.AddHook(WndProc);

            _registered = RegisterHotKey(hwnd, HotKeyId, ModControl | ModAlt | ModShift, VkR);
            if (_registered)
            {
                message = "已注册全局热键 " + GestureText + "（紧急全部恢复）。";
                Log.Info("event=hotkey-registered gesture=" + GestureText);
                return true;
            }

            var error = Marshal.GetLastWin32Error();
            message = "全局热键 " + GestureText + " 注册失败（Win32Error=" + error
                      + "，通常是被别的程序占用）。紧急恢复仍可用主窗按钮或托盘菜单。";
            Log.Warn("event=hotkey-register-failed error=" + error);
            return false;
        }
        catch (Exception ex)
        {
            message = "全局热键注册异常：" + ex.Message;
            Log.WriteNow(LogLevel.Warn, "event=hotkey-register-exception ex=\"" + Log.Flatten(ex) + "\"");
            return false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == HotKeyId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source is not null)
        {
            if (_registered)
            {
                try { UnregisterHotKey(_source.Handle, HotKeyId); } catch { /* 关闭路径不抛 */ }
            }

            _source.RemoveHook(WndProc);
            _source = null;
        }

        _registered = false;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
