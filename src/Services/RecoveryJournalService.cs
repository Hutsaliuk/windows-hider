using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace WindowsHider.Services
{
    [DataContract]
    public class RecoveryWindowEntry
    {
        [DataMember]
        public long Hwnd { get; set; }

        [DataMember]
        public long CoreHwnd { get; set; }

        [DataMember]
        public uint Pid { get; set; }

        [DataMember]
        public string ProgramKey { get; set; }

        [DataMember]
        public string ExeNameKey { get; set; }

        [DataMember]
        public bool WasMinimized { get; set; }

        [DataMember]
        public bool WasMaximized { get; set; }

        [DataMember]
        public bool WasFullscreen { get; set; }

        [DataMember]
        public bool IsAppFrame { get; set; }

        [DataMember]
        public long OriginalExStyle { get; set; }

        [DataMember]
        public bool ExStyleModified { get; set; }

        [DataMember]
        public bool ShellCloaked { get; set; }

        [DataMember]
        public string OriginalDesktopId { get; set; }

        [DataMember]
        public bool MovedVirtualDesktop { get; set; }

        [DataMember]
        public int ZOrderIndex { get; set; }
    }

    [DataContract]
    public class RecoveryStateData
    {
        [DataMember]
        public List<RecoveryWindowEntry> HiddenWindows { get; set; }

        [DataMember]
        public List<string> MutedProgramKeys { get; set; }

        [DataMember]
        public string CreatedParkingDesktopId { get; set; }

        public RecoveryStateData()
        {
            HiddenWindows = new List<RecoveryWindowEntry>();
            MutedProgramKeys = new List<string>();
            CreatedParkingDesktopId = string.Empty;
        }
    }

    public class RecoveryJournalService
    {
        private readonly string _journalPath;

        public RecoveryJournalService()
            : this(null)
        {
        }

        public RecoveryJournalService(string customPath)
        {
            if (!string.IsNullOrEmpty(customPath))
            {
                _journalPath = customPath;
            }
            else
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _journalPath = Path.Combine(Path.Combine(localAppData, "WindowsHider"), "recovery_state.json");
            }
        }

        public string JournalPath
        {
            get { return _journalPath; }
        }

        public void Save(IEnumerable<HiddenWindowRecord> windows, IEnumerable<string> mutedProgramKeys)
        {
            Save(windows, mutedProgramKeys, Guid.Empty);
        }

        public void Save(IEnumerable<HiddenWindowRecord> windows, IEnumerable<string> mutedProgramKeys, Guid createdParkingDesktopId)
        {
            RecoveryStateData data = new RecoveryStateData();
            data.CreatedParkingDesktopId = (createdParkingDesktopId != Guid.Empty)
                ? createdParkingDesktopId.ToString()
                : string.Empty;

            if (windows != null)
            {
                foreach (HiddenWindowRecord rec in windows)
                {
                    if (rec == null || rec.Hwnd == IntPtr.Zero)
                    {
                        continue;
                    }

                    RecoveryWindowEntry entry = new RecoveryWindowEntry();
                    entry.Hwnd = rec.Hwnd.ToInt64();
                    entry.CoreHwnd = rec.CoreHwnd.ToInt64();
                    entry.Pid = rec.Pid;
                    entry.ProgramKey = rec.ProgramKey ?? string.Empty;
                    entry.ExeNameKey = rec.ExeNameKey ?? string.Empty;
                    entry.WasMinimized = rec.WasMinimized;
                    entry.WasMaximized = rec.WasMaximized;
                    entry.WasFullscreen = rec.WasFullscreen;
                    entry.IsAppFrame = rec.IsAppFrame;
                    entry.OriginalExStyle = rec.OriginalExStyle;
                    entry.ExStyleModified = rec.ExStyleModified;
                    entry.ShellCloaked = rec.ShellCloaked;
                    entry.OriginalDesktopId = (rec.OriginalDesktopId != Guid.Empty) ? rec.OriginalDesktopId.ToString() : string.Empty;
                    entry.MovedVirtualDesktop = rec.MovedVirtualDesktop;
                    entry.ZOrderIndex = rec.ZOrderIndex;
                    data.HiddenWindows.Add(entry);
                }
            }

            if (mutedProgramKeys != null)
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string key in mutedProgramKeys)
                {
                    if (!string.IsNullOrEmpty(key) && !seen.Contains(key))
                    {
                        seen.Add(key);
                        data.MutedProgramKeys.Add(key);
                    }
                }
            }

            if (data.HiddenWindows.Count == 0 && data.MutedProgramKeys.Count == 0 && string.IsNullOrEmpty(data.CreatedParkingDesktopId))
            {
                Clear();
                return;
            }

            try
            {
                byte[] bytes;
                using (MemoryStream ms = new MemoryStream())
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(RecoveryStateData));
                    serializer.WriteObject(ms, data);
                    bytes = ms.ToArray();
                }

                string dir = Path.GetDirectoryName(_journalPath);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string tempPath = _journalPath + ".tmp";
                File.WriteAllBytes(tempPath, bytes);
                if (File.Exists(_journalPath))
                {
                    File.Replace(tempPath, _journalPath, null);
                }
                else
                {
                    File.Move(tempPath, _journalPath);
                }
            }
            catch
            {
            }
        }

        public RecoveryStateData Load()
        {
            if (!File.Exists(_journalPath))
            {
                return null;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(_journalPath);
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(RecoveryStateData));
                    RecoveryStateData data = serializer.ReadObject(ms) as RecoveryStateData;
                    if (data != null)
                    {
                        if (data.HiddenWindows == null) data.HiddenWindows = new List<RecoveryWindowEntry>();
                        if (data.MutedProgramKeys == null) data.MutedProgramKeys = new List<string>();
                    }
                    return data;
                }
            }
            catch
            {
                return null;
            }
        }

        public void Clear()
        {
            try
            {
                if (File.Exists(_journalPath))
                {
                    File.Delete(_journalPath);
                }
                string tmp = _journalPath + ".tmp";
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
            catch
            {
            }
        }
    }
}
