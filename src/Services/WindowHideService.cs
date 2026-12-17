using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using WindowsHider.Native;

namespace WindowsHider.Services
{
    public class HiddenWindowRecord
    {
        public IntPtr Hwnd { get; set; }
        public uint Pid { get; set; }
        public string ProgramKey { get; set; }
        public string ExeNameKey { get; set; }
        public bool WasMinimized { get; set; }
        public bool WasMaximized { get; set; }
        public bool WasFullscreen { get; set; }
        public bool WasForeground { get; set; }
    }

    public class WindowHideService
    {
        private readonly Dictionary<IntPtr, HiddenWindowRecord> _hiddenWindows = new Dictionary<IntPtr, HiddenWindowRecord>();
        private readonly uint _selfPid;

        public WindowHideService()
        {
            _selfPid = (uint)Process.GetCurrentProcess().Id;
        }

        public int HiddenWindowCount
        {
            get
            {
                PruneDeadWindows();
                return _hiddenWindows.Count;
            }
        }

        public bool IsProgramCurrentlyHidden(string programKey)
        {
            if (string.IsNullOrEmpty(programKey))
            {
                return false;
            }

            PruneDeadWindows();
            foreach (HiddenWindowRecord record in _hiddenWindows.Values)
            {
                if (string.Equals(record.ProgramKey, programKey, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(record.ExeNameKey, programKey, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        public HashSet<string> GetHiddenProgramKeys()
        {
            PruneDeadWindows();
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (HiddenWindowRecord record in _hiddenWindows.Values)
            {
                if (!string.IsNullOrEmpty(record.ProgramKey))
                {
                    keys.Add(record.ProgramKey);
                }
                if (!string.IsNullOrEmpty(record.ExeNameKey))
                {
                    keys.Add(record.ExeNameKey);
                }
            }
            return keys;
        }

        public HashSet<uint> HideMarkedPrograms(HashSet<string> markedProgramKeys, Action onFinished)
        {
            PruneDeadWindows();
            HashSet<uint> affectedPids = new HashSet<uint>();

            if (markedProgramKeys == null || markedProgramKeys.Count == 0)
            {
                if (onFinished != null)
                {
                    onFinished();
                }
                return affectedPids;
            }

            List<IntPtr> targets = WindowEnumerator.FindAllVisibleWindowsForProgramKeys(markedProgramKeys, _selfPid);
            if (targets.Count == 0)
            {
                if (onFinished != null)
                {
                    onFinished();
                }
                return affectedPids;
            }

            IntPtr foregroundHwnd = NativeMethods.GetForegroundWindow();
            List<HiddenWindowRecord> newRecords = new List<HiddenWindowRecord>();
            bool hasFullscreen = false;

            for (int i = 0; i < targets.Count; i++)
            {
                IntPtr hwnd = targets[i];
                if (_hiddenWindows.ContainsKey(hwnd))
                {
                    continue;
                }

                uint pid;
                NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
                uint realPid = WindowEnumerator.ResolveRealProcessId(hwnd, pid);

                string exePath = NativeMethods.TryGetProcessExePath(realPid);
                string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);

                HiddenWindowRecord rec = new HiddenWindowRecord();
                rec.Hwnd = hwnd;
                rec.Pid = realPid;
                rec.ProgramKey = ConfigService.NormalizeProgramKey(exePath, exeName);
                rec.ExeNameKey = ConfigService.NormalizeProgramKey(null, exeName);
                rec.WasMinimized = NativeMethods.IsIconic(hwnd);
                rec.WasMaximized = NativeMethods.IsZoomed(hwnd);
                rec.WasFullscreen = !rec.WasMinimized && IsFullscreenWindow(hwnd);
                rec.WasForeground = (hwnd == foregroundHwnd);

                _hiddenWindows[hwnd] = rec;
                newRecords.Add(rec);

                if (pid != 0) affectedPids.Add(pid);
                if (realPid != 0) affectedPids.Add(realPid);

                if (rec.WasFullscreen)
                {
                    hasFullscreen = true;
                }
            }

            if (newRecords.Count == 0)
            {
                if (onFinished != null)
                {
                    onFinished();
                }
                return affectedPids;
            }

            if (hasFullscreen)
            {
                // Release any exclusive game cursor clip and switch focus away before minimizing
                NativeMethods.ClipCursor(IntPtr.Zero);
                IntPtr shellHwnd = NativeMethods.GetShellWindow();
                if (shellHwnd != IntPtr.Zero)
                {
                    NativeMethods.SetForegroundWindow(shellHwnd);
                }

                for (int i = 0; i < newRecords.Count; i++)
                {
                    if (newRecords[i].WasFullscreen && NativeMethods.IsWindow(newRecords[i].Hwnd))
                    {
                        NativeMethods.ShowWindowAsync(newRecords[i].Hwnd, NativeMethods.SW_FORCEMINIMIZE);
                    }
                }

                if (Dispatcher.CurrentDispatcher != null && System.Windows.Application.Current != null)
                {
                    DispatcherTimer hideTimer = new DispatcherTimer();
                    hideTimer.Interval = TimeSpan.FromMilliseconds(120);
                    hideTimer.Tick += delegate(object sender, EventArgs e)
                    {
                        hideTimer.Stop();
                        PerformHideAndVerify(newRecords);
                        if (onFinished != null)
                        {
                            onFinished();
                        }
                    };
                    hideTimer.Start();
                }
                else
                {
                    System.Threading.Thread.Sleep(120);
                    PerformHideAndVerify(newRecords);
                    if (onFinished != null)
                    {
                        onFinished();
                    }
                }
            }
            else
            {
                PerformHideAndVerify(newRecords);
                if (onFinished != null)
                {
                    onFinished();
                }
            }

            return affectedPids;
        }

        public void RestoreAll()
        {
            PruneDeadWindows();
            if (_hiddenWindows.Count == 0)
            {
                return;
            }

            List<HiddenWindowRecord> records = new List<HiddenWindowRecord>(_hiddenWindows.Values);
            _hiddenWindows.Clear();

            IntPtr fgToRestore = IntPtr.Zero;
            for (int i = 0; i < records.Count; i++)
            {
                RestoreSingleRecord(records[i]);
                if (records[i].WasForeground)
                {
                    fgToRestore = records[i].Hwnd;
                }
            }

            if (fgToRestore != IntPtr.Zero && NativeMethods.IsWindow(fgToRestore))
            {
                NativeMethods.SetForegroundWindow(fgToRestore);
            }
        }

        public void RestoreProgram(string normalizedProgramKey)
        {
            if (string.IsNullOrEmpty(normalizedProgramKey))
            {
                return;
            }

            PruneDeadWindows();
            List<HiddenWindowRecord> matching = new List<HiddenWindowRecord>();
            foreach (HiddenWindowRecord rec in _hiddenWindows.Values)
            {
                if (string.Equals(rec.ProgramKey, normalizedProgramKey, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(rec.ExeNameKey, normalizedProgramKey, StringComparison.OrdinalIgnoreCase))
                {
                    matching.Add(rec);
                }
            }

            for (int i = 0; i < matching.Count; i++)
            {
                _hiddenWindows.Remove(matching[i].Hwnd);
                RestoreSingleRecord(matching[i]);
            }
        }

        public static bool IsFullscreenWindow(IntPtr hwnd)
        {
            NativeMethods.RECT winRect;
            if (!NativeMethods.GetWindowRect(hwnd, out winRect))
            {
                return false;
            }

            IntPtr hMonitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (hMonitor == IntPtr.Zero)
            {
                return false;
            }

            NativeMethods.MONITORINFO mi = new NativeMethods.MONITORINFO();
            mi.cbSize = Marshal.SizeOf(typeof(NativeMethods.MONITORINFO));
            if (!NativeMethods.GetMonitorInfoW(hMonitor, ref mi))
            {
                return false;
            }

            return winRect.Left <= mi.rcMonitor.Left &&
                   winRect.Top <= mi.rcMonitor.Top &&
                   winRect.Right >= mi.rcMonitor.Right &&
                   winRect.Bottom >= mi.rcMonitor.Bottom;
        }

        private void PerformHideAndVerify(List<HiddenWindowRecord> records)
        {
            for (int i = 0; i < records.Count; i++)
            {
                IntPtr hwnd = records[i].Hwnd;
                if (NativeMethods.IsWindow(hwnd))
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                    if (NativeMethods.IsWindowVisible(hwnd))
                    {
                        NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_HIDE);
                    }
                }
            }

            // Secondary verification pass for stubborn fullscreen games re-showing during mode change
            if (System.Windows.Application.Current != null)
            {
                DispatcherTimer verifyTimer = new DispatcherTimer();
                verifyTimer.Interval = TimeSpan.FromMilliseconds(160);
                verifyTimer.Tick += delegate(object sender, EventArgs e)
                {
                    verifyTimer.Stop();
                    for (int i = 0; i < records.Count; i++)
                    {
                        IntPtr hwnd = records[i].Hwnd;
                        if (_hiddenWindows.ContainsKey(hwnd) && NativeMethods.IsWindow(hwnd) && NativeMethods.IsWindowVisible(hwnd))
                        {
                            NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_HIDE);
                        }
                    }
                };
                verifyTimer.Start();
            }
        }

        private static void RestoreSingleRecord(HiddenWindowRecord rec)
        {
            if (!NativeMethods.IsWindow(rec.Hwnd))
            {
                return;
            }

            if (rec.WasMinimized)
            {
                NativeMethods.ShowWindow(rec.Hwnd, NativeMethods.SW_SHOWMINNOACTIVE);
            }
            else if (rec.WasMaximized || rec.WasFullscreen)
            {
                NativeMethods.ShowWindow(rec.Hwnd, NativeMethods.SW_SHOW);
                if (rec.WasMaximized)
                {
                    NativeMethods.ShowWindowAsync(rec.Hwnd, NativeMethods.SW_SHOWMAXIMIZED);
                }
                else
                {
                    NativeMethods.ShowWindowAsync(rec.Hwnd, NativeMethods.SW_RESTORE);
                }
            }
            else
            {
                NativeMethods.ShowWindow(rec.Hwnd, NativeMethods.SW_SHOW);
                NativeMethods.ShowWindowAsync(rec.Hwnd, NativeMethods.SW_RESTORE);
            }
        }

        private void PruneDeadWindows()
        {
            if (_hiddenWindows.Count == 0)
            {
                return;
            }

            List<IntPtr> dead = new List<IntPtr>();
            foreach (IntPtr hwnd in _hiddenWindows.Keys)
            {
                if (!NativeMethods.IsWindow(hwnd))
                {
                    dead.Add(hwnd);
                }
            }

            for (int i = 0; i < dead.Count; i++)
            {
                _hiddenWindows.Remove(dead[i]);
            }
        }
    }
}
