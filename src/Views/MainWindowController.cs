using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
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
        private bool _isExplicitCloseAfterHidden;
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
            _viewModel.RequestChangeCloseHotkey += OnChangeCloseHotkey;
            _viewModel.RequestHideNow += ExecuteHideAll;
            _viewModel.RequestShowAllNow += ExecuteShowAll;
            _viewModel.RequestCloseHiddenNow += OnCloseHiddenButtonClick;
            _viewModel.RequestThemeUpdate += ApplyCurrentTheme;
            _viewModel.RequestElevationFailed += OnElevationFailed;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;

            SystemEvents.UserPreferenceChanged += OnSystemUserPreferenceChanged;

            _hotkeyManager.HideHotkeyPressed += ExecuteHideAll;
            _hotkeyManager.ShowHotkeyPressed += ExecuteShowAll;
            _hotkeyManager.CloseHotkeyPressed += OnCloseHiddenHotkeyPressed;

            _window.SourceInitialized += OnWindowSourceInitialized;
            _window.Loaded += OnWindowLoaded;
            _window.SizeChanged += OnWindowLoadedOrResized;
            _window.Closing += OnWindowClosing;

            ScrollViewer rootScroll = _window.FindName("RootScrollViewer") as ScrollViewer;
            if (rootScroll != null)
            {
                rootScroll.SizeChanged += OnWindowLoadedOrResized;
            }
            Grid rootContent = _window.FindName("RootContentGrid") as Grid;
            if (rootContent != null)
            {
                rootContent.SizeChanged += OnRootContentSizeChanged;
            }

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

            _hotkeyManager.Initialize(_hwnd, _viewModel.Config.HideHotkey, _viewModel.Config.ShowHotkey, _viewModel.Config.CloseHotkey);
            ApplyCurrentTheme();
            UpdateHotkeyWarningState();
            ApplyResponsiveWindowLayout(_window);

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

        private void OnCloseHiddenButtonClick()
        {
            ExecuteCloseHidden(false);
        }

        private void OnCloseHiddenHotkeyPressed()
        {
            ExecuteCloseHidden(true);
        }

        private void ExecuteCloseHidden(bool fromHotkey)
        {
            if (_hideService.IsClosingHidden || _viewModel.IsClosingHidden)
            {
                return;
            }

            int hiddenCount = _hideService.HiddenWindowCount;
            if (hiddenCount == 0)
            {
                if (fromHotkey && _viewModel.IsSelfHidden && _viewModel.CloseSelfWindow)
                {
                    _isExplicitCloseAfterHidden = true;
                    _window.Close();
                }
                return;
            }

            if (_audioWatchTimer != null)
            {
                _audioWatchTimer.Stop();
            }

            _viewModel.IsClosingHidden = true;
            _viewModel.NotifyHiddenStateChanged();

            _hideService.CloseAllHiddenProgramsAsync(5000, delegate()
            {
                _viewModel.IsClosingHidden = false;
                _viewModel.NotifyHiddenStateChanged();

                if (_viewModel.CloseSelfWindow)
                {
                    _isExplicitCloseAfterHidden = true;
                    _window.Close();
                }
                else if (!_viewModel.IsSelfHidden && _window.IsVisible)
                {
                    _viewModel.RefreshPrograms();
                    SyncAudioWatchTimer();
                }
            });
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (_disposed)
            {
                return;
            }
            ApplyResponsiveWindowLayout(_window);
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate()
            {
                if (!_disposed)
                {
                    ApplyResponsiveWindowLayout(_window);
                }
            }));
        }

        private void OnWindowLoadedOrResized(object sender, EventArgs e)
        {
            if (!_disposed)
            {
                ApplyResponsiveWindowLayout(_window);
            }
        }

        private void OnRootContentSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!_disposed)
            {
                ScrollViewer rootScroll = _window.FindName("RootScrollViewer") as ScrollViewer;
                SyncScrollViewerExtent(rootScroll, sender as FrameworkElement);
            }
        }

        private static void SyncScrollViewerExtent(ScrollViewer rootScroll, FrameworkElement rootContent)
        {
            if (rootScroll == null || rootContent == null || rootContent.ActualHeight <= 0.0)
            {
                return;
            }

            double expectedExtent = rootContent.ActualHeight + rootContent.Margin.Top + rootContent.Margin.Bottom;
            if (Math.Abs(rootScroll.ExtentHeight - expectedExtent) > 0.5)
            {
                UIElement presenter = VisualTreeHelper.GetParent(rootContent) as UIElement;
                if (presenter != null)
                {
                    presenter.InvalidateMeasure();
                }
                rootScroll.InvalidateMeasure();
                rootScroll.InvalidateScrollInfo();
            }
        }

        private void OnViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (_disposed || e == null)
            {
                return;
            }
            if (e.PropertyName == "SelectedLanguage" ||
                e.PropertyName == "HideHotkeyText" ||
                e.PropertyName == "ShowHotkeyText" ||
                e.PropertyName == "CloseHotkeyText")
            {
                _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate()
                {
                    if (!_disposed)
                    {
                        ApplyResponsiveWindowLayout(_window);
                    }
                }));
            }
        }

        public static void ApplyResponsiveWindowLayout(Window window)
        {
            if (window == null)
            {
                return;
            }

            ScrollViewer rootScroll = window.FindName("RootScrollViewer") as ScrollViewer;
            Grid rootContent = window.FindName("RootContentGrid") as Grid;
            if (rootScroll != null && rootContent != null && rootScroll.ViewportHeight > 36.0)
            {
                rootContent.MinHeight = rootScroll.ViewportHeight - 36.0;
            }

            Grid cardsGrid = window.FindName("HotkeyCardsGrid") as Grid;
            Border hideCard = window.FindName("HideCardBorder") as Border;
            Border showCard = window.FindName("ShowCardBorder") as Border;
            Border closeCard = window.FindName("CloseCardBorder") as Border;
            if (cardsGrid == null || hideCard == null || showCard == null || closeCard == null)
            {
                return;
            }

            double reqHide = MeasureCardActionMinWidth(window, "HideKeycapText", "HideChangeBtn", "HideActionBtn");
            double reqShow = MeasureCardActionMinWidth(window, "ShowKeycapText", "ShowChangeBtn", "ShowActionBtn");
            double reqClose = MeasureCardActionMinWidth(window, "CloseKeycapText", "CloseChangeBtn", "CloseActionBtn");
            double maxCardReq = Math.Max(reqHide, Math.Max(reqShow, reqClose));

            double availWidth = cardsGrid.ActualWidth;
            if (availWidth <= 0)
            {
                double winW = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
                availWidth = winW - 52.0;
            }

            int desiredMode;
            if (availWidth >= (3.0 * maxCardReq) + 24.0)
            {
                desiredMode = 3;
            }
            else if (availWidth >= (2.0 * maxCardReq) + 12.0)
            {
                desiredMode = 2;
            }
            else
            {
                desiredMode = 1;
            }

            int currentColCount = cardsGrid.ColumnDefinitions.Count;
            int currentMode = (currentColCount == 5) ? 3 : ((currentColCount == 3) ? 2 : 1);
            if (currentMode == desiredMode && cardsGrid.RowDefinitions.Count > 0)
            {
                SyncScrollViewerExtent(rootScroll, rootContent);
                return;
            }

            cardsGrid.ColumnDefinitions.Clear();
            cardsGrid.RowDefinitions.Clear();

            if (desiredMode == 3)
            {
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                SetCardPlacement(hideCard, 0, 0, 1);
                SetCardPlacement(showCard, 0, 2, 1);
                SetCardPlacement(closeCard, 0, 4, 1);
            }
            else if (desiredMode == 2)
            {
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                SetCardPlacement(hideCard, 0, 0, 1);
                SetCardPlacement(showCard, 0, 2, 1);
                SetCardPlacement(closeCard, 2, 0, 3);
            }
            else
            {
                cardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
                cardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                SetCardPlacement(hideCard, 0, 0, 1);
                SetCardPlacement(showCard, 2, 0, 1);
                SetCardPlacement(closeCard, 4, 0, 1);
            }

            SyncScrollViewerExtent(rootScroll, rootContent);
        }

        private static void SetCardPlacement(UIElement card, int row, int col, int colSpan)
        {
            Grid.SetRow(card, row);
            Grid.SetColumn(card, col);
            Grid.SetColumnSpan(card, colSpan);
        }

        private static double MeasureCardActionMinWidth(Window window, string keycapName, string changeBtnName, string actionBtnName)
        {
            TextBlock keycap = window.FindName(keycapName) as TextBlock;
            Button changeBtn = window.FindName(changeBtnName) as Button;
            Button actionBtn = window.FindName(actionBtnName) as Button;

            double wKey = 120.0;
            double wChange = 72.0;
            double wAction = 120.0;

            if (keycap != null)
            {
                wKey = MeasureTextWidthDetached(
                    keycap.Text,
                    keycap.FontFamily,
                    keycap.FontSize,
                    keycap.FontWeight,
                    keycap.FontStyle,
                    keycap.FontStretch);
            }
            if (changeBtn != null)
            {
                wChange = MeasureButtonWidthSafe(changeBtn);
            }
            if (actionBtn != null)
            {
                wAction = MeasureButtonWidthSafe(actionBtn);
            }

            // Keycap padding/border (22) + gap (8) + gap between buttons (6) + card horizontal padding/border + small buffer (40)
            return wKey + 22.0 + 8.0 + wChange + 6.0 + wAction + 40.0;
        }

        private static double MeasureButtonWidthSafe(Button btn)
        {
            if (btn.ActualWidth > 0.0)
            {
                return btn.ActualWidth;
            }
            string text = btn.Content as string;
            if (text == null)
            {
                text = string.Empty;
            }
            double textW = MeasureTextWidthDetached(
                text,
                btn.FontFamily,
                btn.FontSize,
                btn.FontWeight,
                btn.FontStyle,
                btn.FontStretch);
            return textW + btn.Padding.Left + btn.Padding.Right + btn.BorderThickness.Left + btn.BorderThickness.Right;
        }

        private static double MeasureTextWidthDetached(
            string text,
            FontFamily fontFamily,
            double fontSize,
            FontWeight fontWeight,
            FontStyle fontStyle,
            FontStretch fontStretch)
        {
            TextBlock probe = new TextBlock();
            probe.Text = text ?? string.Empty;
            if (fontFamily != null) probe.FontFamily = fontFamily;
            if (fontSize > 0.0) probe.FontSize = fontSize;
            probe.FontWeight = fontWeight;
            probe.FontStyle = fontStyle;
            probe.FontStretch = fontStretch;
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return probe.DesiredSize.Width;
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
                    new HotkeyConfig[] { _viewModel.Config.ShowHotkey, _viewModel.Config.CloseHotkey },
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
                    new HotkeyConfig[] { _viewModel.Config.HideHotkey, _viewModel.Config.CloseHotkey },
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

        private void OnChangeCloseHotkey()
        {
            _hotkeyManager.Suspend();
            try
            {
                HotkeyCaptureDialog dlg = new HotkeyCaptureDialog(
                    _window,
                    _loc,
                    _loc["HotkeyDialogTitleClose"],
                    _viewModel.Config.CloseHotkey,
                    new HotkeyConfig[] { _viewModel.Config.HideHotkey, _viewModel.Config.ShowHotkey },
                    _viewModel.IsDarkThemeActive,
                    delegate(HotkeyConfig candidate)
                    {
                        return _hotkeyManager.TryUpdateCloseHotkey(candidate);
                    });

                if (dlg.ShowDialog() == true && dlg.ResultBinding != null)
                {
                    _viewModel.Config.CloseHotkey = dlg.ResultBinding.Clone();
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
            if (!_hotkeyManager.IsCloseRegistered) failed.Add(_viewModel.CloseHotkeyText);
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
            if (_hideService.IsClosingHidden)
            {
                _hideService.ForceCompletePendingCloseSync();
            }
            else if (_isExplicitCloseAfterHidden)
            {
                _audioMuteService.UnmuteAll();
                _hideService.PersistJournal();
            }
            else
            {
                _hideService.RestoreAll();
                _audioMuteService.UnmuteAll();
                _hideService.PersistJournal();
            }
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
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _window.Loaded -= OnWindowLoaded;
            _window.SizeChanged -= OnWindowLoadedOrResized;
            ScrollViewer rootScroll = _window.FindName("RootScrollViewer") as ScrollViewer;
            if (rootScroll != null)
            {
                rootScroll.SizeChanged -= OnWindowLoadedOrResized;
            }
            Grid rootContent = _window.FindName("RootContentGrid") as Grid;
            if (rootContent != null)
            {
                rootContent.SizeChanged -= OnRootContentSizeChanged;
            }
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
