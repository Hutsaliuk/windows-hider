using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WindowsHider.Native;

namespace WindowsHider.Services
{
    public class DiscoveredProgram
    {
        public string ProgramKey { get; set; }
        public string ExePath { get; set; }
        public string ExeName { get; set; }
        public string DisplayName { get; set; }
        public ImageSource Icon { get; set; }
        public List<IntPtr> WindowHandles { get; set; }
        public HashSet<uint> ProcessIds { get; set; }

        public DiscoveredProgram()
        {
            WindowHandles = new List<IntPtr>();
            ProcessIds = new HashSet<uint>();
        }
    }

    public class WindowEnumerator
    {
        private static readonly HashSet<string> ExcludedClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Progman",
            "WorkerW",
            "Shell_TrayWnd",
            "Shell_SecondaryTrayWnd",
            "Windows.UI.Core.CoreWindow",
            "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland",
            "XamlExplorerHostIslandWindow",
            "MultitaskingViewFrame",
            "ForegroundStaging",
            "Shell_Dim",
            "EdgeUiInputTopWndClass",
            "EdgeUiInputWndClass"
        };

        private static readonly object FrameCacheLock = new object();
        private static readonly Dictionary<IntPtr, uint> FrameHostChildPidCache = new Dictionary<IntPtr, uint>();

        private readonly Dictionary<string, ImageSource> _iconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _friendlyNameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly uint _currentPid;

        public WindowEnumerator()
        {
            _currentPid = (uint)Process.GetCurrentProcess().Id;
        }

        public List<DiscoveredProgram> GetOpenPrograms()
        {
            Dictionary<string, DiscoveredProgram> programsByKey = new Dictionary<string, DiscoveredProgram>(StringComparer.OrdinalIgnoreCase);

            NativeMethods.EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (!NativeMethods.IsWindowVisible(hwnd))
                {
                    return true;
                }

                if (IsCloakedWindow(hwnd))
                {
                    return true;
                }

                string className = NativeMethods.GetWindowClassName(hwnd);
                if (ExcludedClasses.Contains(className))
                {
                    return true;
                }

                long exStyle = NativeMethods.GetWindowLongSafe(hwnd, NativeMethods.GWL_EXSTYLE);
                bool isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
                bool isToolWindow = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
                if (isToolWindow && !isAppWindow)
                {
                    return true;
                }

                IntPtr owner = NativeMethods.GetWindow(hwnd, NativeMethods.GW_OWNER);
                if (owner != IntPtr.Zero && !isAppWindow)
                {
                    return true;
                }

                string title = NativeMethods.GetWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(title))
                {
                    return true;
                }

                NativeMethods.RECT rect;
                if (NativeMethods.GetWindowRect(hwnd, out rect))
                {
                    if ((rect.Right - rect.Left) <= 1 || (rect.Bottom - rect.Top) <= 1)
                    {
                        return true;
                    }
                }

