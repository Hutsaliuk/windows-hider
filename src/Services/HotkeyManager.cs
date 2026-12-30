using System;
using System.Windows.Interop;
using WindowsHider.Models;
using WindowsHider.Native;

namespace WindowsHider.Services
{
    public class HotkeyManager : IDisposable
    {
        public const int HotkeyIdHide = 9001;
        public const int HotkeyIdShow = 9002;
        public const int HotkeyIdClose = 9003;

        private HwndSource _hwndSource;
        private IntPtr _hwnd;
        private HotkeyConfig _hideBinding;
        private HotkeyConfig _showBinding;
        private HotkeyConfig _closeBinding;
        private bool _hookAttached;
        private bool _isHideRegistered;
        private bool _isShowRegistered;
        private bool _isCloseRegistered;
        private bool _disposed;

        public event Action HideHotkeyPressed;
        public event Action ShowHotkeyPressed;
        public event Action CloseHotkeyPressed;

        public bool IsHideRegistered { get { return _isHideRegistered; } }
        public bool IsShowRegistered { get { return _isShowRegistered; } }
        public bool IsCloseRegistered { get { return _isCloseRegistered; } }

        public void Initialize(IntPtr windowHandle, HotkeyConfig hideBinding, HotkeyConfig showBinding)
        {
            Initialize(windowHandle, hideBinding, showBinding, null);
        }

        public void Initialize(IntPtr windowHandle, HotkeyConfig hideBinding, HotkeyConfig showBinding, HotkeyConfig closeBinding)
        {
            if (windowHandle == IntPtr.Zero)
            {
                throw new ArgumentException("windowHandle cannot be zero");
            }

            _hwnd = windowHandle;
            _hwndSource = HwndSource.FromHwnd(windowHandle);
            if (_hwndSource != null && !_hookAttached)
            {
                _hwndSource.AddHook(WndProc);
                _hookAttached = true;
            }

            _hideBinding = hideBinding != null ? hideBinding.Clone() : new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x43);
            _showBinding = showBinding != null ? showBinding.Clone() : new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x56);
            _closeBinding = closeBinding != null ? closeBinding.Clone() : new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x58);

            RegisterAll();
        }

        public bool RegisterAll()
        {
            UnregisterAll();
            if (_hwnd == IntPtr.Zero)
            {
                return false;
            }

            _isHideRegistered = NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdHide,
                _hideBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                _hideBinding.VirtualKey);

            _isShowRegistered = NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdShow,
                _showBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                _showBinding.VirtualKey);

            _isCloseRegistered = NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdClose,
                _closeBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                _closeBinding.VirtualKey);

            return _isHideRegistered && _isShowRegistered && _isCloseRegistered;
        }

        public bool TryUpdateHideHotkey(HotkeyConfig newBinding)
        {
            if (newBinding == null || _hwnd == IntPtr.Zero)
            {
                return false;
            }

            if (_isHideRegistered)
            {
                NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdHide);
                _isHideRegistered = false;
            }

            if (NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdHide,
                newBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                newBinding.VirtualKey))
            {
                _hideBinding = newBinding.Clone();
                _isHideRegistered = true;
                return true;
            }

            // Re-register previous binding if the new one failed
            _isHideRegistered = NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdHide,
                _hideBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                _hideBinding.VirtualKey);
            return false;
        }

        public bool TryUpdateShowHotkey(HotkeyConfig newBinding)
        {
            if (newBinding == null || _hwnd == IntPtr.Zero)
            {
                return false;
            }

            if (_isShowRegistered)
            {
                NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdShow);
                _isShowRegistered = false;
            }

            if (NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdShow,
                newBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                newBinding.VirtualKey))
            {
                _showBinding = newBinding.Clone();
                _isShowRegistered = true;
                return true;
            }

            _isShowRegistered = NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdShow,
                _showBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                _showBinding.VirtualKey);
            return false;
        }

        public bool TryUpdateCloseHotkey(HotkeyConfig newBinding)
        {
            if (newBinding == null || _hwnd == IntPtr.Zero)
            {
                return false;
            }

            if (_isCloseRegistered)
            {
                NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdClose);
                _isCloseRegistered = false;
            }

            if (NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdClose,
                newBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                newBinding.VirtualKey))
            {
                _closeBinding = newBinding.Clone();
                _isCloseRegistered = true;
                return true;
            }

            _isCloseRegistered = NativeMethods.RegisterHotKey(
                _hwnd,
                HotkeyIdClose,
                _closeBinding.Modifiers | NativeMethods.MOD_NOREPEAT,
                _closeBinding.VirtualKey);
            return false;
        }

        public void Suspend()
        {
            UnregisterAll();
        }

        public void Resume()
        {
            RegisterAll();
        }

        public void UnregisterAll()
        {
            if (_hwnd != IntPtr.Zero)
            {
                if (_isHideRegistered)
                {
                    NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdHide);
                    _isHideRegistered = false;
                }
                if (_isShowRegistered)
                {
                    NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdShow);
                    _isShowRegistered = false;
                }
                if (_isCloseRegistered)
                {
                    NativeMethods.UnregisterHotKey(_hwnd, HotkeyIdClose);
                    _isCloseRegistered = false;
                }
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_HOTKEY)
            {
                int id = wParam.ToInt32();
                if (id == HotkeyIdHide)
                {
                    handled = true;
                    Action handler = HideHotkeyPressed;
                    if (handler != null)
                    {
                        handler();
                    }
                }
                else if (id == HotkeyIdShow)
                {
                    handled = true;
                    Action handler = ShowHotkeyPressed;
                    if (handler != null)
                    {
                        handler();
                    }
                }
                else if (id == HotkeyIdClose)
                {
                    handled = true;
                    Action handler = CloseHotkeyPressed;
                    if (handler != null)
                    {
                        handler();
                    }
                }
            }
            return IntPtr.Zero;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            UnregisterAll();
            if (_hwndSource != null && _hookAttached)
            {
                _hwndSource.RemoveHook(WndProc);
                _hookAttached = false;
            }
        }
    }
}
