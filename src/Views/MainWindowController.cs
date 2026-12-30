using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;
using WindowsHider.Models;
using WindowsHider.Native;
using WindowsHider.Services;
using WindowsHider.ViewModels;

namespace WindowsHider.Views
{
    public class MainWindowController : IDisposable
    {
        private const string MainWindowResourceName = "WindowsHider.MainWindow.xaml";

        private readonly Window _window;
        private readonly MainViewModel _viewModel;
        private readonly HotkeyManager _hotkeyManager;
        private readonly WindowHideService _hideService;
        private readonly AudioMuteService _audioMuteService;
        private readonly ConfigService _configService;
        private readonly LocalizationService _loc;
        private readonly uint _wakeupMessageId;

        private DispatcherTimer _refreshTimer;
        private DispatcherTimer _audioWatchTimer;
        private HwndSource _hwndSource;
        private IntPtr _hwnd;
        private int _openDropdownCount;
        private bool _disposed;

        public MainWindowController(
            MainViewModel viewModel,
            HotkeyManager hotkeyManager,
            WindowHideService hideService,
            AudioMuteService audioMuteService,
            ConfigService configService,
            LocalizationService loc,
            uint wakeupMessageId)
        {
            _viewModel = viewModel;
            _hotkeyManager = hotkeyManager;
            _hideService = hideService;
            _audioMuteService = audioMuteService;
            _configService = configService;
            _loc = loc;
            _wakeupMessageId = wakeupMessageId;

            _window = LoadMainWindowFromResource();
            _window.DataContext = _viewModel;
            ApplyCurrentTheme();

            _viewModel.RequestChangeHideHotkey += OnChangeHideHotkey;
            _viewModel.RequestChangeShowHotkey += OnChangeShowHotkey;
            _viewModel.RequestHideNow += ExecuteHideAll;
            _viewModel.RequestShowAllNow += ExecuteShowAll;
            _viewModel.RequestThemeUpdate += ApplyCurrentTheme;
            _viewModel.RequestElevationFailed += OnElevationFailed;

            SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;

            _hotkeyManager.HideHotkeyPressed += ExecuteHideAll;
            _hotkeyManager.ShowHotkeyPressed += ExecuteShowAll;

            _window.SourceInitialized += OnWindowSourceInitialized;
            _window.Closing += OnWindowClosing;

            // Pause periodic list mutation while any ComboBox dropdown is open
            EventManager.RegisterClassHandler(typeof(ComboBox), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnComboBoxLoaded));
            EventManager.RegisterClassHandler(typeof(ComboBox), FrameworkElement.UnloadedEvent, new RoutedEventHandler(OnComboBoxUnloaded));
        }

        public Window Window
        {
            get { return _window; }
        }

        public void Show()
        {
            _viewModel.RefreshPrograms();
            _viewModel.NotifyHiddenStateChanged();
            SyncAudioWatchTimer();
            _window.Show();
        }

        private void OnWindowSourceInitialized(object sender, EventArgs e)
        {
            WindowInteropHelper helper = new WindowInteropHelper(_window);
            _hwnd = helper.Handle;

            _hwndSource = HwndSource.FromHwnd(_hwnd);
            if (_hwndSource != null)
            {
                _hwndSource.AddHook(IpcWndProc);
            }

            if (_wakeupMessageId != 0)
            {
                // Allow a non-elevated second launch to wake an elevated hidden instance
                NativeMethods.ChangeWindowMessageFilterEx(_hwnd, _wakeupMessageId, NativeMethods.MSGFLT_ALLOW, IntPtr.Zero);
            }

            _hotkeyManager.Initialize(_hwnd, _viewModel.Config.HideHotkey, _viewModel.Config.ShowHotkey);
            ApplyCurrentTheme();
            UpdateHotkeyWarningState();

            _audioWatchTimer = new DispatcherTimer();
            _audioWatchTimer.Interval = TimeSpan.FromMilliseconds(1000);
            _audioWatchTimer.Tick += delegate(object s, EventArgs args)
            {
                if (_hideService.HiddenWindowCount > 0)
                {
                    _audioWatchTimer.Stop();
                    return;
                }
                _viewModel.ProcessAudioHealing();
                if (!_viewModel.HasActiveFastAudioWatches)
                {
                    _audioWatchTimer.Stop();
                }
            };

            _refreshTimer = new DispatcherTimer();
            _refreshTimer.Interval = TimeSpan.FromMilliseconds(2500);
            _refreshTimer.Tick += delegate(object s, EventArgs args)
            {
                if ((_window.IsVisible && !_viewModel.IsSelfHidden) || _hideService.HiddenWindowCount == 0)
                {
                    _viewModel.RefreshPrograms();
                    SyncAudioWatchTimer();
                }
            };
            _refreshTimer.Start();
            SyncAudioWatchTimer();
        }

