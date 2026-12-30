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
        public IntPtr CoreHwnd { get; set; }
        public uint Pid { get; set; }
        public string ProgramKey { get; set; }
        public string ExeNameKey { get; set; }
        public bool WasMinimized { get; set; }
        public bool WasMaximized { get; set; }
        public bool WasFullscreen { get; set; }
        public bool WasForeground { get; set; }
        public bool IsAppFrame { get; set; }
        public long OriginalExStyle { get; set; }
        public bool ExStyleModified { get; set; }
        public bool ShellCloaked { get; set; }
        public Guid OriginalDesktopId { get; set; }
        public bool MovedVirtualDesktop { get; set; }
        public int ZOrderIndex { get; set; }
        public DateTime HiddenAtUtc { get; set; }
    }

    public class WindowHideService : IDisposable
    {
        private readonly Dictionary<IntPtr, HiddenWindowRecord> _hiddenWindows = new Dictionary<IntPtr, HiddenWindowRecord>();
        private readonly uint _selfPid;
        private RecoveryJournalService _journal;
        private AudioMuteService _audioMuteService;
        private Guid _createdParkingDesktopId = Guid.Empty;

        public WindowHideService()
        {
            _selfPid = (uint)Process.GetCurrentProcess().Id;
        }

        public void AttachJournal(RecoveryJournalService journal, AudioMuteService audioMuteService)
        {
            _journal = journal;
            _audioMuteService = audioMuteService;
        }

        public void PersistJournal()
        {
            if (_journal == null)
            {
                return;
            }

            IEnumerable<string> mutedKeys = (_audioMuteService != null)
                ? _audioMuteService.GetMutedProgramKeys()
                : null;
            _journal.Save(_hiddenWindows.Values, mutedKeys, _createdParkingDesktopId);
        }

        public void RecoverFromPreviousSession(RecoveryJournalService journal, AudioMuteService audioMuteService)
        {
            if (journal == null)
            {
                return;
            }

            RecoveryStateData data = journal.Load();
            if (data == null)
            {
                return;
            }

            Guid parsedParking;
            if (!string.IsNullOrEmpty(data.CreatedParkingDesktopId) && TryParseGuid(data.CreatedParkingDesktopId, out parsedParking))
            {
                _createdParkingDesktopId = parsedParking;
            }

            for (int i = 0; i < data.HiddenWindows.Count; i++)
            {
                RecoveryWindowEntry entry = data.HiddenWindows[i];
                if (entry == null || entry.Hwnd == 0)
                {
                    continue;
                }

                IntPtr hwnd = new IntPtr(entry.Hwnd);
                if (!NativeMethods.IsWindow(hwnd))
                {
                    continue;
                }

                uint pid;
                NativeMethods.GetWindowThreadProcessId(hwnd, out pid);
                uint realPid = WindowEnumerator.ResolveRealProcessId(hwnd, pid);
                if (realPid == 0 || realPid != entry.Pid)
                {
                    continue;
                }

                string exePath = NativeMethods.TryGetProcessExePath(realPid);
                string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);
                string currentKey = ConfigService.NormalizeProgramKey(exePath, exeName);
                if (!string.Equals(currentKey, entry.ProgramKey, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool stillHidden = !NativeMethods.IsWindowVisible(hwnd) ||
                                   WindowEnumerator.IsCloakedWindow(hwnd) ||
                                   entry.ExStyleModified ||
                                   entry.MovedVirtualDesktop;
                if (!stillHidden)
                {
                    continue;
                }

                Guid origDesktopId;
                TryParseGuid(entry.OriginalDesktopId, out origDesktopId);

                HiddenWindowRecord rec = new HiddenWindowRecord();
                rec.Hwnd = hwnd;
                rec.CoreHwnd = new IntPtr(entry.CoreHwnd);
                rec.Pid = realPid;
                rec.ProgramKey = entry.ProgramKey;
                rec.ExeNameKey = entry.ExeNameKey;
                rec.WasMinimized = entry.WasMinimized;
                rec.WasMaximized = entry.WasMaximized;
                rec.WasFullscreen = entry.WasFullscreen;
                rec.IsAppFrame = entry.IsAppFrame;
                rec.OriginalExStyle = entry.OriginalExStyle;
                rec.ExStyleModified = entry.ExStyleModified;
                rec.ShellCloaked = entry.ShellCloaked;
                rec.OriginalDesktopId = origDesktopId;
                rec.MovedVirtualDesktop = entry.MovedVirtualDesktop;
                rec.ZOrderIndex = entry.ZOrderIndex;
                rec.HiddenAtUtc = DateTime.UtcNow;

                _hiddenWindows[hwnd] = rec;
            }

            if (audioMuteService != null)
            {
                audioMuteService.AdoptOrUnmuteRecoveredKeys(data.MutedProgramKeys, GetHiddenProgramKeys());
            }

            CleanupParkingDesktopIfUnused();
            PersistJournal();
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
            uint fgPid = 0;
            if (foregroundHwnd != IntPtr.Zero)
            {
                NativeMethods.GetWindowThreadProcessId(foregroundHwnd, out fgPid);
            }
            bool selfWasForeground = (fgPid == _selfPid);

            List<HiddenWindowRecord> newRecords = new List<HiddenWindowRecord>();
            bool hasFullscreen = false;
            bool anyWasForeground = false;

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
                string className = NativeMethods.GetWindowClassName(hwnd);

                HiddenWindowRecord rec = new HiddenWindowRecord();
                rec.Hwnd = hwnd;
                rec.Pid = realPid;
                rec.ProgramKey = ConfigService.NormalizeProgramKey(exePath, exeName);
                rec.ExeNameKey = ConfigService.NormalizeProgramKey(null, exeName);
                rec.WasMinimized = NativeMethods.IsIconic(hwnd);
                rec.WasMaximized = NativeMethods.IsZoomed(hwnd);
                rec.WasFullscreen = !rec.WasMinimized && IsFullscreenWindow(hwnd);
                rec.WasForeground = (hwnd == foregroundHwnd);
                rec.IsAppFrame = string.Equals(className, "ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase);
                rec.OriginalExStyle = NativeMethods.GetWindowLongSafe(hwnd, NativeMethods.GWL_EXSTYLE);
                rec.ZOrderIndex = i;
                rec.HiddenAtUtc = DateTime.UtcNow;

                if (rec.WasForeground)
                {
                    anyWasForeground = true;
                }

                _hiddenWindows[hwnd] = rec;
                newRecords.Add(rec);

                if (pid != 0) affectedPids.Add(pid);
                if (realPid != 0) affectedPids.Add(realPid);

                if (rec.WasFullscreen && !rec.IsAppFrame)
                {
                    hasFullscreen = true;
                }
            }

            if (selfWasForeground && !anyWasForeground && newRecords.Count > 0)
            {
                // User clicked Hide Now in Windows Hider: remember top-most visible hidden window to restore focus to it
                for (int i = 0; i < newRecords.Count; i++)
                {
                    if (!newRecords[i].WasMinimized)
                    {
                        newRecords[i].WasForeground = true;
                        anyWasForeground = true;
                        break;
                    }
                }
                if (!anyWasForeground)
                {
                    newRecords[0].WasForeground = true;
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
                    if (newRecords[i].WasFullscreen && !newRecords[i].IsAppFrame && NativeMethods.IsWindow(newRecords[i].Hwnd))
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
                CleanupParkingDesktopIfUnused();
                PersistJournal();
                return;
            }

            List<HiddenWindowRecord> records = new List<HiddenWindowRecord>(_hiddenWindows.Values);
            _hiddenWindows.Clear();

            // Restore from bottom-most to top-most so original Z-order is preserved above background windows
            records.Sort(delegate(HiddenWindowRecord a, HiddenWindowRecord b)
            {
                return b.ZOrderIndex.CompareTo(a.ZOrderIndex);
            });

            IntPtr fgToRestore = IntPtr.Zero;
            bool fgKeepTopmost = false;
            bool fgWasAppFrame = false;

            for (int i = 0; i < records.Count; i++)
            {
                HiddenWindowRecord rec = records[i];
                RestoreSingleRecord(rec);

                bool keepTopmost = (rec.OriginalExStyle & (long)NativeMethods.WS_EX_TOPMOST) != 0;
                if (!rec.WasMinimized && NativeMethods.IsWindow(rec.Hwnd))
                {
                    NativeMethods.RaiseAboveNormalWindows(rec.Hwnd, keepTopmost);
                }

                if (rec.WasForeground)
                {
                    fgToRestore = rec.Hwnd;
                    fgKeepTopmost = keepTopmost;
                    fgWasAppFrame = rec.IsAppFrame;
                }
            }

            ShellViewService.TryCleanupParkingDesktop(ref _createdParkingDesktopId);

            if (fgToRestore != IntPtr.Zero && NativeMethods.IsWindow(fgToRestore))
            {
                NativeMethods.RaiseAboveNormalWindows(fgToRestore, fgKeepTopmost);
                NativeMethods.ForceForegroundWindow(fgToRestore);
                if (fgWasAppFrame && NativeMethods.GetForegroundWindow() != fgToRestore)
                {
                    ShellViewService.TryActivateView(fgToRestore);
                }
            }

            PersistJournal();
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

            matching.Sort(delegate(HiddenWindowRecord a, HiddenWindowRecord b)
            {
                return b.ZOrderIndex.CompareTo(a.ZOrderIndex);
            });

            for (int i = 0; i < matching.Count; i++)
            {
                HiddenWindowRecord rec = matching[i];
                _hiddenWindows.Remove(rec.Hwnd);
                RestoreSingleRecord(rec);
                if (!rec.WasMinimized && NativeMethods.IsWindow(rec.Hwnd))
                {
                    bool keepTopmost = (rec.OriginalExStyle & (long)NativeMethods.WS_EX_TOPMOST) != 0;
                    NativeMethods.RaiseAboveNormalWindows(rec.Hwnd, keepTopmost);
                }
            }

            CleanupParkingDesktopIfUnused();
            PersistJournal();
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
                HiddenWindowRecord rec = records[i];
                IntPtr hwnd = rec.Hwnd;
                rec.HiddenAtUtc = DateTime.UtcNow;

                if (!NativeMethods.IsWindow(hwnd))
                {
                    continue;
                }

                if (rec.IsAppFrame)
                {
                    IntPtr coreHwnd;
                    Guid origDesktopId;
                    bool movedDesktop;
                    bool hiddenOk = ShellViewService.TryHideUwpFrame(
                        hwnd,
                        out coreHwnd,
                        out origDesktopId,
                        out movedDesktop,
                        ref _createdParkingDesktopId);

                    rec.CoreHwnd = coreHwnd;
                    rec.OriginalDesktopId = origDesktopId;
                    rec.MovedVirtualDesktop = movedDesktop;
                    rec.ShellCloaked = hiddenOk || WindowEnumerator.IsCloakedWindow(hwnd);
                }
                else
                {
                    NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                    TaskbarListService.DeleteTab(hwnd);

                    if (NativeMethods.IsWindowVisible(hwnd))
                    {
                        NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_HIDE);
                    }
                }
            }

            PersistJournal();

            // Verification passes for stubborn fullscreen games and UWP taskbar re-syncs
            if (System.Windows.Application.Current != null)
            {
                ScheduleVerifyPass(records, 200);
                ScheduleVerifyPass(records, 480);
            }
        }

        private void ScheduleVerifyPass(List<HiddenWindowRecord> records, int delayMs)
        {
            DispatcherTimer verifyTimer = new DispatcherTimer();
            verifyTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
            verifyTimer.Tick += delegate(object sender, EventArgs e)
            {
                verifyTimer.Stop();
                for (int i = 0; i < records.Count; i++)
                {
                    HiddenWindowRecord rec = records[i];
                    IntPtr hwnd = rec.Hwnd;
                    if (_hiddenWindows.ContainsKey(hwnd) && NativeMethods.IsWindow(hwnd))
                    {
                        if (rec.IsAppFrame)
                        {
                            if (!WindowEnumerator.IsCloakedWindow(hwnd))
                            {
                                IntPtr core;
                                Guid origDesktop;
                                bool moved;
                                ShellViewService.TryHideUwpFrame(hwnd, out core, out origDesktop, out moved, ref _createdParkingDesktopId);
                                if (core != IntPtr.Zero) rec.CoreHwnd = core;
                                if (rec.OriginalDesktopId == Guid.Empty && origDesktop != Guid.Empty) rec.OriginalDesktopId = origDesktop;
                                if (moved) rec.MovedVirtualDesktop = true;
                            }
                        }
                        else if (NativeMethods.IsWindowVisible(hwnd))
                        {
                            NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_HIDE);
                        }
                    }
                }
            };
            verifyTimer.Start();
        }

        private static void RestoreStylesAndShell(HiddenWindowRecord rec)
        {
            if (rec.ShellCloaked || rec.IsAppFrame || rec.MovedVirtualDesktop)
            {
                ShellViewService.TryRestoreUwpFrame(rec.Hwnd, rec.CoreHwnd, rec.OriginalDesktopId, rec.MovedVirtualDesktop);
            }

            if (rec.ExStyleModified)
            {
                NativeMethods.SetWindowLongSafe(rec.Hwnd, NativeMethods.GWL_EXSTYLE, rec.OriginalExStyle);
                NativeMethods.SetWindowPos(
                    rec.Hwnd,
                    IntPtr.Zero,
                    0, 0, 0, 0,
                    NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
            }

            TaskbarListService.AddTab(rec.Hwnd);
        }

        private static void ShowWindowRespectingHungState(IntPtr hwnd, int nCmdShow)
        {
            if (NativeMethods.IsHungAppWindow(hwnd))
            {
                NativeMethods.ShowWindowAsync(hwnd, nCmdShow);
            }
            else
            {
                NativeMethods.ShowWindow(hwnd, nCmdShow);
            }
        }

        private static void RestoreSingleRecord(HiddenWindowRecord rec)
        {
            if (!NativeMethods.IsWindow(rec.Hwnd))
            {
                return;
            }

            RestoreStylesAndShell(rec);

            if (rec.WasMinimized)
            {
                ShowWindowRespectingHungState(rec.Hwnd, NativeMethods.SW_SHOWMINNOACTIVE);
            }
            else if (rec.WasMaximized)
            {
                ShowWindowRespectingHungState(rec.Hwnd, NativeMethods.SW_SHOWMAXIMIZED);
            }
            else if (rec.WasFullscreen)
            {
                ShowWindowRespectingHungState(rec.Hwnd, NativeMethods.SW_RESTORE);
            }
            else
            {
                int showCmd = rec.WasForeground ? NativeMethods.SW_SHOW : NativeMethods.SW_SHOWNOACTIVATE;
                ShowWindowRespectingHungState(rec.Hwnd, showCmd);
            }
        }

        private void CleanupParkingDesktopIfUnused()
        {
            if (_createdParkingDesktopId == Guid.Empty)
            {
                return;
            }

            foreach (HiddenWindowRecord rec in _hiddenWindows.Values)
            {
                if (rec.MovedVirtualDesktop)
                {
                    return;
                }
            }

            ShellViewService.TryCleanupParkingDesktop(ref _createdParkingDesktopId);
        }

        private void PruneDeadWindows()
        {
            if (_hiddenWindows.Count == 0)
            {
                return;
            }

            DateTime nowUtc = DateTime.UtcNow;
            List<IntPtr> toRemove = new List<IntPtr>();
            foreach (HiddenWindowRecord rec in _hiddenWindows.Values)
            {
                IntPtr hwnd = rec.Hwnd;
                if (!NativeMethods.IsWindow(hwnd))
                {
                    toRemove.Add(hwnd);
                }
                else if ((nowUtc - rec.HiddenAtUtc).TotalMilliseconds > 1500 &&
                         NativeMethods.IsWindowVisible(hwnd) &&
                         !WindowEnumerator.IsCloakedWindow(hwnd) &&
                         !rec.ExStyleModified)
                {
                    // The user manually reopened this hidden window externally; restore its shell/taskbar flags cleanly
                    RestoreStylesAndShell(rec);
                    toRemove.Add(hwnd);
                }
            }

            if (toRemove.Count > 0)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    _hiddenWindows.Remove(toRemove[i]);
                }
                CleanupParkingDesktopIfUnused();
                PersistJournal();
            }
        }

        private static bool TryParseGuid(string text, out Guid guid)
        {
            guid = Guid.Empty;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            try
            {
                guid = new Guid(text);
                return guid != Guid.Empty;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
        }
    }
}
