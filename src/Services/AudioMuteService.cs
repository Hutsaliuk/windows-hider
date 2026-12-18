using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using WindowsHider.Native;

namespace WindowsHider.Services
{
    public class AudioMuteService
    {
        private const int EDataFlowRender = 0;
        private const uint DeviceStateActive = 0x00000001;
        private const uint ClsCtxAll = 23;

        private static readonly Guid ClsidMMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IidIAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        private class MutedSessionEntry
        {
            public string SessionInstanceId { get; set; }
            public uint ProcessId { get; set; }
            public string ProgramKey { get; set; }
            public string ExeNameKey { get; set; }
        }

        private readonly Dictionary<string, MutedSessionEntry> _mutedByUs =
            new Dictionary<string, MutedSessionEntry>(StringComparer.OrdinalIgnoreCase);

        public int MutedSessionCount
        {
            get { return _mutedByUs.Count; }
        }

        public HashSet<string> GetMutedProgramKeys()
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MutedSessionEntry entry in _mutedByUs.Values)
            {
                if (!string.IsNullOrEmpty(entry.ProgramKey))
                {
                    keys.Add(entry.ProgramKey);
                }
                else if (!string.IsNullOrEmpty(entry.ExeNameKey))
                {
                    keys.Add(entry.ExeNameKey);
                }
            }
            return keys;
        }

        public void AdoptOrUnmuteRecoveredKeys(IEnumerable<string> recoveredMutedKeys, HashSet<string> stillHiddenProgramKeys)
        {
            if (recoveredMutedKeys == null)
            {
                return;
            }

            List<string> toUnmuteNow = new List<string>();
            foreach (string key in recoveredMutedKeys)
            {
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                bool stillHidden = stillHiddenProgramKeys != null && stillHiddenProgramKeys.Contains(key);
                if (stillHidden)
                {
                    string markerId = "recovered:" + key;
                    if (!_mutedByUs.ContainsKey(markerId))
                    {
                        MutedSessionEntry entry = new MutedSessionEntry();
                        entry.SessionInstanceId = markerId;
                        entry.ProcessId = 0;
                        entry.ProgramKey = key;
                        entry.ExeNameKey = Path.GetFileName(key).ToLowerInvariant();
                        _mutedByUs[markerId] = entry;
                    }
                }
                else
                {
                    toUnmuteNow.Add(key);
                }
            }

            for (int i = 0; i < toUnmuteNow.Count; i++)
            {
                string markerId = "recovered:" + toUnmuteNow[i];
                MutedSessionEntry temp = new MutedSessionEntry();
                temp.SessionInstanceId = markerId;
                temp.ProcessId = 0;
                temp.ProgramKey = toUnmuteNow[i];
                temp.ExeNameKey = Path.GetFileName(toUnmuteNow[i]).ToLowerInvariant();
                _mutedByUs[markerId] = temp;
                UnmuteProgram(toUnmuteNow[i]);
                _mutedByUs.Remove(markerId);
            }
        }

        public void MutePrograms(HashSet<uint> targetPids, HashSet<string> targetProgramKeys)
        {
            if ((targetPids == null || targetPids.Count == 0) &&
                (targetProgramKeys == null || targetProgramKeys.Count == 0))
            {
                return;
            }

            try
            {
                EnumerateRenderSessions(delegate(IAudioSessionControl2 sessionCtrl2, ISimpleAudioVolume volume)
                {
                    uint pid = 0;
                    if (sessionCtrl2.GetProcessId(out pid) != 0 || pid == 0)
                    {
                        return;
                    }

                    string exePath = NativeMethods.TryGetProcessExePath(pid);
                    string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);
                    string fullKey = ConfigService.NormalizeProgramKey(exePath, exeName);
                    string nameKey = ConfigService.NormalizeProgramKey(null, exeName);

                    bool matched = (targetPids != null && targetPids.Contains(pid)) ||
                                   (targetProgramKeys != null && !string.IsNullOrEmpty(fullKey) && targetProgramKeys.Contains(fullKey)) ||
                                   (targetProgramKeys != null && !string.IsNullOrEmpty(nameKey) && targetProgramKeys.Contains(nameKey));

                    if (!matched)
                    {
                        return;
                    }

                    bool isAlreadyMuted = false;
                    if (volume.GetMute(out isAlreadyMuted) != 0 || isAlreadyMuted)
                    {
                        return;
                    }

                    string instanceId = null;
                    sessionCtrl2.GetSessionInstanceIdentifier(out instanceId);
                    if (string.IsNullOrEmpty(instanceId))
                    {
                        instanceId = "pid:" + pid.ToString();
                    }

                    Guid ctx = Guid.Empty;
                    if (volume.SetMute(true, ref ctx) == 0)
                    {
                        MutedSessionEntry entry = new MutedSessionEntry();
                        entry.SessionInstanceId = instanceId;
                        entry.ProcessId = pid;
                        entry.ProgramKey = fullKey;
                        entry.ExeNameKey = nameKey;
                        _mutedByUs[instanceId] = entry;
                    }
                });
            }
            catch
            {
            }
        }

        public void UnmuteProgram(string normalizedProgramKey)
        {
            if (_mutedByUs.Count == 0 || string.IsNullOrEmpty(normalizedProgramKey))
            {
                return;
            }

            try
            {
                HashSet<string> keysToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                EnumerateRenderSessions(delegate(IAudioSessionControl2 sessionCtrl2, ISimpleAudioVolume volume)
                {
                    string instanceId = null;
                    sessionCtrl2.GetSessionInstanceIdentifier(out instanceId);
                    uint pid = 0;
                    sessionCtrl2.GetProcessId(out pid);

                    MutedSessionEntry entry = FindMatchingEntry(instanceId, pid);
                    if (entry == null)
                    {
                        return;
                    }

                    if (string.Equals(entry.ProgramKey, normalizedProgramKey, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(entry.ExeNameKey, normalizedProgramKey, StringComparison.OrdinalIgnoreCase))
                    {
                        Guid ctx = Guid.Empty;
                        volume.SetMute(false, ref ctx);
                        keysToRemove.Add(entry.SessionInstanceId);
                    }
                });

                foreach (string key in keysToRemove)
                {
                    _mutedByUs.Remove(key);
                }
            }
            catch
            {
            }
        }

        public void UnmuteAll()
        {
            if (_mutedByUs.Count == 0)
            {
                return;
            }

            try
            {
                EnumerateRenderSessions(delegate(IAudioSessionControl2 sessionCtrl2, ISimpleAudioVolume volume)
                {
                    string instanceId = null;
                    sessionCtrl2.GetSessionInstanceIdentifier(out instanceId);
                    uint pid = 0;
                    sessionCtrl2.GetProcessId(out pid);

                    MutedSessionEntry entry = FindMatchingEntry(instanceId, pid);
                    if (entry != null)
                    {
                        Guid ctx = Guid.Empty;
                        volume.SetMute(false, ref ctx);
                    }
                });
            }
            catch
            {
            }
            finally
            {
                _mutedByUs.Clear();
            }
        }

        public int ProbeEndpointCount()
        {
            Type enumeratorType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (enumeratorType == null)
            {
                return 0;
            }

            IMMDeviceEnumerator enumerator = Activator.CreateInstance(enumeratorType) as IMMDeviceEnumerator;
            if (enumerator == null)
            {
                return 0;
            }

            IMMDeviceCollection devices = null;
            try
            {
                int hr = enumerator.EnumAudioEndpoints(EDataFlowRender, DeviceStateActive, out devices);
                if (hr != 0 || devices == null)
                {
                    return 0;
                }
                uint count = 0;
                devices.GetCount(out count);
                return (int)count;
            }
            finally
            {
                if (devices != null) Marshal.ReleaseComObject(devices);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        private MutedSessionEntry FindMatchingEntry(string instanceId, uint pid)
        {
            if (!string.IsNullOrEmpty(instanceId))
            {
                MutedSessionEntry exact;
                if (_mutedByUs.TryGetValue(instanceId, out exact))
                {
                    return exact;
                }
            }

            foreach (MutedSessionEntry entry in _mutedByUs.Values)
            {
                if (pid != 0 && entry.ProcessId == pid)
                {
                    return entry;
                }
            }

            if (pid != 0)
            {
                string exePath = NativeMethods.TryGetProcessExePath(pid);
                string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);
                string fullKey = ConfigService.NormalizeProgramKey(exePath, exeName);
                string nameKey = ConfigService.NormalizeProgramKey(null, exeName);

                foreach (MutedSessionEntry entry in _mutedByUs.Values)
                {
                    if ((!string.IsNullOrEmpty(fullKey) && string.Equals(entry.ProgramKey, fullKey, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrEmpty(nameKey) && string.Equals(entry.ExeNameKey, nameKey, StringComparison.OrdinalIgnoreCase)))
                    {
                        return entry;
                    }
                }
            }

            return null;
        }

        private static void EnumerateRenderSessions(Action<IAudioSessionControl2, ISimpleAudioVolume> visitor)
        {
            Type enumeratorType = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
            if (enumeratorType == null)
            {
                return;
            }

            IMMDeviceEnumerator enumerator = Activator.CreateInstance(enumeratorType) as IMMDeviceEnumerator;
            if (enumerator == null)
            {
                return;
            }

            IMMDeviceCollection devices = null;
            try
            {
                if (enumerator.EnumAudioEndpoints(EDataFlowRender, DeviceStateActive, out devices) != 0 || devices == null)
                {
                    return;
                }

                uint deviceCount = 0;
                devices.GetCount(out deviceCount);

                for (uint d = 0; d < deviceCount; d++)
                {
                    IMMDevice device = null;
                    object mgrObj = null;
                    IAudioSessionEnumerator sessionEnum = null;

                    try
                    {
                        if (devices.Item(d, out device) != 0 || device == null)
                        {
                            continue;
                        }

                        Guid mgrGuid = IidIAudioSessionManager2;
                        if (device.Activate(ref mgrGuid, ClsCtxAll, IntPtr.Zero, out mgrObj) != 0 || mgrObj == null)
                        {
                            continue;
                        }

                        IAudioSessionManager2 mgr = mgrObj as IAudioSessionManager2;
                        if (mgr == null || mgr.GetSessionEnumerator(out sessionEnum) != 0 || sessionEnum == null)
                        {
                            continue;
                        }

                        int sessionCount = 0;
                        sessionEnum.GetCount(out sessionCount);

                        for (int s = 0; s < sessionCount; s++)
                        {
                            object sessionObj = null;
                            try
                            {
                                if (sessionEnum.GetSession(s, out sessionObj) != 0 || sessionObj == null)
                                {
                                    continue;
                                }

                                IAudioSessionControl2 ctrl2 = sessionObj as IAudioSessionControl2;
                                ISimpleAudioVolume volume = sessionObj as ISimpleAudioVolume;
                                if (ctrl2 != null && volume != null)
                                {
                                    visitor(ctrl2, volume);
                                }
                            }
                            finally
                            {
                                if (sessionObj != null) Marshal.ReleaseComObject(sessionObj);
                            }
                        }
                    }
                    finally
                    {
                        if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
                        if (mgrObj != null) Marshal.ReleaseComObject(mgrObj);
                        if (device != null) Marshal.ReleaseComObject(device);
                    }
                }
            }
            finally
            {
                if (devices != null) Marshal.ReleaseComObject(devices);
                Marshal.ReleaseComObject(enumerator);
            }
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IMMDeviceCollection ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [ComImport]
        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig]
            int GetCount(out uint pcDevices);

            [PreserveSig]
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport]
        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            [PreserveSig]
            int GetAudioSessionControl(ref Guid AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);

            [PreserveSig]
            int GetSimpleAudioVolume(ref Guid AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);

            [PreserveSig]
            int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [ComImport]
        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig]
            int GetCount(out int SessionCount);

            [PreserveSig]
            int GetSession(int SessionCount, [MarshalAs(UnmanagedType.IUnknown)] out object Session);
        }

        [ComImport]
        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig]
            int GetState(out int pRetVal);

            [PreserveSig]
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);

            [PreserveSig]
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);

            [PreserveSig]
            int GetGroupingParam(out Guid pRetVal);

            [PreserveSig]
            int SetGroupingParam(ref Guid Override, ref Guid EventContext);

            [PreserveSig]
            int RegisterAudioSessionNotification(IntPtr NewNotifications);

            [PreserveSig]
            int UnregisterAudioSessionNotification(IntPtr NewNotifications);

            [PreserveSig]
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);

            [PreserveSig]
            int GetProcessId(out uint pRetVal);

            [PreserveSig]
            int IsSystemSoundsSession();

            [PreserveSig]
            int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
        }

        [ComImport]
        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            [PreserveSig]
            int SetMasterVolume(float fLevel, ref Guid EventContext);

            [PreserveSig]
            int GetMasterVolume(out float pfLevel);

            [PreserveSig]
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);

            [PreserveSig]
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }
    }
}
