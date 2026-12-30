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
        private const int AudioSessionStateInactive = 0;
        private const int AudioSessionStateExpired = 2;

        private static readonly Guid ClsidMMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IidIAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

        private class MutedSessionEntry
        {
            public string SessionInstanceId { get; set; }
            public uint ProcessId { get; set; }
            public string ProgramKey { get; set; }
            public string ExeNameKey { get; set; }
        }

        private readonly object _syncLock = new object();

        private readonly Dictionary<string, MutedSessionEntry> _mutedByUs =
            new Dictionary<string, MutedSessionEntry>(StringComparer.OrdinalIgnoreCase);

        private readonly HashSet<string> _pendingUnmuteProgramKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public int MutedSessionCount
        {
            get
            {
                lock (_syncLock)
                {
                    return _mutedByUs.Count;
                }
            }
        }

        public bool HasPendingUnmutes
        {
            get
            {
                lock (_syncLock)
                {
                    return _pendingUnmuteProgramKeys.Count > 0;
                }
            }
        }

        public HashSet<string> GetMutedProgramKeys()
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            lock (_syncLock)
            {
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
                foreach (string pendingKey in _pendingUnmuteProgramKeys)
                {
                    if (!string.IsNullOrEmpty(pendingKey))
                    {
                        keys.Add(pendingKey);
                    }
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
            lock (_syncLock)
            {
                foreach (string key in recoveredMutedKeys)
                {
                    if (string.IsNullOrEmpty(key))
                    {
                        continue;
                    }

                    _pendingUnmuteProgramKeys.Add(key);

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
                            entry.ExeNameKey = ExtractFileNameSafe(key);
                            _mutedByUs[markerId] = entry;
                        }
                    }
                    else
                    {
                        toUnmuteNow.Add(key);
                    }
                }
            }

            for (int i = 0; i < toUnmuteNow.Count; i++)
            {
                UnmuteProgram(toUnmuteNow[i]);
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
                    uint pid;
                    string fullKey;
                    string nameKey;
                    int state;
                    if (!TryResolveSessionInfo(sessionCtrl2, out pid, out fullKey, out nameKey, out state) || pid == 0)
                    {
                        return;
                    }

                    bool matched = targetPids != null && targetPids.Contains(pid);
                    if (!matched && targetProgramKeys != null)
                    {
                        foreach (string tk in targetProgramKeys)
                        {
                            if (DoesKeyMatchSession(tk, fullKey, nameKey))
                            {
                                matched = true;
                                break;
                            }
                        }
                    }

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
                        string storedProgramKey = !string.IsNullOrEmpty(fullKey) ? fullKey : nameKey;
                        MutedSessionEntry entry = new MutedSessionEntry();
                        entry.SessionInstanceId = instanceId;
                        entry.ProcessId = pid;
                        entry.ProgramKey = storedProgramKey;
                        entry.ExeNameKey = nameKey;
                        lock (_syncLock)
                        {
                            _mutedByUs[instanceId] = entry;
                            if (!string.IsNullOrEmpty(storedProgramKey))
                            {
                                _pendingUnmuteProgramKeys.Add(storedProgramKey);
                            }
                        }
                    }
                });
            }
            catch
            {
            }
        }

        public void UnmuteProgram(string normalizedProgramKey)
        {
            if (string.IsNullOrEmpty(normalizedProgramKey))
            {
                return;
            }
            lock (_syncLock)
            {
                if (_mutedByUs.Count == 0 && _pendingUnmuteProgramKeys.Count == 0)
                {
                    return;
                }
            }

            try
            {
                HashSet<string> sessionIdsToRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool foundLiveSession = false;

                EnumerateRenderSessions(delegate(IAudioSessionControl2 sessionCtrl2, ISimpleAudioVolume volume)
                {
                    string instanceId = null;
                    sessionCtrl2.GetSessionInstanceIdentifier(out instanceId);

                    uint pid;
                    string fullKey;
                    string nameKey;
                    int state;
                    bool resolved = TryResolveSessionInfo(sessionCtrl2, out pid, out fullKey, out nameKey, out state);

                    MutedSessionEntry entry;
                    lock (_syncLock)
                    {
                        entry = FindMatchingEntry(instanceId, pid);
                    }
                    bool entryMatches = entry != null &&
                        (DoesKeyMatchSession(normalizedProgramKey, entry.ProgramKey, entry.ExeNameKey) ||
                         string.Equals(entry.ProgramKey, normalizedProgramKey, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(entry.ExeNameKey, normalizedProgramKey, StringComparison.OrdinalIgnoreCase));

                    bool keyMatches = resolved && DoesKeyMatchSession(normalizedProgramKey, fullKey, nameKey);

                    if (entryMatches || keyMatches)
                    {
                        Guid ctx = Guid.Empty;
                        volume.SetMute(false, ref ctx);
                        if (entry != null)
                        {
                            sessionIdsToRemove.Add(entry.SessionInstanceId);
                        }
                        if (resolved && state != AudioSessionStateExpired && pid != 0)
                        {
                            foundLiveSession = true;
                        }
                    }
                });

                lock (_syncLock)
                {
                    foreach (MutedSessionEntry entry in _mutedByUs.Values)
                    {
                        if (DoesKeyMatchSession(normalizedProgramKey, entry.ProgramKey, entry.ExeNameKey) ||
                            string.Equals(entry.ProgramKey, normalizedProgramKey, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(entry.ExeNameKey, normalizedProgramKey, StringComparison.OrdinalIgnoreCase))
                        {
                            sessionIdsToRemove.Add(entry.SessionInstanceId);
                        }
                    }

                    foreach (string key in sessionIdsToRemove)
                    {
                        _mutedByUs.Remove(key);
                    }

                    if (foundLiveSession && _pendingUnmuteProgramKeys.Count > 0)
                    {
                        string normalizedName = ExtractFileNameSafe(normalizedProgramKey);
                        List<string> pendingToRemove = new List<string>();
                        foreach (string pk in _pendingUnmuteProgramKeys)
                        {
                            if (string.Equals(pk, normalizedProgramKey, StringComparison.OrdinalIgnoreCase) ||
                                DoesKeyMatchSession(pk, normalizedProgramKey, normalizedName))
                            {
                                pendingToRemove.Add(pk);
                            }
                        }
                        for (int i = 0; i < pendingToRemove.Count; i++)
                        {
                            _pendingUnmuteProgramKeys.Remove(pendingToRemove[i]);
                        }
                    }
                }
            }
            catch
            {
            }
        }

        public void UnmuteAll()
        {
            List<string> pendingSnapshot;
            lock (_syncLock)
            {
                if (_mutedByUs.Count == 0 && _pendingUnmuteProgramKeys.Count == 0)
                {
                    return;
                }
                pendingSnapshot = new List<string>(_pendingUnmuteProgramKeys);
            }

            HashSet<string> resolvedPendingKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                EnumerateRenderSessions(delegate(IAudioSessionControl2 sessionCtrl2, ISimpleAudioVolume volume)
                {
                    string instanceId = null;
                    sessionCtrl2.GetSessionInstanceIdentifier(out instanceId);

                    uint pid;
                    string fullKey;
                    string nameKey;
                    int state;
                    bool resolved = TryResolveSessionInfo(sessionCtrl2, out pid, out fullKey, out nameKey, out state);

                    MutedSessionEntry entry;
                    lock (_syncLock)
                    {
                        entry = FindMatchingEntry(instanceId, pid);
                    }
                    List<string> matchedPending = new List<string>();

                    for (int p = 0; p < pendingSnapshot.Count; p++)
                    {
                        string pk = pendingSnapshot[p];
                        bool match = (resolved && DoesKeyMatchSession(pk, fullKey, nameKey)) ||
                                     (entry != null &&
                                      (string.Equals(pk, entry.ProgramKey, StringComparison.OrdinalIgnoreCase) ||
                                       string.Equals(pk, entry.ExeNameKey, StringComparison.OrdinalIgnoreCase)));
                        if (match)
                        {
                            matchedPending.Add(pk);
                        }
                    }

                    if (entry != null || matchedPending.Count > 0)
                    {
                        Guid ctx = Guid.Empty;
                        volume.SetMute(false, ref ctx);

                        if (resolved && state != AudioSessionStateExpired && pid != 0)
                        {
                            for (int i = 0; i < matchedPending.Count; i++)
                            {
                                resolvedPendingKeys.Add(matchedPending[i]);
                            }
                            if (entry != null && !string.IsNullOrEmpty(entry.ProgramKey))
                            {
                                resolvedPendingKeys.Add(entry.ProgramKey);
                            }
                        }
                    }
                });
            }
            catch
            {
            }
            finally
            {
                lock (_syncLock)
                {
                    _mutedByUs.Clear();
                    foreach (string key in resolvedPendingKeys)
                    {
                        _pendingUnmuteProgramKeys.Remove(key);
                    }
                }
            }
        }

        public bool ProcessPendingUnmutes()
        {
            List<string> pendingSnapshot;
            lock (_syncLock)
            {
                if (_pendingUnmuteProgramKeys.Count == 0)
                {
                    return false;
                }
                pendingSnapshot = new List<string>(_pendingUnmuteProgramKeys);
            }

            HashSet<string> resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                EnumerateRenderSessions(delegate(IAudioSessionControl2 sessionCtrl2, ISimpleAudioVolume volume)
                {
                    uint pid;
                    string fullKey;
                    string nameKey;
                    int state;
                    if (!TryResolveSessionInfo(sessionCtrl2, out pid, out fullKey, out nameKey, out state))
                    {
                        return;
                    }

                    List<string> matchedPending = null;
                    for (int p = 0; p < pendingSnapshot.Count; p++)
                    {
                        string pk = pendingSnapshot[p];
                        if (DoesKeyMatchSession(pk, fullKey, nameKey))
                        {
                            if (matchedPending == null)
                            {
                                matchedPending = new List<string>();
                            }
                            matchedPending.Add(pk);
                        }
                    }

                    if (matchedPending == null)
                    {
                        return;
                    }

                    bool isMuted = false;
                    if (volume.GetMute(out isMuted) == 0 && isMuted)
                    {
                        Guid ctx = Guid.Empty;
                        volume.SetMute(false, ref ctx);
                    }

                    if (state != AudioSessionStateExpired && pid != 0)
                    {
                        for (int i = 0; i < matchedPending.Count; i++)
                        {
                            resolved.Add(matchedPending[i]);
                        }
                    }
                });
            }
            catch
            {
            }

            if (resolved.Count > 0)
            {
                bool removedAny = false;
                lock (_syncLock)
                {
                    foreach (string key in resolved)
                    {
                        if (_pendingUnmuteProgramKeys.Remove(key))
                        {
                            removedAny = true;
                        }
                    }
                }
                return removedAny;
            }

            return false;
        }

        public bool TryEnsureProgramUnmuted(HashSet<uint> targetPids, string programKey, string exeNameKey, out bool pendingKeysChanged)
        {
            pendingKeysChanged = false;
            bool foundLiveSession = false;

            try
            {
                EnumerateRenderSessions(delegate(IAudioSessionControl2 sessionCtrl2, ISimpleAudioVolume volume)
                {
                    uint pid;
                    string fullKey;
                    string nameKey;
                    int state;
                    if (!TryResolveSessionInfo(sessionCtrl2, out pid, out fullKey, out nameKey, out state))
                    {
                        return;
                    }

                    bool matched = (targetPids != null && pid != 0 && targetPids.Contains(pid)) ||
                                   DoesKeyMatchSession(programKey, fullKey, nameKey) ||
                                   (string.IsNullOrEmpty(programKey) && !string.IsNullOrEmpty(exeNameKey) && DoesKeyMatchSession(exeNameKey, fullKey, nameKey));

                    if (!matched)
                    {
                        return;
                    }

                    bool isMuted = false;
                    if (volume.GetMute(out isMuted) == 0 && isMuted)
                    {
                        Guid ctx = Guid.Empty;
                        volume.SetMute(false, ref ctx);
                    }

                    if (state != AudioSessionStateExpired && pid != 0)
                    {
                        foundLiveSession = true;
                    }
                });
            }
            catch
            {
            }

            if (foundLiveSession)
            {
                lock (_syncLock)
                {
                    if (_pendingUnmuteProgramKeys.Count > 0)
                    {
                        List<string> pendingToRemove = new List<string>();
                        foreach (string pk in _pendingUnmuteProgramKeys)
                        {
                            if ((!string.IsNullOrEmpty(programKey) && string.Equals(pk, programKey, StringComparison.OrdinalIgnoreCase)) ||
                                DoesKeyMatchSession(pk, programKey, exeNameKey))
                            {
                                pendingToRemove.Add(pk);
                            }
                        }
                        for (int i = 0; i < pendingToRemove.Count; i++)
                        {
                            if (_pendingUnmuteProgramKeys.Remove(pendingToRemove[i]))
                            {
                                pendingKeysChanged = true;
                            }
                        }
                    }
                }
            }

            return foundLiveSession;
        }

        internal static string TryExtractExeNameFromSessionIdentifier(string sessionId)
        {
            if (string.IsNullOrEmpty(sessionId))
            {
                return string.Empty;
            }

            int pipeIndex = sessionId.IndexOf('|');
            if (pipeIndex < 0 || pipeIndex + 1 >= sessionId.Length)
            {
                return string.Empty;
            }

            int pathStart = pipeIndex + 1;
            int endIndex = sessionId.IndexOf("%b", pathStart, StringComparison.OrdinalIgnoreCase);
            if (endIndex < 0)
            {
                endIndex = sessionId.Length;
            }

            if (endIndex <= pathStart)
            {
                return string.Empty;
            }

            string pathPart = sessionId.Substring(pathStart, endIndex - pathStart).Trim();
            if (string.IsNullOrEmpty(pathPart) || pathPart[0] == '#')
            {
                return string.Empty;
            }

            int lastSep = pathPart.LastIndexOfAny(new char[] { '\\', '/' });
            string fileName = (lastSep >= 0 && lastSep + 1 < pathPart.Length)
                ? pathPart.Substring(lastSep + 1)
                : pathPart;

            if (string.IsNullOrEmpty(fileName) || fileName[0] == '#')
            {
                return string.Empty;
            }

            if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            return fileName.ToLowerInvariant();
        }

        internal static bool DoesKeyMatchSession(string targetKey, string sessionFullKey, string sessionNameKey)
        {
            if (string.IsNullOrEmpty(targetKey))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(sessionFullKey))
            {
                if (targetKey.IndexOf('\\') >= 0 || targetKey.IndexOf('/') >= 0)
                {
                    return string.Equals(targetKey, sessionFullKey, StringComparison.OrdinalIgnoreCase);
                }
                return string.Equals(targetKey, sessionNameKey, StringComparison.OrdinalIgnoreCase);
            }

            if (string.IsNullOrEmpty(sessionNameKey))
            {
                return false;
            }

            string targetName = ExtractFileNameSafe(targetKey);
            return !string.IsNullOrEmpty(targetName) &&
                   string.Equals(targetName, sessionNameKey, StringComparison.OrdinalIgnoreCase);
        }

        private static string ExtractFileNameSafe(string pathOrName)
        {
            if (string.IsNullOrEmpty(pathOrName))
            {
                return string.Empty;
            }
            string trimmed = pathOrName.Trim();
            int lastSep = trimmed.LastIndexOfAny(new char[] { '\\', '/' });
            string name = (lastSep >= 0 && lastSep + 1 < trimmed.Length)
                ? trimmed.Substring(lastSep + 1)
                : trimmed;
            return name.ToLowerInvariant();
        }

        private static bool TryResolveSessionInfo(
            IAudioSessionControl2 sessionCtrl2,
            out uint pid,
            out string fullKey,
            out string nameKey,
            out int state)
        {
            pid = 0;
            fullKey = string.Empty;
            nameKey = string.Empty;
            state = 0;

            sessionCtrl2.GetState(out state);

            if (sessionCtrl2.IsSystemSoundsSession() == 0)
            {
                return false;
            }

            sessionCtrl2.GetProcessId(out pid);

            string exePath = (pid != 0) ? NativeMethods.TryGetProcessExePath(pid) : string.Empty;
            string exeName = string.IsNullOrEmpty(exePath) ? string.Empty : Path.GetFileName(exePath);

            if (string.IsNullOrEmpty(exeName))
            {
                string sessionId;
                if (sessionCtrl2.GetSessionIdentifier(out sessionId) == 0 && !string.IsNullOrEmpty(sessionId))
                {
                    exeName = TryExtractExeNameFromSessionIdentifier(sessionId);
                }
            }

            fullKey = !string.IsNullOrEmpty(exePath) ? ConfigService.NormalizeProgramKey(exePath, exeName) : string.Empty;
            nameKey = ConfigService.NormalizeProgramKey(null, exeName);

            return pid != 0 || !string.IsNullOrEmpty(fullKey) || !string.IsNullOrEmpty(nameKey);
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

        public void UnmuteInactiveSessionsBeforeClose(HashSet<uint> targetPids, HashSet<string> targetProgramKeys)
        {
            UnmuteMatchingLiveSessions(targetPids, targetProgramKeys, true);
        }

        public void UnmuteLiveSessionsForClosing(HashSet<uint> targetPids, HashSet<string> targetProgramKeys)
        {
            UnmuteMatchingLiveSessions(targetPids, targetProgramKeys, false);
        }

        public void CleanupClosedSessionsAfterExit(HashSet<string> closedProgramKeys)
        {
            if (closedProgramKeys == null || closedProgramKeys.Count == 0)
            {
                return;
            }

            lock (_syncLock)
            {
                List<string> sessionIdsToRemove = new List<string>();
                foreach (MutedSessionEntry entry in _mutedByUs.Values)
                {
                    foreach (string ck in closedProgramKeys)
                    {
                        if (DoesKeyMatchSession(ck, entry.ProgramKey, entry.ExeNameKey) ||
                            string.Equals(entry.ProgramKey, ck, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(entry.ExeNameKey, ck, StringComparison.OrdinalIgnoreCase))
                        {
                            sessionIdsToRemove.Add(entry.SessionInstanceId);
                            break;
                        }
                    }
                }
                for (int i = 0; i < sessionIdsToRemove.Count; i++)
                {
                    _mutedByUs.Remove(sessionIdsToRemove[i]);
                }
            }
        }

        private void UnmuteMatchingLiveSessions(HashSet<uint> targetPids, HashSet<string> targetProgramKeys, bool inactiveOnly)
        {
            if ((targetPids == null || targetPids.Count == 0) &&
                (targetProgramKeys == null || targetProgramKeys.Count == 0))
            {
                return;
            }

            HashSet<string> unmutedSessionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> unmutedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                EnumerateRenderSessions(delegate(IAudioSessionControl2 sessionCtrl2, ISimpleAudioVolume volume)
                {
                    uint pid;
                    string fullKey;
                    string nameKey;
                    int state;
                    if (!TryResolveSessionInfo(sessionCtrl2, out pid, out fullKey, out nameKey, out state))
                    {
                        return;
                    }

                    if (pid == 0 || state == AudioSessionStateExpired)
                    {
                        return;
                    }

                    if (inactiveOnly && state != AudioSessionStateInactive)
                    {
                        return;
                    }

                    bool matched = targetPids != null && targetPids.Contains(pid);
                    if (!matched && targetProgramKeys != null)
                    {
                        foreach (string tk in targetProgramKeys)
                        {
                            if (DoesKeyMatchSession(tk, fullKey, nameKey))
                            {
                                matched = true;
                                break;
                            }
                        }
                    }

                    if (!matched)
                    {
                        return;
                    }

                    Guid ctx = Guid.Empty;
                    if (volume.SetMute(false, ref ctx) == 0)
                    {
                        string instanceId = null;
                        sessionCtrl2.GetSessionInstanceIdentifier(out instanceId);
                        if (!string.IsNullOrEmpty(instanceId))
                        {
                            unmutedSessionIds.Add(instanceId);
                        }
                        if (!string.IsNullOrEmpty(fullKey))
                        {
                            unmutedKeys.Add(fullKey);
                        }
                        if (!string.IsNullOrEmpty(nameKey))
                        {
                            unmutedKeys.Add(nameKey);
                        }
                    }
                });
            }
            catch
            {
            }

            if (unmutedSessionIds.Count > 0 || unmutedKeys.Count > 0)
            {
                lock (_syncLock)
                {
                    foreach (string id in unmutedSessionIds)
                    {
                        _mutedByUs.Remove(id);
                    }

                    if (unmutedKeys.Count > 0)
                    {
                        List<string> entryIdsToRemove = new List<string>();
                        foreach (MutedSessionEntry entry in _mutedByUs.Values)
                        {
                            foreach (string uk in unmutedKeys)
                            {
                                if (DoesKeyMatchSession(uk, entry.ProgramKey, entry.ExeNameKey) ||
                                    string.Equals(entry.ProgramKey, uk, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(entry.ExeNameKey, uk, StringComparison.OrdinalIgnoreCase))
                                {
                                    entryIdsToRemove.Add(entry.SessionInstanceId);
                                    break;
                                }
                            }
                        }
                        for (int i = 0; i < entryIdsToRemove.Count; i++)
                        {
                            _mutedByUs.Remove(entryIdsToRemove[i]);
                        }

                        if (_pendingUnmuteProgramKeys.Count > 0)
                        {
                            List<string> pendingToRemove = new List<string>();
                            foreach (string pk in _pendingUnmuteProgramKeys)
                            {
                                foreach (string uk in unmutedKeys)
                                {
                                    if (string.Equals(pk, uk, StringComparison.OrdinalIgnoreCase) ||
                                        DoesKeyMatchSession(pk, uk, ExtractFileNameSafe(uk)) ||
                                        DoesKeyMatchSession(uk, pk, ExtractFileNameSafe(pk)))
                                    {
                                        pendingToRemove.Add(pk);
                                        break;
                                    }
                                }
                            }
                            for (int i = 0; i < pendingToRemove.Count; i++)
                            {
                                _pendingUnmuteProgramKeys.Remove(pendingToRemove[i]);
                            }
                        }
                    }
                }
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