                uint pid;
                NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0 || pid == _currentPid)
                {
                    return true;
                }

                uint effectivePid = ResolveRealProcessId(hwnd, pid);
                if (effectivePid == 0 || effectivePid == _currentPid)
                {
                    return true;
                }

                string exePath = NativeMethods.TryGetProcessExePath(effectivePid);
                string exeName = string.IsNullOrEmpty(exePath)
                    ? string.Empty
                    : Path.GetFileName(exePath);

                if (string.IsNullOrEmpty(exeName))
                {
                    return true;
                }

                if (string.Equals(exeName, "TextInputHost.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(exeName, "ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(exeName, "SearchHost.exe", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(exeName, "StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                string key = ConfigService.NormalizeProgramKey(exePath, exeName);
                DiscoveredProgram item;
                if (!programsByKey.TryGetValue(key, out item))
                {
                    item = new DiscoveredProgram();
                    item.ProgramKey = key;
                    item.ExePath = exePath;
                    item.ExeName = exeName;
                    item.DisplayName = ResolveFriendlyName(exePath, exeName, title);
                    item.Icon = GetOrLoadIcon(exePath);
                    programsByKey[key] = item;
                }

                item.WindowHandles.Add(hwnd);
                item.ProcessIds.Add(effectivePid);
                item.ProcessIds.Add(pid);
                return true;
            }, IntPtr.Zero);

            return new List<DiscoveredProgram>(programsByKey.Values);
        }

        public static List<IntPtr> FindAllVisibleWindowsForProgramKeys(HashSet<string> targetKeys, uint selfPid)
        {
            List<IntPtr> result = new List<IntPtr>();
            if (targetKeys == null || targetKeys.Count == 0)
            {
                return result;
            }

            NativeMethods.EnumWindows(delegate(IntPtr hwnd, IntPtr lParam)
            {
                if (!NativeMethods.IsWindowVisible(hwnd))
                {
                    return true;
                }

                if (IsCloakedWindow(hwnd))
                {
                    return true;
                }

                string className = NativeMethods.GetWindowClassName(hwnd);
                if (ExcludedClasses.Contains(className))
                {
                    return true;
                }

                uint pid;
                NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
                if (pid == 0 || pid == selfPid)
                {
                    return true;
                }

                uint effectivePid = ResolveRealProcessId(hwnd, pid);
                if (effectivePid == 0 || effectivePid == selfPid)
                {
                    return true;
                }

                string exePath = NativeMethods.TryGetProcessExePath(effectivePid);
                string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);
                string fullKey = ConfigService.NormalizeProgramKey(exePath, exeName);
                string nameOnlyKey = ConfigService.NormalizeProgramKey(null, exeName);

                if (targetKeys.Contains(fullKey) || (!string.IsNullOrEmpty(nameOnlyKey) && targetKeys.Contains(nameOnlyKey)))
                {
                    result.Add(hwnd);
                }

                return true;
            }, IntPtr.Zero);

            return result;
        }

        public static uint ResolveRealProcessId(IntPtr hwnd, uint topLevelPid)
        {
            string exePath = NativeMethods.TryGetProcessExePath(topLevelPid);
            string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);
            if (!string.Equals(exeName, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
            {
                return topLevelPid;
            }

            uint childRealPid = 0;
            NativeMethods.EnumChildWindows(hwnd, delegate(IntPtr childHwnd, IntPtr lParam)
            {
                uint cPid;
                NativeMethods.GetWindowThreadProcessId(childHwnd, out cPid);
                if (cPid != 0 && cPid != topLevelPid)
                {
                    childRealPid = cPid;
                    return false;
                }
                return true;
            }, IntPtr.Zero);

            if (childRealPid != 0)
            {
                lock (FrameCacheLock)
                {
                    FrameHostChildPidCache[hwnd] = childRealPid;
                }
                return childRealPid;
            }

            // When minimized, ApplicationFrameHost detaches the CoreWindow; use cached PID or title lookup
            lock (FrameCacheLock)
            {
                uint cachedPid;
                if (FrameHostChildPidCache.TryGetValue(hwnd, out cachedPid) &&
                    cachedPid != 0 &&
                    !string.IsNullOrEmpty(NativeMethods.TryGetProcessExePath(cachedPid)))
                {
                    return cachedPid;
                }
            }

            string title = NativeMethods.GetWindowTitle(hwnd);
            if (!string.IsNullOrEmpty(title))
            {
                IntPtr coreHwnd = NativeMethods.FindWindowExW(IntPtr.Zero, IntPtr.Zero, "Windows.UI.Core.CoreWindow", title);
                if (coreHwnd != IntPtr.Zero)
                {
                    uint corePid;
                    NativeMethods.GetWindowThreadProcessId(coreHwnd, out corePid);
                    if (corePid != 0 && corePid != topLevelPid)
                    {
                        lock (FrameCacheLock)
                        {
                            FrameHostChildPidCache[hwnd] = corePid;
                        }
                        return corePid;
                    }
                }
            }

            return topLevelPid;
        }

        public static bool IsCloakedWindow(IntPtr hwnd)
        {
            int cloaked = 0;
            int hr = NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, sizeof(int));
            return hr == 0 && cloaked != 0;
        }

        public static bool IsExcludedShellClass(string className)
        {
            return ExcludedClasses.Contains(className);
        }

        public ImageSource GetOrLoadIcon(string exePath)
        {
            if (string.IsNullOrEmpty(exePath))
            {
                return null;
            }

            ImageSource cached;
            if (_iconCache.TryGetValue(exePath, out cached))
            {
                return cached;
            }

            ImageSource loaded = ExtractIconFromPath(exePath);
            _iconCache[exePath] = loaded;
            return loaded;
        }

        private string ResolveFriendlyName(string exePath, string exeName, string fallbackTitle)
        {
            if (!string.IsNullOrEmpty(exePath))
            {
                string cached;
                if (_friendlyNameCache.TryGetValue(exePath, out cached))
                {
                    return cached;
                }

                try
                {
                    FileVersionInfo info = FileVersionInfo.GetVersionInfo(exePath);
                    if (info != null && !string.IsNullOrWhiteSpace(info.FileDescription))
                    {
                        string desc = info.FileDescription.Trim();
                        _friendlyNameCache[exePath] = desc;
                        return desc;
                    }
                    if (info != null && !string.IsNullOrWhiteSpace(info.ProductName))
                    {
                        string prod = info.ProductName.Trim();
                        _friendlyNameCache[exePath] = prod;
                        return prod;
                    }
                }
                catch
                {
                }
            }

            if (!string.IsNullOrWhiteSpace(exeName))
            {
                return Path.GetFileNameWithoutExtension(exeName);
            }

            return fallbackTitle;
        }

        private static ImageSource ExtractIconFromPath(string exePath)
        {
            try
            {
                NativeMethods.SHFILEINFO shfi = new NativeMethods.SHFILEINFO();
                uint flags = NativeMethods.SHGFI_ICON | NativeMethods.SHGFI_LARGEICON;
                if (!File.Exists(exePath))
                {
                    flags |= NativeMethods.SHGFI_USEFILEATTRIBUTES;
                }

                IntPtr res = NativeMethods.SHGetFileInfoW(
                    exePath,
                    NativeMethods.FILE_ATTRIBUTE_NORMAL,
                    ref shfi,
                    (uint)Marshal.SizeOf(typeof(NativeMethods.SHFILEINFO)),
                    flags);

                if (res != IntPtr.Zero && shfi.hIcon != IntPtr.Zero)
                {
                    try
                    {
                        BitmapSource src = Imaging.CreateBitmapSourceFromHIcon(
                            shfi.hIcon,
                            Int32Rect.Empty,
                            BitmapSizeOptions.FromWidthAndHeight(32, 32));
                        src.Freeze();
                        return src;
                    }
                    finally
                    {
                        NativeMethods.DestroyIcon(shfi.hIcon);
                    }
                }
            }
            catch
            {
            }

            return null;
        }
    }
}
