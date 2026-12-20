using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using AirronExile.Core.Models;
using AirronExile.Core.Services;

namespace AirronExile.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0xAE01;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;

    private const byte VkControl = 0x11;
    private const byte VkC = 0x43;
    private const uint KeyeventfKeyup = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointStruct lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct
    {
        public int X;
        public int Y;
    }

    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _isRegistered;
    private bool _isProcessing;

    public event Action<ParsedPoe2Item, System.Windows.Point>? ItemCaptured;
    public event Action<string>? StatusMessage;

    public void Attach(System.Windows.Window window)
    {
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
    }

    public bool Register(string modifiersText, string keyText)
    {
        Unregister();
        if (_hwnd == IntPtr.Zero) return false;

        uint mods = ParseModifiers(modifiersText) | ModNoRepeat;
        if (!Enum.TryParse<Key>(keyText, true, out var key))
        {
            key = Key.D;
        }
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);

        _isRegistered = RegisterHotKey(_hwnd, HotkeyId, mods, vk);
        if (!_isRegistered)
        {
            StatusMessage?.Invoke($"Could not register global hotkey {modifiersText}+{keyText} (may be in use by another app).");
        }
        return _isRegistered;
    }

    public void Unregister()
    {
        if (_isRegistered && _hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, HotkeyId);
            _isRegistered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            _ = HandleHotkeyAsync();
        }
        return IntPtr.Zero;
    }

    private async Task HandleHotkeyAsync()
    {
        if (_isProcessing) return;
        _isProcessing = true;

        try
        {
            GetCursorPos(out var pt);
            var cursorPoint = new System.Windows.Point(pt.X, pt.Y);

            uint beforeSeq = GetClipboardSequenceNumber();

            // Send single GGG-permitted Ctrl+C to copy hovered item text
            await Task.Delay(30);
            keybd_event(VkControl, 0, 0, UIntPtr.Zero);
            keybd_event(VkC, 0, 0, UIntPtr.Zero);
            await Task.Delay(15);
            keybd_event(VkC, 0, KeyeventfKeyup, UIntPtr.Zero);
            keybd_event(VkControl, 0, KeyeventfKeyup, UIntPtr.Zero);

            // Wait up to 220ms for PoE2 to populate the clipboard
            for (int i = 0; i < 11; i++)
            {
                await Task.Delay(20);
                if (GetClipboardSequenceNumber() != beforeSeq) break;
            }

            string? clipText = null;
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsText())
                    {
                        clipText = System.Windows.Clipboard.GetText();
                    }
                }
                catch
                {
                    // Clipboard busy
                }
            });

            if (Poe2ItemParser.TryParse(clipText, out var parsed))
            {
                ItemCaptured?.Invoke(parsed, cursorPoint);
            }
            else
            {
                StatusMessage?.Invoke("Hotkey pressed, but clipboard did not contain a Path of Exile 2 item.");
            }
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke($"Price-check hotkey error: {ex.Message}");
        }
        finally
        {
            _isProcessing = false;
        }
    }

    private static uint ParseModifiers(string text)
    {
        uint mods = 0;
        foreach (string part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || part.Equals("Control", StringComparison.OrdinalIgnoreCase))
                mods |= ModControl;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase))
                mods |= ModAlt;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase))
                mods |= ModShift;
        }
        return mods == 0 ? ModControl : mods;
    }

    public void Dispose()
    {
        Unregister();
        _source?.RemoveHook(WndProc);
    }
}
