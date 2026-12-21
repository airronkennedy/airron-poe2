using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using AirronExile.Core.Models;
using AirronExile.Core.Services;

namespace AirronExile.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int WmClipboardUpdate = 0x031D;
    private const int HotkeyIdPriceCheck = 0xAE01;
    private const int HotkeyIdLegendBar = 0xAE02;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;

    private const byte VkControl = 0x11;
    private const byte VkMenu = 0x12;
    private const byte VkC = 0x43;
    private const uint VkF8 = 0x77;
    private const uint KeyeventfKeyup = 0x0002;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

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
    private bool _isPriceHotkeyRegistered;
    private bool _isLegendHotkeyRegistered;
    private bool _clipboardListenerActive;
    private bool _isProcessingHotkey;
    private byte _registeredTriggerVk = 0x44;
    private DateTime _suppressClipboardUntilUtc = DateTime.MinValue;
    private string _lastParsedRaw = string.Empty;
    private DateTime _lastParsedAtUtc = DateTime.MinValue;

    public bool AutoClipboardEnabled { get; set; } = true;
    public bool OverlayEnabled { get; set; } = true;

    public event Action<ParsedPoe2Item, System.Windows.Point>? ItemCaptured;
    public event Action? LegendBarToggleRequested;
    public event Action<string>? StatusMessage;

    public void Attach(System.Windows.Window window)
    {
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        if (_hwnd != IntPtr.Zero && !_clipboardListenerActive)
        {
            _clipboardListenerActive = AddClipboardFormatListener(_hwnd);
        }

        if (_hwnd != IntPtr.Zero && !_isLegendHotkeyRegistered)
        {
            _isLegendHotkeyRegistered = RegisterHotKey(_hwnd, HotkeyIdLegendBar, ModNoRepeat, VkF8);
        }
    }

    public void SuppressClipboardBriefly(int milliseconds = 500)
    {
        _suppressClipboardUntilUtc = DateTime.UtcNow.AddMilliseconds(milliseconds);
    }

    public bool Register(string modifiersText, string keyText)
    {
        UnregisterPriceHotkey();
        if (_hwnd == IntPtr.Zero) return false;

        if (string.IsNullOrWhiteSpace(keyText) ||
            keyText.Equals("None", StringComparison.OrdinalIgnoreCase) ||
            modifiersText.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        uint mods = ParseModifiers(modifiersText) | ModNoRepeat;
        if (!Enum.TryParse<Key>(keyText, true, out var key))
        {
            key = Key.D;
        }
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        _registeredTriggerVk = (byte)(vk & 0xFF);

        _isPriceHotkeyRegistered = RegisterHotKey(_hwnd, HotkeyIdPriceCheck, mods, vk);
        if (!_isPriceHotkeyRegistered)
        {
            StatusMessage?.Invoke($"Could not register global hotkey {modifiersText}+{keyText} (may be in use). Ctrl+C auto-clipboard still works.");
        }
        return _isPriceHotkeyRegistered;
    }

    public void Unregister()
    {
        UnregisterPriceHotkey();
    }

    private void UnregisterPriceHotkey()
    {
        if (_isPriceHotkeyRegistered && _hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, HotkeyIdPriceCheck);
            _isPriceHotkeyRegistered = false;
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyIdPriceCheck)
            {
                handled = true;
                if (OverlayEnabled)
                {
                    _ = HandleHotkeyAsync();
                }
            }
            else if (id == HotkeyIdLegendBar)
            {
                handled = true;
                LegendBarToggleRequested?.Invoke();
            }
        }
        else if (msg == WmClipboardUpdate)
        {
            if (OverlayEnabled && AutoClipboardEnabled && !_isProcessingHotkey && DateTime.UtcNow >= _suppressClipboardUntilUtc)
            {
                _ = HandlePassiveClipboardUpdateAsync();
            }
        }
        return IntPtr.Zero;
    }

    private async Task HandlePassiveClipboardUpdateAsync()
    {
        try
        {
            await Task.Delay(25);
            string? clipText = await ReadClipboardTextSafeAsync();
            if (string.IsNullOrWhiteSpace(clipText)) return;

            if (clipText == _lastParsedRaw && (DateTime.UtcNow - _lastParsedAtUtc).TotalMilliseconds < 350)
            {
                return;
            }

            if (Poe2ItemParser.TryParse(clipText, out var parsed))
            {
                _lastParsedRaw = clipText;
                _lastParsedAtUtc = DateTime.UtcNow;
                GetCursorPos(out var pt);
                ItemCaptured?.Invoke(parsed, new System.Windows.Point(pt.X, pt.Y));
            }
        }
        catch
        {
            // Clipboard busy or non-text content
        }
    }

    private async Task HandleHotkeyAsync()
    {
        if (_isProcessingHotkey) return;
        _isProcessingHotkey = true;

        try
        {
            GetCursorPos(out var pt);
            var cursorPoint = new System.Windows.Point(pt.X, pt.Y);

            uint beforeSeq = GetClipboardSequenceNumber();

            keybd_event(_registeredTriggerVk, 0, KeyeventfKeyup, UIntPtr.Zero);
            if ((GetAsyncKeyState(VkMenu) & 0x8000) != 0)
            {
                keybd_event(VkMenu, 0, KeyeventfKeyup, UIntPtr.Zero);
            }
            await Task.Delay(45);

            bool ctrlAlreadyDown = (GetAsyncKeyState(VkControl) & 0x8000) != 0;
            if (!ctrlAlreadyDown)
            {
                keybd_event(VkControl, 0, 0, UIntPtr.Zero);
                await Task.Delay(10);
            }

            keybd_event(VkC, 0, 0, UIntPtr.Zero);
            await Task.Delay(18);
            keybd_event(VkC, 0, KeyeventfKeyup, UIntPtr.Zero);

            if (!ctrlAlreadyDown)
            {
                await Task.Delay(10);
                keybd_event(VkControl, 0, KeyeventfKeyup, UIntPtr.Zero);
            }

            for (int i = 0; i < 12; i++)
            {
                await Task.Delay(20);
                if (GetClipboardSequenceNumber() != beforeSeq) break;
            }

            string? clipText = await ReadClipboardTextSafeAsync();
            if (Poe2ItemParser.TryParse(clipText, out var parsed))
            {
                _lastParsedRaw = clipText ?? string.Empty;
                _lastParsedAtUtc = DateTime.UtcNow;
                ItemCaptured?.Invoke(parsed, cursorPoint);
            }
            else
            {
                StatusMessage?.Invoke("Hotkey pressed, but no PoE2 item was hovered. Tip: Hover an item and press Ctrl+C.");
            }
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke($"Price-check hotkey error: {ex.Message}");
        }
        finally
        {
            _isProcessingHotkey = false;
        }
    }

    private static async Task<string?> ReadClipboardTextSafeAsync()
    {
        string? clipText = null;
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    if (System.Windows.Clipboard.ContainsText())
                    {
                        clipText = System.Windows.Clipboard.GetText();
                    }
                    break;
                }
                catch
                {
                    Thread.Sleep(15);
                }
            }
        });
        return clipText;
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
        return mods;
    }

    public void Dispose()
    {
        UnregisterPriceHotkey();
        if (_isLegendHotkeyRegistered && _hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, HotkeyIdLegendBar);
            _isLegendHotkeyRegistered = false;
        }
        if (_clipboardListenerActive && _hwnd != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(_hwnd);
            _clipboardListenerActive = false;
        }
        _source?.RemoveHook(WndProc);
    }
}
