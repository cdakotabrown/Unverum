using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Unverum
{
    /// <summary>How a single file download ended.</summary>
    public enum DownloadOutcome
    {
        Completed,
        Cancelled,
        Failed
    }

    /// <summary>The outcome of a download, with the error when it failed.</summary>
    public sealed record DownloadResult(DownloadOutcome Outcome, Exception Error = null)
    {
        public static readonly DownloadResult Completed = new(DownloadOutcome.Completed);
        public static readonly DownloadResult Cancelled = new(DownloadOutcome.Cancelled);
        public static DownloadResult Failed(Exception error) => new(DownloadOutcome.Failed, error);
    }

    /// <summary>Lifecycle of a progress window: closing it only cancels the work while it is still running.</summary>
    public enum ProgressState
    {
        Running,
        Completed,
        Cancelled
    }

    /// <summary>
    /// The state rules behind <see cref="ProgressBox"/>, kept free of WPF so they can be tested.
    /// </summary>
    public sealed class ProgressLifecycle
    {
        public ProgressState State { get; private set; } = ProgressState.Running;

        /// <summary>The work is over (finished, failed or cancelled elsewhere): closing must no longer cancel it.</summary>
        public void Complete()
        {
            if (State == ProgressState.Running)
                State = ProgressState.Completed;
        }

        /// <summary>The window is closing. Returns true if that should cancel the work, i.e. the user closed it mid-way.</summary>
        public bool Close()
        {
            if (State != ProgressState.Running)
                return false;
            State = ProgressState.Cancelled;
            return true;
        }
    }

    /// <summary>The user's answer to a changelog prompt.</summary>
    public enum ChangelogChoice
    {
        Declined,
        Accepted,
        Skipped
    }

    public enum FileSelectionKind
    {
        None,
        Single,
        All
    }

    /// <summary>Which of a mod's files the user picked (none if the picker was cancelled).</summary>
    public sealed record FileSelection(FileSelectionKind Kind, GameBananaItemFile File = null)
    {
        public static readonly FileSelection None = new(FileSelectionKind.None);
        public static readonly FileSelection All = new(FileSelectionKind.All);
        public static FileSelection Single(GameBananaItemFile file) => new(FileSelectionKind.Single, file);

        /// <summary>
        /// The selection that needs no prompt: nothing for no files, the file itself for one file.
        /// Returns null when there are several files and the user has to choose.
        /// </summary>
        public static FileSelection Automatic(IReadOnlyList<GameBananaItemFile> files)
        {
            if (files == null || files.Count == 0)
                return None;
            if (files.Count == 1)
                return Single(files[0]);
            return null;
        }

        /// <summary>The files to download for this selection, skipping any without a url or name.</summary>
        public IReadOnlyList<GameBananaItemFile> Resolve(IReadOnlyList<GameBananaItemFile> files)
        {
            IEnumerable<GameBananaItemFile> chosen = Kind switch
            {
                FileSelectionKind.Single => new[] { File },
                FileSelectionKind.All => files ?? (IEnumerable<GameBananaItemFile>)Array.Empty<GameBananaItemFile>(),
                _ => Array.Empty<GameBananaItemFile>()
            };
            return chosen.Where(f => f != null && f.DownloadUrl != null && f.FileName != null).ToList();
        }
    }

    /// <summary>
    /// A parsed 1-click install link: unverum:&lt;archive url&gt;,&lt;item type&gt;,&lt;item id&gt;
    /// e.g. unverum:https://gamebanana.com/mmdl/123456,Mod,98765
    /// </summary>
    public sealed record OneClickRequest(string ArchiveUrl, string FileId, string ModType, string ModId)
    {
        public const string Scheme = "unverum:";

        public string MetadataUrl => $"https://gamebanana.com/apiv6/{ModType}/{ModId}?_csvProperties=_sName,_aGame,_sProfileUrl,_aPreviewMedia," +
            "_sDescription,_aSubmitter,_aCategory,_aSuperCategory,_aFiles,_tsDateUpdated,_aAlternateFileSources,_bHasUpdates,_aLatestUpdates";

        /// <summary>Parse a 1-click link, or return null if it is malformed.</summary>
        public static OneClickRequest Parse(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return null;
            line = line.Trim();
            if (line.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
                line = line.Substring(Scheme.Length);
            var parts = line.Split(',').Select(x => x.Trim()).ToArray();
            if (parts.Length < 3)
                return null;
            var archiveUrl = parts[0];
            // Browsers sometimes append a slash to the last argument of a protocol link
            var modType = parts[1];
            var modId = parts[2].TrimEnd('/');
            if (!Uri.TryCreate(archiveUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return null;
            // The file id is the trailing number of the archive url, used to find the file in the mod's file list
            var fileId = Regex.Match(archiveUrl.TrimEnd('/'), @"\d+$").Value;
            if (fileId.Length == 0 || !Regex.IsMatch(modType, @"^[A-Za-z]+$") || !Regex.IsMatch(modId, @"^\d+$"))
                return null;
            return new OneClickRequest(archiveUrl, fileId, modType, modId);
        }

        /// <summary>The requested file among the mod's files, or null if it is no longer listed.</summary>
        public GameBananaItemFile FindFile(IEnumerable<GameBananaItemFile> files) =>
            files?.FirstOrDefault(x => x?.Id == FileId);
    }

    /// <summary>What happened to one mod during an update check.</summary>
    public enum ModUpdateOutcome
    {
        /// <summary>The mod is up to date (or had no update history yet).</summary>
        NoUpdate,
        Updated,
        /// <summary>The user skipped this update; it won't be offered again.</summary>
        Skipped,
        /// <summary>The user said no; it will be offered again next time.</summary>
        Declined,
        /// <summary>The user chose to update by hand from an alternate file source.</summary>
        ManualUpdate,
        /// <summary>No file was chosen or the download was cancelled.</summary>
        Cancelled,
        Failed
    }

    /// <summary>Counts the outcomes of an update check.</summary>
    public sealed class UpdateTally
    {
        private readonly Dictionary<ModUpdateOutcome, int> counts = new();

        public void Add(ModUpdateOutcome outcome) => counts[outcome] = Count(outcome) + 1;

        public int Count(ModUpdateOutcome outcome) => counts.GetValueOrDefault(outcome);

        /// <summary>Mods for which a newer version was found, whatever the user then did with it.</summary>
        public int UpdatesFound => counts.Where(x => x.Key != ModUpdateOutcome.NoUpdate).Sum(x => x.Value);

        public string Summary => UpdatesFound == 0 ? "No updates available." : "Done checking for updates!";
    }

    /// <summary>How the startup self-update check ended.</summary>
    public enum SelfUpdateOutcome
    {
        UpToDate,
        Declined,
        Cancelled,
        Failed,
        /// <summary>The updater was launched: Unverum must close so it can be replaced.</summary>
        Restarting
    }

    /// <summary>What Unverum was asked to do by its command line.</summary>
    public sealed record StartupArgs(string OneClickLine, bool CheckForSelfUpdate)
    {
        public static StartupArgs Parse(string[] args)
        {
            args ??= Array.Empty<string>();
            var oneClick = args.Length > 1 && args[0] == "-download" ? args[1] : null;
            // Only check for updates when launched normally, not by a 1-click install button
            return new StartupArgs(oneClick, args.Length == 0);
        }
    }
}
