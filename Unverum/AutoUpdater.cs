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
        private sealed record AvailableUpdate(GameBananaItemUpdate Update, string Version, GameBananaItemFile File);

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

        /// <summary>The newer version on GameBanana, or null if Unverum is up to date.</summary>
        private static async Task<AvailableUpdate> FindUpdate()
        {
            // Get Version Number
            var localVersion = FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location).FileVersion;
            var requestUrl = $"https://api.gamebanana.com/Core/Item/Data?itemtype=Tool&itemid=7162&fields=Updates().bSubmissionHasUpdates()," +
                $"Updates().aGetLatestUpdates(),Files().aFiles()&return_keys=1";
            GameBananaItem response = await Net.GetJsonAsync<GameBananaItem>(requestUrl);
            if (response == null)
            {
                MessageBox.Show("Error whilst checking for Unverum update: No response from GameBanana API");
                return null;
            }
            if (response.HasUpdates != true)
                return null;
            GameBananaItemUpdate[] updates = response.Updates;
            string updateTitle = updates[0].Title;
            Match onlineVersionMatch = Regex.Match(updateTitle, @"(?<version>([0-9]+\.?)+)[^a-zA-Z]");
            string onlineVersion = onlineVersionMatch.Success ? onlineVersionMatch.Value : null;
            if (!UpdateAvailable(onlineVersion, localVersion))
                return null;
            return new AvailableUpdate(updates[0], onlineVersion, response.Files.ElementAt(0).Value);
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
                File.Move($@"{folder}{Global.s}{fileName}", $@"{folder}{Global.s}{version}.7z", true);
            }
            return result.Outcome;
        }
        private static bool UpdateAvailable(string onlineVersion, string localVersion)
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
                    MessageBox.Show($"Couldn't parse {onlineVersion}");
                    return false;
                }
                if (!int.TryParse(localVersionParts[i], out _))
                {
                    MessageBox.Show($"Couldn't parse {localVersion}");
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
