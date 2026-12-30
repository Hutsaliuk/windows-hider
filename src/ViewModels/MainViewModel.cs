using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Windows;
using System.Windows.Threading;
using WindowsHider.Models;
using WindowsHider.Services;

namespace WindowsHider.ViewModels
{
    public class MainViewModel : ObservableObject
    {
        private readonly ConfigService _configService;
        private readonly AppConfig _config;
        private readonly LocalizationService _loc;
        private readonly WindowEnumerator _enumerator;
        private readonly WindowHideService _hideService;
        private readonly AudioMuteService _audioMuteService;

        private readonly ObservableCollection<LanguageOptionItem> _languages;
        private readonly ObservableCollection<ThemeOptionItem> _themes;
        private readonly ObservableCollection<HideOptionItem> _hideOptions;
        private readonly ObservableCollection<ProgramItemViewModel> _programs;
        private readonly Dictionary<string, ProgramItemViewModel> _programLookup;

        private const double LaunchAudioWatchMaxSeconds = 120.0;
        private const double LaunchAudioFastPollSeconds = 30.0;

        private class LaunchAudioWatchState
        {
            public string ProgramKey { get; set; }
            public string ExeNameKey { get; set; }
            public HashSet<uint> KnownPids { get; set; }
            public bool VerifiedForCurrentRun { get; set; }
            public DateTime WatchStartedUtc { get; set; }
        }

        private readonly Dictionary<string, LaunchAudioWatchState> _launchAudioWatches =
            new Dictionary<string, LaunchAudioWatchState>(StringComparer.OrdinalIgnoreCase);

        private bool _isLoading;
        private bool _isSelfHidden;
        private bool _isClosingHidden;
        private bool _isRefreshPaused;
        private string _hotkeyWarningKeys;

        public event Action RequestChangeHideHotkey;
        public event Action RequestChangeShowHotkey;
        public event Action RequestChangeCloseHotkey;
        public event Action RequestHideNow;
        public event Action RequestShowAllNow;
        public event Action RequestCloseHiddenNow;
        public event Action RequestThemeUpdate;
        public event Action<string> RequestElevationFailed;

        public MainViewModel(
            ConfigService configService,
            AppConfig config,
            LocalizationService loc,
            WindowEnumerator enumerator,
            WindowHideService hideService,
            AudioMuteService audioMuteService)
        {
            _configService = configService;
            _config = config ?? AppConfig.CreateDefault();
            _loc = loc;
            _enumerator = enumerator;
            _hideService = hideService;
            _audioMuteService = audioMuteService;

            _languages = new ObservableCollection<LanguageOptionItem>();
            _languages.Add(new LanguageOptionItem("en", "English"));
            _languages.Add(new LanguageOptionItem("uk", "Українська"));

            _themes = new ObservableCollection<ThemeOptionItem>();
            _themes.Add(new ThemeOptionItem(_loc, ThemeService.ThemeSystem));
            _themes.Add(new ThemeOptionItem(_loc, ThemeService.ThemeLight));
            _themes.Add(new ThemeOptionItem(_loc, ThemeService.ThemeDark));

            _hideOptions = new ObservableCollection<HideOptionItem>();
            _hideOptions.Add(new HideOptionItem(_loc, false));
            _hideOptions.Add(new HideOptionItem(_loc, true));

            _programs = new ObservableCollection<ProgramItemViewModel>();
            _programLookup = new Dictionary<string, ProgramItemViewModel>(StringComparer.OrdinalIgnoreCase);

            IsElevated = CheckIsElevated();

            RefreshCommand = new RelayCommand(delegate(object p) { RefreshPrograms(); });
            HideNowCommand = new RelayCommand(delegate(object p)
            {
                Action handler = RequestHideNow;
                if (handler != null) handler();
            });
            ShowAllNowCommand = new RelayCommand(delegate(object p)
            {
                Action handler = RequestShowAllNow;
                if (handler != null) handler();
            });
            CloseHiddenNowCommand = new RelayCommand(delegate(object p)
            {
                Action handler = RequestCloseHiddenNow;
                if (handler != null) handler();
            });
            ChangeHideHotkeyCommand = new RelayCommand(delegate(object p)
            {
                Action handler = RequestChangeHideHotkey;
                if (handler != null) handler();
            });
            ChangeShowHotkeyCommand = new RelayCommand(delegate(object p)
            {
                Action handler = RequestChangeShowHotkey;
                if (handler != null) handler();
            });
            ChangeCloseHotkeyCommand = new RelayCommand(delegate(object p)
            {
                Action handler = RequestChangeCloseHotkey;
                if (handler != null) handler();
            });
            RestartAsAdminCommand = new RelayCommand(delegate(object p) { RestartAsAdministrator(); });

            LoadInitialMarkedPrograms();
        }

