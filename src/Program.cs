using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using WindowsHider.Models;
using WindowsHider.Native;
using WindowsHider.Services;
using WindowsHider.ViewModels;
using WindowsHider.Views;

namespace WindowsHider
{
    public static class Program
    {
        private const string SingleInstanceMutexName = "Local\\WindowsHider_SingleInstance_v1";
        private const string WakeupMessageName = "WindowsHider_Wakeup_v1";

        [STAThread]
        public static int Main(string[] args)
        {
            bool noAutoElevate = false;
            bool elevateHandoff = false;

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (string.Equals(args[i], "--no-auto-elevate", StringComparison.OrdinalIgnoreCase))
                    {
                        noAutoElevate = true;
                    }
                    else if (string.Equals(args[i], "--elevate-handoff", StringComparison.OrdinalIgnoreCase))
                    {
                        elevateHandoff = true;
                    }
                }
            }

            ConfigService configService = new ConfigService();
            AppConfig config = configService.Load();

            if (!noAutoElevate && !elevateHandoff && config.RunAsAdmin && !MainViewModel.CheckIsElevated())
            {
                if (TryLaunchElevated())
                {
                    return 0;
                }
            }

            uint wakeupMessageId = NativeMethods.RegisterWindowMessageW(WakeupMessageName);
            bool createdNew;
            using (Mutex mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                if (!createdNew)
                {
                    if (elevateHandoff)
                    {
                        // Wait briefly for the non-elevated instance to close during handoff
                        try
                        {
                            createdNew = mutex.WaitOne(2500, false);
                        }
                        catch (AbandonedMutexException)
                        {
                            createdNew = true;
                        }
                    }

                    if (!createdNew)
                    {
                        if (wakeupMessageId != 0)
                        {
                            NativeMethods.PostMessageW(NativeMethods.HWND_BROADCAST, wakeupMessageId, IntPtr.Zero, IntPtr.Zero);
                        }
                        return 0;
                    }
                }

                LocalizationService loc = new LocalizationService(config.Language);
                WindowEnumerator enumerator = new WindowEnumerator();
                WindowHideService hideService = new WindowHideService();
                AudioMuteService audioMuteService = new AudioMuteService();
                RecoveryJournalService recoveryJournal = new RecoveryJournalService();
                hideService.AttachJournal(recoveryJournal, audioMuteService);
                hideService.RecoverFromPreviousSession(recoveryJournal, audioMuteService);
                HotkeyManager hotkeyManager = new HotkeyManager();

                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                {
                    try { hideService.RestoreAll(); } catch { }
                    try { audioMuteService.UnmuteAll(); } catch { }
                    try { hideService.PersistJournal(); } catch { }
                };

                MainViewModel viewModel = new MainViewModel(
                    configService,
                    config,
                    loc,
                    enumerator,
                    hideService,
                    audioMuteService);

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                app.SessionEnding += delegate(object sender, SessionEndingCancelEventArgs e)
                {
                    try { hideService.RestoreAll(); } catch { }
                    try { audioMuteService.UnmuteAll(); } catch { }
                    try { hideService.PersistJournal(); } catch { }
                };

                using (MainWindowController controller = new MainWindowController(
                    viewModel,
                    hotkeyManager,
                    hideService,
                    audioMuteService,
                    configService,
                    loc,
                    wakeupMessageId))
                {
                    app.MainWindow = controller.Window;
                    controller.Show();
                    app.Run();
                }

                try { mutex.ReleaseMutex(); } catch { }
            }

            return 0;
        }

        private static bool TryLaunchElevated()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                ProcessStartInfo psi = new ProcessStartInfo(exePath);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.Arguments = "--elevate-handoff";
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
