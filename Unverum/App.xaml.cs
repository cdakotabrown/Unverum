using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using System.Threading;
using System;

namespace Unverum
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        protected static bool AlreadyRunning()
        {
            bool running = false;
            try
            {
                // Getting collection of process  
                Process currentProcess = Process.GetCurrentProcess();

                // Check with other process already running   
                foreach (var p in Process.GetProcesses())
                {
                    if (p.Id != currentProcess.Id) // Check running process   
                    {
                        if (p.ProcessName.Equals(currentProcess.ProcessName) && p.MainModule.FileName.Equals(currentProcess.MainModule.FileName))
                        {
                            running = true;
                            break;
                        }
                    }
                }
            }
            catch { }
            return running;
        }
        /// <summary>
        /// Startup sequence:
        /// 1. create the main window;
        /// 2. if no other Unverum is running, register the 1-click handler, show the window and (unless launched by a 1-click link) check for a
        ///    self-update, closing the window if the updater was launched;
        /// 3. handle a 1-click link (an instance started only for it exits when done);
        /// 4. otherwise, if another Unverum is running, say so and exit.
        /// </summary>
        protected async override void OnStartup(StartupEventArgs e)
        {
            ShutdownMode = ShutdownMode.OnMainWindowClose;

            DispatcherUnhandledException += App_DispatcherUnhandledException;
            var args = StartupArgs.Parse(e.Args);
            MainWindow mw = new MainWindow();
            bool otherInstanceRunning = AlreadyRunning();
            if (!otherInstanceRunning)
            {
                // After the window exists so any handler change shows up in its log
                RegistryConfig.InstallGBHandler();
                mw.Show();
                if (args.CheckForSelfUpdate
                    && await AutoUpdater.CheckForUnverumUpdate(new CancellationTokenSource()) == SelfUpdateOutcome.Restarting)
                {
                    mw.Close();
                    return;
                }
            }
            if (args.OneClickLine != null)
                new ModDownloader().Download(args.OneClickLine, otherInstanceRunning);
            else if (otherInstanceRunning)
            {
                MessageBox.Show("Unverum is already running", "Warning", MessageBoxButton.OK, MessageBoxImage.Exclamation);
                // The main window was never shown, so closing it can't end this instance
                Shutdown();
            }
        }
        private static void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            MessageBox.Show($"Unhandled exception occurred:\n{e.Exception.Message}\n\nInner Exception:\n{e.Exception.InnerException}" +
                $"\n\nStack Trace:\n{e.Exception.StackTrace}", "Error", MessageBoxButton.OK,
                             MessageBoxImage.Error);

            e.Handled = true;
            App.Current.Dispatcher.Invoke((Action)delegate
            {
                ((MainWindow)Current.MainWindow).ModGrid.IsEnabled = true;
                ((MainWindow)Current.MainWindow).ConfigButton.IsEnabled = true;
                ((MainWindow)Current.MainWindow).LaunchButton.IsEnabled = true;
                ((MainWindow)Current.MainWindow).OpenModsButton.IsEnabled = true;
                ((MainWindow)Current.MainWindow).UpdateButton.IsEnabled = true;
                ((MainWindow)Current.MainWindow).GameBox.IsEnabled = true;
                ((MainWindow)Current.MainWindow).EditLoadoutsButton.IsEnabled = true;
                ((MainWindow)Current.MainWindow).LoadoutsBox.IsEnabled = true;
                if (Global.config != null && Global.config.CurrentGame != "Dragon Ball FighterZ")
                    ((MainWindow)Current.MainWindow).LauncherOptionsBox.IsEnabled = true;
            });
        }
    }
}