        public LocalizationService Loc { get { return _loc; } }
        public AppConfig Config { get { return _config; } }
        public ObservableCollection<LanguageOptionItem> Languages { get { return _languages; } }
        public ObservableCollection<ThemeOptionItem> Themes { get { return _themes; } }
        public ObservableCollection<HideOptionItem> HideOptions { get { return _hideOptions; } }
        public ObservableCollection<ProgramItemViewModel> Programs { get { return _programs; } }

        public RelayCommand RefreshCommand { get; private set; }
        public RelayCommand HideNowCommand { get; private set; }
        public RelayCommand ShowAllNowCommand { get; private set; }
        public RelayCommand CloseHiddenNowCommand { get; private set; }
        public RelayCommand ChangeHideHotkeyCommand { get; private set; }
        public RelayCommand ChangeShowHotkeyCommand { get; private set; }
        public RelayCommand ChangeCloseHotkeyCommand { get; private set; }
        public RelayCommand RestartAsAdminCommand { get; private set; }

        public bool IsElevated { get; private set; }
        public bool IsNotElevated { get { return !IsElevated; } }

        public bool IsRefreshPaused
        {
            get { return _isRefreshPaused; }
            set { _isRefreshPaused = value; }
        }

        public bool HasActiveFastAudioWatches
        {
            get
            {
                if (_hideService.HiddenWindowCount > 0 || !_config.MuteHiddenApps || _launchAudioWatches.Count == 0)
                {
                    return false;
                }

                DateTime nowUtc = DateTime.UtcNow;
                foreach (LaunchAudioWatchState watch in _launchAudioWatches.Values)
                {
                    if (!watch.VerifiedForCurrentRun &&
                        (nowUtc - watch.WatchStartedUtc).TotalSeconds <= LaunchAudioFastPollSeconds)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        public string SelectedTheme
        {
            get { return ThemeService.NormalizeTheme(_config.Theme); }
            set
            {
                string norm = ThemeService.NormalizeTheme(value);
                if (!string.Equals(_config.Theme, norm, StringComparison.OrdinalIgnoreCase))
                {
                    _config.Theme = norm;
                    _configService.Save(_config);
                    OnPropertyChanged("SelectedTheme");
                    Action handler = RequestThemeUpdate;
                    if (handler != null) handler();
                }
            }
        }

        public bool IsDarkThemeActive
        {
            get { return ThemeService.ResolveIsDark(_config.Theme); }
        }

        public string SelectedLanguage
        {
            get { return _loc.CurrentLanguage; }
            set
            {
                string norm = LocalizationService.NormalizeLanguage(value);
                if (_loc.CurrentLanguage != norm)
                {
                    _loc.CurrentLanguage = norm;
                    _config.Language = norm;
                    _configService.Save(_config);

                    for (int i = 0; i < _themes.Count; i++)
                    {
                        _themes[i].RefreshText();
                    }

                    for (int i = 0; i < _hideOptions.Count; i++)
                    {
                        _hideOptions[i].RefreshText();
                    }

                    for (int i = 0; i < _programs.Count; i++)
                    {
                        _programs[i].RefreshLocalization();
                    }

                    OnPropertyChanged("SelectedLanguage");
                    OnPropertyChanged("AdminStatusText");
                    OnPropertyChanged("HiddenCountText");
                    OnPropertyChanged("HotkeyWarningText");
                }
            }
        }

        public string HideHotkeyText
        {
            get { return _config.HideHotkey.FormatDisplayString(); }
        }

        public string ShowHotkeyText
        {
            get { return _config.ShowHotkey.FormatDisplayString(); }
        }

        public string CloseHotkeyText
        {
            get { return _config.CloseHotkey.FormatDisplayString(); }
        }

        public bool HideSelfWindow
        {
            get { return _config.HideSelfWindow; }
            set
            {
                if (_config.HideSelfWindow != value)
                {
                    _config.HideSelfWindow = value;
                    _configService.Save(_config);
                    OnPropertyChanged("HideSelfWindow");
                }
            }
        }

        public bool CloseSelfWindow
        {
            get { return _config.CloseSelfWindow; }
            set
            {
                if (_config.CloseSelfWindow != value)
                {
                    _config.CloseSelfWindow = value;
                    _configService.Save(_config);
                    OnPropertyChanged("CloseSelfWindow");
                }
            }
        }

        public bool MuteHiddenApps
        {
            get { return _config.MuteHiddenApps; }
            set
            {
                if (_config.MuteHiddenApps != value)
                {
                    _config.MuteHiddenApps = value;
                    _configService.Save(_config);
                    OnPropertyChanged("MuteHiddenApps");
                    if (!value)
                    {
                        _audioMuteService.UnmuteAll();
                        _hideService.PersistJournal();
                    }
                }
            }
        }

        public bool RunAsAdmin
        {
            get { return _config.RunAsAdmin; }
            set
            {
                if (_config.RunAsAdmin != value)
                {
                    _config.RunAsAdmin = value;
                    _configService.Save(_config);
                    OnPropertyChanged("RunAsAdmin");
                }
            }
        }

        public string AdminStatusText
        {
            get { return IsElevated ? _loc["AdminActiveText"] : _loc["AdminStandardText"]; }
        }

        public int HiddenCount
        {
            get { return _hideService.HiddenWindowCount; }
        }

        public bool HasHiddenWindows
        {
            get { return _hideService.HiddenWindowCount > 0; }
        }

        public bool IsClosingHidden
        {
            get { return _isClosingHidden; }
            set
            {
                if (_isClosingHidden != value)
                {
                    _isClosingHidden = value;
                    OnPropertyChanged("IsClosingHidden");
                    OnPropertyChanged("CanCloseHiddenNow");
                }
            }
        }

        public bool CanCloseHiddenNow
        {
            get { return !_isClosingHidden && _hideService.HiddenWindowCount > 0; }
        }

        public string HiddenCountText
        {
            get { return _loc.Format("HiddenCountBadge", _hideService.HiddenWindowCount); }
        }

        public bool HasNoPrograms
        {
            get { return _programs.Count == 0; }
        }

        public bool IsSelfHidden
        {
            get { return _isSelfHidden; }
            set
            {
                if (_isSelfHidden != value)
                {
                    _isSelfHidden = value;
                    OnPropertyChanged("IsSelfHidden");
                }
            }
        }

        public bool HasHotkeyWarning
        {
            get { return !string.IsNullOrEmpty(_hotkeyWarningKeys); }
        }

        public string HotkeyWarningText
        {
            get
            {
                if (string.IsNullOrEmpty(_hotkeyWarningKeys))
                {
                    return string.Empty;
                }
                return _loc.Format("HotkeyRegistrationWarningBody", _hotkeyWarningKeys);
            }
        }

        public void SetHotkeyWarning(string failedKeys)
        {
            _hotkeyWarningKeys = failedKeys ?? string.Empty;
            OnPropertyChanged("HasHotkeyWarning");
            OnPropertyChanged("HotkeyWarningText");
        }

        public void NotifyHotkeysUpdated()
        {
            OnPropertyChanged("HideHotkeyText");
            OnPropertyChanged("ShowHotkeyText");
            OnPropertyChanged("CloseHotkeyText");
            OnPropertyChanged("HotkeyWarningText");
        }

        public void NotifyHiddenStateChanged()
        {
            HashSet<string> hiddenKeys = _hideService.GetHiddenProgramKeys();
            for (int i = 0; i < _programs.Count; i++)
            {
                ProgramItemViewModel vm = _programs[i];
                bool hidden = hiddenKeys.Contains(vm.ProgramKey) ||
                              (!string.IsNullOrEmpty(vm.ExeName) && hiddenKeys.Contains(ConfigService.NormalizeProgramKey(null, vm.ExeName)));
                vm.IsHiddenByUs = hidden;
            }

            OnPropertyChanged("HiddenCount");
            OnPropertyChanged("HasHiddenWindows");
            OnPropertyChanged("CanCloseHiddenNow");
            OnPropertyChanged("HiddenCountText");
        }

        public HashSet<string> GetMarkedProgramKeys()
        {
            HashSet<string> keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < _programs.Count; i++)
            {
                if (_programs[i].IsMarkedForHide)
                {
                    keys.Add(_programs[i].ProgramKey);
                }
            }
            return keys;
        }

        public void RefreshPrograms()
        {
            if (_isRefreshPaused)
            {
                return;
            }

            List<DiscoveredProgram> openPrograms = _enumerator.GetOpenPrograms();
            HashSet<string> hiddenKeys = _hideService.GetHiddenProgramKeys();
            Dictionary<string, DiscoveredProgram> openByKey = new Dictionary<string, DiscoveredProgram>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < openPrograms.Count; i++)
            {
                openByKey[openPrograms[i].ProgramKey] = openPrograms[i];
            }

            _isLoading = true;
            try
            {
                // Update existing entries & remove closed unmarked entries
                for (int i = _programs.Count - 1; i >= 0; i--)
                {
                    ProgramItemViewModel vm = _programs[i];
                    bool isHidden = hiddenKeys.Contains(vm.ProgramKey) ||
                                    (!string.IsNullOrEmpty(vm.ExeName) && hiddenKeys.Contains(ConfigService.NormalizeProgramKey(null, vm.ExeName)));

                    DiscoveredProgram open;
                    if (openByKey.TryGetValue(vm.ProgramKey, out open))
                    {
                        vm.ExePath = open.ExePath;
                        vm.ExeName = open.ExeName;
                        if (!string.IsNullOrEmpty(open.DisplayName))
                        {
                            vm.DisplayName = open.DisplayName;
                        }
                        if (open.Icon != null)
                        {
                            vm.Icon = open.Icon;
                        }
                        vm.WindowCount = open.WindowHandles.Count;
                        vm.IsRunning = true;
                        vm.IsHiddenByUs = isHidden;

                        if (vm.IsMarkedForHide && !isHidden)
                        {
                            TrackMarkedProgramOpen(vm, open.ProcessIds);
                        }
                        else if (!vm.IsMarkedForHide)
                        {
                            _launchAudioWatches.Remove(vm.ProgramKey);
                        }
                    }
                    else
                    {
                        vm.WindowCount = 0;
                        vm.IsRunning = isHidden;
                        vm.IsHiddenByUs = isHidden;

                        if (!isHidden)
                        {
                            _launchAudioWatches.Remove(vm.ProgramKey);
                        }

                        if (!vm.IsMarkedForHide && !isHidden)
                        {
                            _programs.RemoveAt(i);
                            _programLookup.Remove(vm.ProgramKey);
                        }
                    }
                }

                // Add newly opened programs
                for (int i = 0; i < openPrograms.Count; i++)
                {
                    DiscoveredProgram open = openPrograms[i];
                    if (_programLookup.ContainsKey(open.ProgramKey))
                    {
                        continue;
                    }

                    ProgramItemViewModel vm = new ProgramItemViewModel(_loc, open.ProgramKey, OnProgramMarkedChanged);
                    vm.ExePath = open.ExePath;
                    vm.ExeName = open.ExeName;
                    vm.DisplayName = open.DisplayName;
                    vm.Icon = open.Icon;
                    vm.WindowCount = open.WindowHandles.Count;
                    vm.IsRunning = true;
                    vm.IsHiddenByUs = hiddenKeys.Contains(open.ProgramKey);
                    vm.SetMarkedSilently(false);

                    _programLookup[open.ProgramKey] = vm;
                    _programs.Add(vm);
                }

                SortProgramsStable();
            }
            finally
            {
                _isLoading = false;
            }

            OnPropertyChanged("HasNoPrograms");
            OnPropertyChanged("HiddenCount");
            OnPropertyChanged("HasHiddenWindows");
            OnPropertyChanged("CanCloseHiddenNow");
            OnPropertyChanged("HiddenCountText");

            ProcessAudioHealing();
        }

        public void ProcessAudioHealing()
        {
            if (_hideService.HiddenWindowCount > 0)
            {
                return;
            }

            bool journalDirty = false;

            if (_audioMuteService.HasPendingUnmutes)
            {
                if (_audioMuteService.ProcessPendingUnmutes())
                {
                    journalDirty = true;
                }
            }

            if (_config.MuteHiddenApps && _launchAudioWatches.Count > 0)
            {
                DateTime nowUtc = DateTime.UtcNow;
                foreach (LaunchAudioWatchState watch in _launchAudioWatches.Values)
                {
                    if (watch.VerifiedForCurrentRun)
                    {
                        continue;
                    }

                    if ((nowUtc - watch.WatchStartedUtc).TotalSeconds > LaunchAudioWatchMaxSeconds)
                    {
                        watch.VerifiedForCurrentRun = true;
                        continue;
                    }

                    bool pendingChanged;
                    bool foundLiveSession = _audioMuteService.TryEnsureProgramUnmuted(
                        watch.KnownPids,
                        watch.ProgramKey,
                        watch.ExeNameKey,
                        out pendingChanged);

                    if (pendingChanged)
                    {
                        journalDirty = true;
                    }

                    if (foundLiveSession)
                    {
                        watch.VerifiedForCurrentRun = true;
                    }
                }
            }

            if (journalDirty)
            {
                _hideService.PersistJournal();
            }
        }

        private void TrackMarkedProgramOpen(ProgramItemViewModel vm, HashSet<uint> processIds)
        {
            string exeNameKey = ConfigService.NormalizeProgramKey(null, vm.ExeName);
            LaunchAudioWatchState watch;
            if (!_launchAudioWatches.TryGetValue(vm.ProgramKey, out watch))
            {
                watch = new LaunchAudioWatchState();
                watch.ProgramKey = vm.ProgramKey;
                watch.ExeNameKey = exeNameKey;
                watch.KnownPids = new HashSet<uint>();
                if (processIds != null)
                {
                    foreach (uint pid in processIds)
                    {
                        if (pid != 0)
                        {
                            watch.KnownPids.Add(pid);
                        }
                    }
                }
                watch.VerifiedForCurrentRun = false;
                watch.WatchStartedUtc = DateTime.UtcNow;
                _launchAudioWatches[vm.ProgramKey] = watch;
                return;
            }

            watch.ExeNameKey = exeNameKey;

            if (watch.KnownPids.Count == 0)
            {
                if (processIds != null)
                {
                    foreach (uint pid in processIds)
                    {
                        if (pid != 0)
                        {
                            watch.KnownPids.Add(pid);
                        }
                    }
                }
                return;
            }

            bool hasOverlap = false;
            if (processIds != null)
            {
                foreach (uint pid in processIds)
                {
                    if (pid != 0 && watch.KnownPids.Contains(pid))
                    {
                        hasOverlap = true;
                        break;
                    }
                }
            }

            if (!hasOverlap && processIds != null && processIds.Count > 0)
            {
                // Process exited and restarted with new PIDs between refresh ticks
                watch.KnownPids.Clear();
                foreach (uint pid in processIds)
                {
                    if (pid != 0)
                    {
                        watch.KnownPids.Add(pid);
                    }
                }
                watch.VerifiedForCurrentRun = false;
                watch.WatchStartedUtc = DateTime.UtcNow;
            }
            else if (processIds != null)
            {
                foreach (uint pid in processIds)
                {
                    if (pid != 0)
                    {
                        watch.KnownPids.Add(pid);
                    }
                }
            }
        }

        private void LoadInitialMarkedPrograms()
        {
            _isLoading = true;
            try
            {
                for (int i = 0; i < _config.MarkedPrograms.Count; i++)
                {
                    SavedProgramEntry saved = _config.MarkedPrograms[i];
                    string key = ConfigService.NormalizeProgramKey(saved.ExePath, saved.ExeName);
                    if (string.IsNullOrEmpty(key) || _programLookup.ContainsKey(key))
                    {
                        continue;
                    }

                    ProgramItemViewModel vm = new ProgramItemViewModel(_loc, key, OnProgramMarkedChanged);
                    vm.ExePath = saved.ExePath;
                    vm.ExeName = !string.IsNullOrEmpty(saved.ExeName)
                        ? saved.ExeName
                        : (!string.IsNullOrEmpty(saved.ExePath) ? Path.GetFileName(saved.ExePath) : key);
                    vm.DisplayName = !string.IsNullOrEmpty(saved.DisplayName)
                        ? saved.DisplayName
                        : Path.GetFileNameWithoutExtension(vm.ExeName);
                    vm.Icon = _enumerator.GetOrLoadIcon(saved.ExePath);
                    vm.IsRunning = false;
                    vm.WindowCount = 0;
                    vm.IsHiddenByUs = false;
                    vm.SetMarkedSilently(true);

                    _programLookup[key] = vm;
                    _programs.Add(vm);
                }
            }
            finally
            {
                _isLoading = false;
            }
        }

        private void OnProgramMarkedChanged(ProgramItemViewModel item)
        {
            if (_isLoading || item == null)
            {
                return;
            }

            SyncMarkedProgramsToConfig();

            if (item.IsMarkedForHide)
            {
                if (item.IsRunning && !item.IsHiddenByUs && !_launchAudioWatches.ContainsKey(item.ProgramKey))
                {
                    LaunchAudioWatchState existingRun = new LaunchAudioWatchState();
                    existingRun.ProgramKey = item.ProgramKey;
                    existingRun.ExeNameKey = ConfigService.NormalizeProgramKey(null, item.ExeName);
                    existingRun.KnownPids = new HashSet<uint>();
                    existingRun.VerifiedForCurrentRun = true;
                    existingRun.WatchStartedUtc = DateTime.UtcNow;
                    _launchAudioWatches[item.ProgramKey] = existingRun;
                }
            }
            else
            {
                _launchAudioWatches.Remove(item.ProgramKey);

                if (item.IsHiddenByUs)
                {
                    _hideService.RestoreProgram(item.ProgramKey);
                    _audioMuteService.UnmuteProgram(item.ProgramKey);
                    _hideService.PersistJournal();
                    NotifyHiddenStateChanged();
                    RefreshPrograms();
                }
                else if (!item.IsRunning)
                {
                    // Closed saved entry was unmarked: remove it cleanly after the ComboBox popup closes
                    RemoveClosedItemDeferred(item);
                }
            }
        }

        private void RemoveClosedItemDeferred(ProgramItemViewModel item)
        {
            Action removeAction = delegate()
            {
                if (!item.IsMarkedForHide && !item.IsRunning && !item.IsHiddenByUs)
                {
                    _programs.Remove(item);
                    _programLookup.Remove(item.ProgramKey);
                    OnPropertyChanged("HasNoPrograms");
                }
            };

            if (Application.Current != null && Application.Current.Dispatcher != null)
            {
                Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, removeAction);
            }
            else
            {
                removeAction();
            }
        }

