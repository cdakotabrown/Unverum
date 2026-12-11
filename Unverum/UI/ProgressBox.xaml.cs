using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.ComponentModel;

namespace Unverum
{
    /// <summary>
    /// Interaction logic for ProgressBox.xaml
    /// </summary>
    public partial class ProgressBox : Window
    {
        private readonly CancellationTokenSource cancellationTokenSource;
        private readonly ProgressLifecycle lifecycle = new();
        private bool closed;

        /// <summary>Running until <see cref="Complete"/> is called or the user closes the window (which cancels the work).</summary>
        public ProgressState State => lifecycle.State;

        public ProgressBox(CancellationTokenSource cancellationTokenSource)
        {
            InitializeComponent();
            this.cancellationTokenSource = cancellationTokenSource;
            Closed += (_, _) => closed = true;
        }

        /// <summary>The work is over, whatever its result: close the window without cancelling anything.</summary>
        public void Complete()
        {
            lifecycle.Complete();
            // The user may already have closed it (which cancelled the work)
            if (!closed)
                Close();
        }

        private readonly TransferRate rate = new();
        public void Report(DownloadProgress progress)
        {
            progressBar.Value = progress.Percentage * 100;
            taskBarItem.ProgressValue = progress.Percentage;
            progressTitle.Text = $"Downloading {progress.FileName}...";
            rate.Add(DateTime.UtcNow, progress.DownloadedBytes);
            progressText.Text = $"{Math.Round(progress.Percentage * 100, 2)}% " +
                $"({StringConverters.FormatSize(progress.DownloadedBytes)} of {StringConverters.FormatSize(progress.TotalBytes)})" +
                rate.Describe(progress.TotalBytes - progress.DownloadedBytes);
        }

        /// <summary>
        /// Download a file while showing a progress box. The box is closed on every path, closing it cancels the download,
        /// and a partial file is removed by <see cref="Net.DownloadFileAsync"/>.
        /// </summary>
        public static async Task<DownloadResult> DownloadAsync(string url, string destinationPath, string fileName, string title,
            CancellationTokenSource cancellationToken)
        {
            // Never mix an old copy into the new one
            if (File.Exists(destinationPath))
            {
                try
                {
                    File.Delete(destinationPath);
                }
                catch (Exception e)
                {
                    return DownloadResult.Failed(new IOException($"couldn't delete the already existing {destinationPath} ({e.Message})", e));
                }
            }
            var progressBox = new ProgressBox(cancellationToken);
            progressBox.Title = title;
            progressBox.progressBar.Value = 0;
            progressBox.progressText.Text = $"Downloading {fileName}";
            progressBox.Show();
            progressBox.Activate();
            try
            {
                await Net.DownloadFileAsync(url, destinationPath, fileName, new Progress<DownloadProgress>(progressBox.Report), cancellationToken.Token);
                return DownloadResult.Completed;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return DownloadResult.Cancelled;
            }
            catch (Exception e)
            {
                return DownloadResult.Failed(e);
            }
            finally
            {
                progressBox.Complete();
            }
        }

        private void ProgressBar_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {

        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            if (lifecycle.Close())
                cancellationTokenSource.Cancel();
        }
    }
}
