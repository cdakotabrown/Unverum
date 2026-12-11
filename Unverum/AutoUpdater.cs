using System;
using System.Windows;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using Onova;
using Onova.Services;
using System.Diagnostics;
using System.Reflection;
using System.IO;
using Unverum.UI;
using System.Windows.Media.Imaging;

namespace Unverum
{
    public class AutoUpdater
    {
        internal sealed record AvailableUpdate(GameBananaItemUpdate Update, string Version, GameBananaItemFile File);

        /// <summary>
        /// Self-update: check -> changelog prompt -> download -> prepare -> launch the updater.
        /// <see cref="SelfUpdateOutcome.Restarting"/> means the updater is running and Unverum must close.
        /// </summary>
        public static async Task<SelfUpdateOutcome> CheckForUnverumUpdate(CancellationTokenSource cancellationToken)
        {
            try
            {
                var available = await FindUpdate();
                if (available == null)
                    return SelfUpdateOutcome.UpToDate;
                ChangelogBox notification = new ChangelogBox(available.Update, "Unverum", $"A new version of Unverum is available (v{available.Version})!", null);
                notification.ShowDialog();
                if (notification.Result != ChangelogChoice.Accepted)
                    return SelfUpdateOutcome.Declined;
                if (!Version.TryParse(available.Version, out Version version))
                {
                    MessageBox.Show($"Error parsing {available.Version}!\nCancelling update.", "Notification", MessageBoxButton.OK);
                    return SelfUpdateOutcome.Failed;
                }
                var downloaded = await DownloadUnverum(available.File.DownloadUrl, available.File.FileName, available.Version, cancellationToken);
                if (downloaded != DownloadOutcome.Completed)
                    return downloaded == DownloadOutcome.Cancelled ? SelfUpdateOutcome.Cancelled : SelfUpdateOutcome.Failed;
                // Notify that the update is about to happen
                MessageBox.Show($"Finished downloading {available.File.FileName}!\nUnverum will now restart.", "Notification", MessageBoxButton.OK);
                // Updates and restarts Unverum
                UpdateManager updateManager = new UpdateManager(new LocalPackageResolver($"{Global.assemblyLocation}{Global.s}Downloads{Global.s}UnverumUpdate"), new ZipExtractor());
                await updateManager.PrepareUpdateAsync(version);
                updateManager.LaunchUpdater(version);
                return SelfUpdateOutcome.Restarting;
            }
            catch (Exception e)
            {
                Global.logger.WriteLine($"Unable to check for Unverum update ({Net.Describe(e)})", LoggerType.Error);
                return SelfUpdateOutcome.Failed;
            }
        }

        // This fork publishes builds as GitHub releases (see .github/workflows/release.yml).
        // The original Unverum's GameBanana page would replace the fork with upstream, so it isn't used.
        internal const string ReleasesUrl = "https://api.github.com/repos/cdakotabrown/Unverum/releases/latest";

        /// <summary>The newer release on GitHub, or null if Unverum is up to date.</summary>
        private static async Task<AvailableUpdate> FindUpdate()
        {
            var localVersion = FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location).FileVersion;
            GitHubRelease release;
            try
            {
                release = await Net.GetJsonAsync<GitHubRelease>(ReleasesUrl);
            }
            catch (HttpStatusException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // No releases published yet
                return null;
            }
            return ParseRelease(release, localVersion);
        }

        /// <summary>Turns a GitHub release into an update if it's newer than localVersion and has a zip package.</summary>
        internal static AvailableUpdate ParseRelease(GitHubRelease release, string localVersion)
        {
            if (release == null || release.Draft || release.Prerelease || string.IsNullOrEmpty(release.TagName))
                return null;
            var onlineVersion = release.TagName.TrimStart('v', 'V');
            if (!Version.TryParse(onlineVersion, out _) || !UpdateAvailable(onlineVersion, localVersion))
                return null;
            var asset = release.Assets?.FirstOrDefault(x => x.Name != null
                && x.Name.StartsWith("Unverum", StringComparison.OrdinalIgnoreCase)
                && x.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase));
            if (asset == null)
                return null;
            var update = new GameBananaItemUpdate
            {
                Title = release.Name ?? release.TagName,
                Version = "",
                Text = release.Body ?? "",
                Changes = Array.Empty<GameBananaItemUpdateChange>(),
            };
            var file = new GameBananaItemFile { FileName = asset.Name, DownloadUrl = asset.DownloadUrl, Filesize = asset.Size };
            return new AvailableUpdate(update, onlineVersion, file);
        }

        private static async Task<DownloadOutcome> DownloadUnverum(string uri, string fileName, string version, CancellationTokenSource cancellationToken)
        {
            var folder = $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}UnverumUpdate";
            Directory.CreateDirectory(folder);
            var result = await ProgressBox.DownloadAsync(uri, $@"{folder}{Global.s}{fileName}", fileName, "Unverum Update Progress", cancellationToken);
            if (result.Outcome == DownloadOutcome.Failed)
            {
                Global.logger.WriteLine($"Error whilst downloading Unverum update {fileName} ({Net.Describe(result.Error)})", LoggerType.Error);
                return DownloadOutcome.Failed;
            }
            if (result.Outcome == DownloadOutcome.Completed)
            {
                // Rename the file to the version so the update package can be found
                File.Move($@"{folder}{Global.s}{fileName}", $@"{folder}{Global.s}{version}{Path.GetExtension(fileName)}", true);
            }
            return result.Outcome;
        }
        internal static bool UpdateAvailable(string onlineVersion, string localVersion)
        {
            if (onlineVersion is null || localVersion is null)
            {
                return false;
            }
            string[] onlineVersionParts = onlineVersion.Split('.');
            string[] localVersionParts = localVersion.Split('.');
            // Pad the version if one has more parts than another (e.g. 1.2.1 and 1.2)
            if (onlineVersionParts.Length > localVersionParts.Length)
            {
                for (int i = localVersionParts.Length; i < onlineVersionParts.Length; i++)
                {
                    localVersionParts = localVersionParts.Append("0").ToArray();
                }
            }
            else if (localVersionParts.Length > onlineVersionParts.Length)
            {
                for (int i = onlineVersionParts.Length; i < localVersionParts.Length; i++)
                {
                    onlineVersionParts = onlineVersionParts.Append("0").ToArray();
                }
            }
            // Decide whether the online version is new than local
            for (int i = 0; i < onlineVersionParts.Length; i++)
            {
                if (!int.TryParse(onlineVersionParts[i], out _))
                {
                    return false;
                }
                if (!int.TryParse(localVersionParts[i], out _))
                {
                    return false;
                }
                if (int.Parse(onlineVersionParts[i]) > int.Parse(localVersionParts[i]))
                {
                    return true;
                }
                else if (int.Parse(onlineVersionParts[i]) != int.Parse(localVersionParts[i]))
                {
                    return false;
                }
            }
            return false;
        }
    }
}