        private void SyncMarkedProgramsToConfig()
        {
            List<SavedProgramEntry> marked = new List<SavedProgramEntry>();
            for (int i = 0; i < _programs.Count; i++)
            {
                ProgramItemViewModel vm = _programs[i];
                if (!vm.IsMarkedForHide)
                {
                    continue;
                }

                SavedProgramEntry entry = new SavedProgramEntry();
                entry.ExePath = vm.ExePath ?? string.Empty;
                entry.ExeName = vm.ExeName ?? string.Empty;
                entry.DisplayName = vm.DisplayName ?? string.Empty;
                marked.Add(entry);
            }

            _config.MarkedPrograms = marked;
            _configService.Save(_config);
        }

        private void SortProgramsStable()
        {
            List<ProgramItemViewModel> sorted = new List<ProgramItemViewModel>(_programs);
            sorted.Sort(delegate(ProgramItemViewModel a, ProgramItemViewModel b)
            {
                int markCmp = b.IsMarkedForHide.CompareTo(a.IsMarkedForHide);
                if (markCmp != 0)
                {
                    return markCmp;
                }

                int runCmp = b.IsRunning.CompareTo(a.IsRunning);
                if (runCmp != 0)
                {
                    return runCmp;
                }

                return string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
            });

            for (int targetIndex = 0; targetIndex < sorted.Count; targetIndex++)
            {
                ProgramItemViewModel desired = sorted[targetIndex];
                int currentIndex = _programs.IndexOf(desired);
                if (currentIndex >= 0 && currentIndex != targetIndex)
                {
                    _programs.Move(currentIndex, targetIndex);
                }
            }
        }

        private void RestartAsAdministrator()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                ProcessStartInfo psi = new ProcessStartInfo(exePath);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.Arguments = "--elevate-handoff";

                _hideService.RestoreAll();
                _audioMuteService.UnmuteAll();
                _hideService.PersistJournal();

                Process.Start(psi);
                if (Application.Current != null)
                {
                    Application.Current.Shutdown();
                }
            }
            catch (Exception ex)
            {
                Action<string> errHandler = RequestElevationFailed;
                if (errHandler != null)
                {
                    errHandler(ex.Message);
                }
            }
        }

        public static bool CheckIsElevated()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    if (identity == null)
                    {
                        return false;
                    }
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }
    }
}
