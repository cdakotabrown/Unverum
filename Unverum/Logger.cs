using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows;

namespace Unverum
{
    public enum LoggerType
    {
        Info,
        Warning,
        Error
    }
    public class Logger
    {
        RichTextBox outputWindow;
        private readonly LogFile file;
        /// <summary>Raised for every line written; lets tests (and anything headless) observe the log.</summary>
        public event Action<string, LoggerType> LineWritten;
        /// <summary>Path of this session's log file, or null if there isn't one.</summary>
        public string FilePath => file?.Path;
        /// <param name="textBox">The UI log box, or null to log without a window (tests).</param>
        /// <param name="logFolder">Folder for per-session log files (oldest beyond <see cref="LogFile.Keep"/> are deleted), or null for none.</param>
        public Logger(RichTextBox textBox, string logFolder = null)
        {
            outputWindow = textBox;
            if (logFolder != null)
                file = LogFile.TryOpen(logFolder);
        }

        public void WriteLine(string text, LoggerType type)
        {
            string color = "#F2F2F2";
            string header = "";
            switch (type)
            {
                case LoggerType.Info:
                    color = "#52FF00";
                    header = "INFO";
                    break;
                case LoggerType.Warning:
                    color = "#FFFF00";
                    header = "WARNING";
                    break;
                case LoggerType.Error:
                    color = "#FFB0B0";
                    header = "ERROR";
                    break;
            }
            var line = $"[{DateTime.Now}] [{header}] {text}";
            LineWritten?.Invoke(text, type);
            file?.Write(line);
            if (outputWindow == null || Application.Current == null)
                return;
            var dispatcher = Application.Current.Dispatcher;
            if (dispatcher.CheckAccess())
                outputWindow.AppendText(line + "\n", color);
            else
                // Don't make background work (downloads, update checks) wait for the UI to draw; order is kept
                dispatcher.BeginInvoke(() => outputWindow.AppendText(line + "\n", color));
        }
    }

    /// <summary>One log file per session (Logs\Unverum-yyyy-MM-dd_HH-mm-ss.log), flushed every line so a crash loses nothing.</summary>
    public sealed class LogFile
    {
        public const int Keep = 10;
        private readonly StreamWriter writer;
        private readonly object gate = new();
        public string Path { get; }

        private LogFile(string path, StreamWriter writer)
        {
            Path = path;
            this.writer = writer;
        }

        public static LogFile TryOpen(string folder)
        {
            try
            {
                Directory.CreateDirectory(folder);
                foreach (var old in new DirectoryInfo(folder).GetFiles("Unverum-*.log")
                    .OrderByDescending(f => f.LastWriteTimeUtc).Skip(Keep - 1))
                {
                    try { old.Delete(); } catch (IOException) { } // e.g. still open in another instance
                }
                var name = $"Unverum-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}";
                var path = System.IO.Path.Combine(folder, name + ".log");
                if (File.Exists(path))
                    path = System.IO.Path.Combine(folder, $"{name}-{Environment.ProcessId}.log");
                var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                return new LogFile(path, new StreamWriter(stream) { AutoFlush = true });
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                return null; // logging to the window still works
            }
        }

        public void Write(string line)
        {
            lock (gate)
            {
                try
                {
                    writer.WriteLine(line);
                }
                catch (Exception e) when (e is IOException || e is ObjectDisposedException)
                {
                }
            }
        }
    }

    // RichTextBox extension to append color
    public static class RichTextBoxExtensions
    {
        public static void AppendText(this RichTextBox box, string text, string color)
        {
            BrushConverter bc = new BrushConverter();
            TextRange tr = new TextRange(box.Document.ContentEnd, box.Document.ContentEnd);
            tr.Text = text;
            try
            {
                tr.ApplyPropertyValue(TextElement.ForegroundProperty,
                    bc.ConvertFromString(color));
            }
            catch (FormatException) { }
        }
    }
}