        private IntPtr IpcWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (_wakeupMessageId != 0 && (uint)msg == _wakeupMessageId)
            {
                handled = true;
                BringMainWindowToFront();
            }
            return IntPtr.Zero;
        }

        private void ExecuteHideAll()
        {
            if (_audioWatchTimer != null)
            {
                _audioWatchTimer.Stop();
            }

            HashSet<string> markedKeys = _viewModel.GetMarkedProgramKeys();
            HashSet<uint> affectedPids = _hideService.HideMarkedPrograms(markedKeys, delegate()
            {
                _viewModel.NotifyHiddenStateChanged();
            });

            HashSet<string> actuallyHiddenKeys = _hideService.GetHiddenProgramKeys();
            if (_viewModel.MuteHiddenApps && (affectedPids.Count > 0 || actuallyHiddenKeys.Count > 0))
            {
                _audioMuteService.MutePrograms(affectedPids, actuallyHiddenKeys);
                _hideService.PersistJournal();
            }

            if (_viewModel.HideSelfWindow)
            {
                HideSelf();
            }
        }

        private void ExecuteShowAll()
        {
            bool hasTargetWindows = _hideService.HiddenWindowCount > 0;

            if (_viewModel.IsSelfHidden || !_window.IsVisible)
            {
                RestoreSelfWindow(!hasTargetWindows);
            }

            _hideService.RestoreAll();
            _audioMuteService.UnmuteAll();
            _hideService.PersistJournal();

            _viewModel.NotifyHiddenStateChanged();
            _viewModel.RefreshPrograms();
            SyncAudioWatchTimer();
        }

        private void SyncAudioWatchTimer()
        {
            if (_audioWatchTimer == null)
            {
                return;
            }

            bool shouldRun = _viewModel.HasActiveFastAudioWatches && _hideService.HiddenWindowCount == 0;
            if (shouldRun && !_audioWatchTimer.IsEnabled)
            {
                _audioWatchTimer.Start();
            }
            else if (!shouldRun && _audioWatchTimer.IsEnabled)
            {
                _audioWatchTimer.Stop();
            }
        }

        private void HideSelf()
        {
            _viewModel.IsSelfHidden = true;
            _window.ShowInTaskbar = false;
            _window.Hide();
            if (_hwnd != IntPtr.Zero)
            {
                NativeMethods.ShowWindow(_hwnd, NativeMethods.SW_HIDE);
            }
        }

        private void RestoreSelfWindow(bool activate)
        {
            _viewModel.IsSelfHidden = false;
            _window.ShowInTaskbar = true;
            _window.ShowActivated = activate;

            try
            {
                if (!_window.IsVisible)
                {
                    _window.Show();
                }
            }
            finally
            {
                _window.ShowActivated = true;
            }

            if (_hwnd != IntPtr.Zero)
            {
                NativeMethods.ShowWindow(_hwnd, activate ? NativeMethods.SW_SHOW : NativeMethods.SW_SHOWNOACTIVATE);
            }
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            if (activate)
            {
                _window.Activate();
            }
        }

        private void BringMainWindowToFront()
        {
            RestoreSelfWindow(true);
            _viewModel.RefreshPrograms();
            SyncAudioWatchTimer();
        }

        private void OnChangeHideHotkey()
        {
            _hotkeyManager.Suspend();
            try
            {
                HotkeyCaptureDialog dlg = new HotkeyCaptureDialog(
                    _window,
                    _loc,
                    _loc["HotkeyDialogTitleHide"],
                    _viewModel.Config.HideHotkey,
                    _viewModel.Config.ShowHotkey,
                    _viewModel.IsDarkThemeActive,
                    delegate(HotkeyConfig candidate)
                    {
                        return _hotkeyManager.TryUpdateHideHotkey(candidate);
                    });

                if (dlg.ShowDialog() == true && dlg.ResultBinding != null)
                {
                    _viewModel.Config.HideHotkey = dlg.ResultBinding.Clone();
                    _configService.Save(_viewModel.Config);
                    _viewModel.NotifyHotkeysUpdated();
                }
            }
            finally
            {
                _hotkeyManager.Resume();
                UpdateHotkeyWarningState();
            }
        }

        private void OnChangeShowHotkey()
        {
            _hotkeyManager.Suspend();
            try
            {
                HotkeyCaptureDialog dlg = new HotkeyCaptureDialog(
                    _window,
                    _loc,
                    _loc["HotkeyDialogTitleShow"],
                    _viewModel.Config.ShowHotkey,
                    _viewModel.Config.HideHotkey,
                    _viewModel.IsDarkThemeActive,
                    delegate(HotkeyConfig candidate)
                    {
                        return _hotkeyManager.TryUpdateShowHotkey(candidate);
                    });

                if (dlg.ShowDialog() == true && dlg.ResultBinding != null)
                {
                    _viewModel.Config.ShowHotkey = dlg.ResultBinding.Clone();
                    _configService.Save(_viewModel.Config);
                    _viewModel.NotifyHotkeysUpdated();
                }
            }
            finally
            {
                _hotkeyManager.Resume();
                UpdateHotkeyWarningState();
            }
        }

        private void UpdateHotkeyWarningState()
        {
            List<string> failed = new List<string>();
            if (!_hotkeyManager.IsHideRegistered) failed.Add(_viewModel.HideHotkeyText);
            if (!_hotkeyManager.IsShowRegistered) failed.Add(_viewModel.ShowHotkeyText);
            _viewModel.SetHotkeyWarning(string.Join(", ", failed.ToArray()));
        }

        private void OnElevationFailed(string reason)
        {
            MessageBox.Show(
                _window,
                _loc.Format("ElevationErrorMessage", reason),
                _loc["ElevationErrorTitle"],
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        private void OnComboBoxLoaded(object sender, RoutedEventArgs e)
        {
            ComboBox cb = sender as ComboBox;
            if (cb != null)
            {
                cb.DropDownOpened -= OnAnyComboDropDownOpened;
                cb.DropDownClosed -= OnAnyComboDropDownClosed;
                cb.DropDownOpened += OnAnyComboDropDownOpened;
                cb.DropDownClosed += OnAnyComboDropDownClosed;
            }
        }

        private void OnComboBoxUnloaded(object sender, RoutedEventArgs e)
        {
            ComboBox cb = sender as ComboBox;
            if (cb != null)
            {
                cb.DropDownOpened -= OnAnyComboDropDownOpened;
                cb.DropDownClosed -= OnAnyComboDropDownClosed;
                if (cb.IsDropDownOpen && _openDropdownCount > 0)
                {
                    _openDropdownCount--;
                    if (_openDropdownCount == 0)
                    {
                        _viewModel.IsRefreshPaused = false;
                    }
                }
            }
        }

        private void OnAnyComboDropDownOpened(object sender, EventArgs e)
        {
            _openDropdownCount++;
            _viewModel.IsRefreshPaused = true;
        }

        private void OnAnyComboDropDownClosed(object sender, EventArgs e)
        {
            if (_openDropdownCount > 0)
            {
                _openDropdownCount--;
            }
            if (_openDropdownCount == 0)
            {
                _viewModel.IsRefreshPaused = false;
            }
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_refreshTimer != null)
            {
                _refreshTimer.Stop();
            }
            if (_audioWatchTimer != null)
            {
                _audioWatchTimer.Stop();
            }

            // Guarantee no hidden windows or muted audio remain orphaned on exit
            _hideService.RestoreAll();
            _audioMuteService.UnmuteAll();
            _hideService.PersistJournal();
            Dispose();
        }

        private static Window LoadMainWindowFromResource()
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream stream = asm.GetManifestResourceStream(MainWindowResourceName))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException("Embedded XAML resource not found: " + MainWindowResourceName);
                }
                return (Window)XamlReader.Load(stream);
            }
        }

        private void ApplyCurrentTheme()
        {
            ThemeService.ApplyThemeToWindow(_window, _hwnd, _viewModel.IsDarkThemeActive);
        }

        private void OnSystemUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }
            if ((e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.VisualStyle) &&
                _viewModel.SelectedTheme == ThemeService.ThemeSystem)
            {
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(ApplyCurrentTheme));
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            SystemEvents.UserPreferenceChanged -= OnSystemUserPreferenceChanged;
            _hotkeyManager.Dispose();
            _hideService.Dispose();
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(IpcWndProc);
            }
        }
    }
}
