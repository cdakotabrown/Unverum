using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.IO;
using System.Text.Json;
using System.Net.Http;
using System.Threading;
using Unverum.UI;
using System.Reflection;
using System.Windows;
using SharpCompress.Common;
using SharpCompress.Readers;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives;

namespace Unverum
{
    public static class ModUpdater
    {
        private static ProgressBox progressBox;
        private static int updateCounter;
        // GameBanana's Multi endpoint gets slow (and returns 504s) when asked for many
        // records at once with heavy fields like _aFiles, so keep batches small.
        private const int BatchSize = 20;
        private const int MaxConcurrentRequests = 3;
        private const string MultiProperties = "_idRow,_sName,_aSubmitter,_aCategory,_aSuperCategory,_sProfileUrl,_sDescription,_bHasUpdates," +
            "_aLatestUpdates,_aFiles,_aPreviewMedia,_aAlternateFileSources,_tsDateUpdated";

        private record ModRef(string Folder, Metadata Metadata, string Type, int Id);

        public async static void CheckForUpdates(string path, MainWindow main)
        {
            updateCounter = 0;
            try
            {
                if (!Directory.Exists(path))
                    return;
                var cancellationToken = new CancellationTokenSource();
                var mods = new List<ModRef>();
                foreach (var mod in Directory.GetDirectories(path))
                {
                    if (!File.Exists($"{mod}{Global.s}mod.json"))
                        continue;
                    Metadata metadata;
                    try
                    {
                        metadata = JsonSerializer.Deserialize<Metadata>(File.ReadAllText($"{mod}{Global.s}mod.json"));
                    }
                    catch (Exception e)
                    {
                        Global.logger.WriteLine($"Error occurred while getting metadata for {mod} ({e.Message})", LoggerType.Error);
                        continue;
                    }
                    var url = metadata?.homepage != null ? CreateUri(metadata.homepage.ToString()) : null;
                    if (url == null)
                        continue;
                    var type = char.ToUpper(url.Segments[1][0]) + url.Segments[1].Substring(1, url.Segments[1].Length - 3);
                    if (!int.TryParse(url.Segments[2].TrimEnd('/'), out var id) || id <= 0)
                    {
                        Global.logger.WriteLine($"Skipping {Path.GetFileName(mod)}, its homepage isn't a valid GameBanana link ({metadata.homepage})", LoggerType.Warning);
                        continue;
                    }
                    mods.Add(new ModRef(mod, metadata, type, id));
                }
                if (mods.Count == 0)
                {
                    Global.logger.WriteLine("No updates available.", LoggerType.Info);
                    return;
                }

                Global.logger.WriteLine($"Checking {mods.Count} mods for updates...", LoggerType.Info);
                var results = await FetchItems(mods, cancellationToken.Token);

                var failed = 0;
                foreach (var mod in mods)
                {
                    if (!results.TryGetValue((mod.Type, mod.Id), out var item))
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        await ModUpdate(item, mod.Folder, mod.Metadata, new Progress<DownloadProgress>(ReportUpdateProgress),
                            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken.Token));
                    }
                    catch (Exception e)
                    {
                        Global.logger.WriteLine($"Error while updating {Path.GetFileName(mod.Folder)} ({e.Message})", LoggerType.Error);
                    }
                }
                if (failed > 0)
                    Global.logger.WriteLine($"Couldn't check {failed} of {mods.Count} mods for updates (see errors above).", LoggerType.Warning);
                if (updateCounter == 0)
                    Global.logger.WriteLine("No updates available.", LoggerType.Info);
                else
                    Global.logger.WriteLine("Done checking for updates!", LoggerType.Info);
            }
            catch (Exception e)
            {
                Global.logger.WriteLine($"Update check failed: {Net.Describe(e)}", LoggerType.Error);
            }
            finally
            {
                EnableUI(main);
            }
        }

        private static void EnableUI(MainWindow main)
        {
            main.GameBox.IsEnabled = true;
            main.ModGrid.IsEnabled = true;
            main.ConfigButton.IsEnabled = true;
            main.LaunchButton.IsEnabled = true;
            main.OpenModsButton.IsEnabled = true;
            main.UpdateButton.IsEnabled = true;
            main.EditLoadoutsButton.IsEnabled = true;
            main.LoadoutsBox.IsEnabled = true;
            main.ModGridSearchButton.IsEnabled = true;
            if (!Global.config.CurrentGame.Equals("Dragon Ball FighterZ", StringComparison.InvariantCultureIgnoreCase))
                main.LauncherOptionsBox.IsEnabled = true;
            main.Activate();
        }

        /// <summary>
        /// Fetch GameBanana data for every mod in small batches, a few at a time.
        /// Results are keyed by (type, id), so a missing record can't shift data onto the wrong mod.
        /// </summary>
        private static async Task<Dictionary<(string, int), GameBananaAPIV4>> FetchItems(List<ModRef> mods, CancellationToken cancellationToken)
        {
            var results = new Dictionary<(string, int), GameBananaAPIV4>();
            var names = mods.GroupBy(x => (x.Type, x.Id)).ToDictionary(g => g.Key, g => Path.GetFileName(g.First().Folder));
            var batches = mods.GroupBy(x => x.Type)
                .SelectMany(g => g.Select(x => x.Id).Distinct().Chunk(BatchSize).Select(ids => (Type: g.Key, Ids: ids.ToList())))
                .ToList();
            using var gate = new SemaphoreSlim(MaxConcurrentRequests);
            var tasks = batches.Select(async batch =>
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    return await FetchBatch(batch.Type, batch.Ids, names, cancellationToken);
                }
                finally
                {
                    gate.Release();
                }
            });
            foreach (var batchResult in await Task.WhenAll(tasks))
                foreach (var item in batchResult)
                    results[item.Key] = item.Value;
            return results;
        }

        internal static async Task<Dictionary<(string, int), GameBananaAPIV4>> FetchBatch(string type, List<int> ids,
            Dictionary<(string, int), string> names, CancellationToken cancellationToken)
        {
            var results = new Dictionary<(string, int), GameBananaAPIV4>();
            if (ids.Count == 0)
                return results;
            var url = $"https://gamebanana.com/apiv6/{type}/Multi?_csvProperties={MultiProperties}&_csvRowIds={string.Join(",", ids)}";
            try
            {
                var items = await Net.GetJsonAsync<List<GameBananaAPIV4>>(url, cancellationToken, TimeSpan.FromSeconds(45));
                foreach (var item in items ?? new())
                    if (item?.Id != null)
                        results[(type, item.Id.Value)] = item;
                return results;
            }
            catch (HttpStatusException e) when (e.StatusCode == System.Net.HttpStatusCode.BadRequest
                && TryGetMissingRecord(e.Body, type, out var missing) && ids.Contains(missing))
            {
                // One deleted/private mod makes GameBanana reject the whole batch; drop it and retry the rest
                Global.logger.WriteLine($"{names.GetValueOrDefault((type, missing), $"{type} {missing}")} is no longer available on GameBanana, " +
                    "skipping its update check.", LoggerType.Warning);
                return await FetchBatch(type, ids.Where(x => x != missing).ToList(), names, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException && ids.Count > 1)
            {
                // Still failing after retries: split the batch so one bad request doesn't sink every mod in it
                var half = ids.Count / 2;
                var first = await FetchBatch(type, ids.Take(half).ToList(), names, cancellationToken);
                var second = await FetchBatch(type, ids.Skip(half).ToList(), names, cancellationToken);
                foreach (var item in second)
                    first[item.Key] = item.Value;
                return first;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Global.logger.WriteLine($"Couldn't check {names.GetValueOrDefault((type, ids[0]), $"{type} {ids[0]}")} for updates: {Net.Describe(e)}", LoggerType.Error);
                return results;
            }
        }

        // GameBanana error body: {"_aErrorData":{"_csvRowIds":{"_sErrorCode":"NO_SUCH_RECORD","_sErrorMessage":"Record Mod.123 doesn't exist"}}}
        internal static bool TryGetMissingRecord(string body, string type, out int id)
        {
            id = 0;
            if (string.IsNullOrEmpty(body) || !body.Contains("NO_SUCH_RECORD"))
                return false;
            var match = System.Text.RegularExpressions.Regex.Match(body, $@"{type}\.(\d+)");
            return match.Success && int.TryParse(match.Groups[1].Value, out id);
        }
        private static void ReportUpdateProgress(DownloadProgress progress)
        {
            if (progress.Percentage == 1)
            {
                progressBox.finished = true;
            }
            progressBox.progressBar.Value = progress.Percentage * 100;
            progressBox.taskBarItem.ProgressValue = progress.Percentage;
            progressBox.progressTitle.Text = $"Downloading {progress.FileName}...";
            progressBox.progressText.Text = $"{Math.Round(progress.Percentage * 100, 2)}% " +
                $"({StringConverters.FormatSize(progress.DownloadedBytes)} of {StringConverters.FormatSize(progress.TotalBytes)})";
        }
        private static async Task ModUpdate(GameBananaAPIV4 item, string mod, Metadata metadata, Progress<DownloadProgress> progress, CancellationTokenSource cancellationToken)
        {
            // If lastupdate doesn't exist, add one
            var hasUpdates = item.HasUpdates == true && item.Updates != null && item.Updates.Length > 0;
            if (metadata.lastupdate == null)
            {
                if (hasUpdates)
                    metadata.lastupdate = item.Updates[0].DateAdded;
                else
                    metadata.lastupdate = new DateTime(1970, 1, 1);
                string metadataString = JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText($@"{mod}{Global.s}mod.json", metadataString);
                return;
            }
            if (hasUpdates)
            {
                var update = item.Updates[0];
                // Compares dates of last update to current
                if (DateTime.Compare((DateTime)metadata.lastupdate, update.DateAdded) < 0)
                {
                    ++updateCounter;
                    // Display the changelog and confirm they want to update
                    Global.logger.WriteLine($"An update is available for {Path.GetFileName(mod)}!", LoggerType.Info);
                    ChangelogBox changelogBox = new ChangelogBox(update, Path.GetFileName(mod), $"A new update is available for {Path.GetFileName(mod)}", item.Image, true);
                    changelogBox.Activate();
                    changelogBox.ShowDialog();
                    if (changelogBox.Skip)
                    {
                        if (File.Exists($@"{mod}{Global.s}mod.json"))
                        {
                            Global.logger.WriteLine($"Skipped update for {Path.GetFileName(mod)}...", LoggerType.Info);
                            metadata.lastupdate = update.DateAdded;
                            string metadataString = JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true });
                            File.WriteAllText($@"{mod}{Global.s}mod.json", metadataString);
                        }
                        return;
                    }
                    if (!changelogBox.YesNo)
                    {
                        Global.logger.WriteLine($"Declined update for {Path.GetFileName(mod)}...", LoggerType.Info);
                        return;
                    }
                    // Download the update
                    var files = item.Files ?? new List<GameBananaItemFile>();
                    string downloadUrl = null, fileName = null;

                    if (files.Count > 1)
                    {
                        UpdateFileBox fileBox = new UpdateFileBox(files.ToList(), Path.GetFileName(mod));
                        fileBox.Activate();
                        fileBox.ShowDialog();
                        downloadUrl = fileBox.chosenFileUrl;
                        fileName = fileBox.chosenFileName;
                        if (File.Exists($@"{mod}{Global.s}mod.json"))
                        {
                            metadata.filedescription = fileBox.chosenFileDescription;
                            string metadataString = JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true });
                            File.WriteAllText($@"{mod}{Global.s}mod.json", metadataString);
                        }
                    }
                    else if (files.Count == 1)
                    {
                        downloadUrl = files.ElementAt(0).DownloadUrl;
                        fileName = files.ElementAt(0).FileName;
                        if (File.Exists($@"{mod}{Global.s}mod.json"))
                        {
                            metadata.filedescription = files.ElementAt(0).Description;
                            string metadataString = JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true });
                            File.WriteAllText($@"{mod}{Global.s}mod.json", metadataString);
                        }
                    }
                    else
                    {
                        Global.logger.WriteLine($"An update is available for {Path.GetFileName(mod)} but no downloadable files are available directly from GameBanana.", LoggerType.Info);
                    }
                    if (item.AlternateFileSources != null)
                    {
                        var choice = MessageBox.Show($"Alternate file sources were found for {Path.GetFileName(mod)}! Would you like to manually update?", "Unverum", MessageBoxButton.YesNo, MessageBoxImage.Question);
                        if (choice == MessageBoxResult.Yes)
                        {
                            new AltLinkWindow(item.AlternateFileSources, Path.GetFileName(mod), Global.config.CurrentGame, metadata.homepage.AbsoluteUri, true).ShowDialog();
                            return;
                        }
                    }
                    if (downloadUrl != null && fileName != null)
                    {
                        await DownloadFile(downloadUrl, fileName, mod, item, progress, cancellationToken);
                    }
                    else
                    {
                        Global.logger.WriteLine($"Cancelled update for {Path.GetFileName(mod)}", LoggerType.Info);
                    }
                }
            }
        }
        private static async Task DownloadFile(string uri, string fileName, string mod, GameBananaAPIV4 item, Progress<DownloadProgress> progress, CancellationTokenSource cancellationToken)
        {
            try
            {
                // Create the downloads folder if necessary
                Directory.CreateDirectory($@"{Global.assemblyLocation}{Global.s}Downloads");
                // Download the file if it doesn't already exist
                if (File.Exists($@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName}"))
                {
                    try
                    {
                        File.Delete($@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName}");
                    }
                    catch (Exception e)
                    {
                        Global.logger.WriteLine($"Couldn't delete the already existing {Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName} ({e.Message})",
                            LoggerType.Error);
                        return;
                    }
                }
                progressBox = new ProgressBox(cancellationToken);
                progressBox.progressBar.Value = 0;
                progressBox.finished = false;
                progressBox.Title = $"Download Progress";
                progressBox.Show();
                progressBox.Activate();
                // Write and download the file
                await Net.DownloadFileAsync(uri, $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName}", fileName, progress, cancellationToken.Token);
                progressBox.Close();
                await ExtractFile(fileName, mod, item);
            }
            catch (OperationCanceledException)
            {
                // Remove the file is it will be a partially downloaded one and close up
                File.Delete($@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName}");
                if (progressBox != null)
                {
                    progressBox.finished = true;
                    progressBox.Close();
                }
                return;
            }
            catch (Exception e)
            {
                if (progressBox != null)
                {
                    progressBox.finished = true;
                    progressBox.Close();
                }
                Global.logger.WriteLine($"Error whilst downloading {fileName} ({Net.Describe(e)}), {Path.GetFileName(mod)} was left unchanged", LoggerType.Error);
            }
        }

        private static void ClearDirectory(string path)
        {
            DirectoryInfo dir = new DirectoryInfo(path);

            foreach (FileInfo fi in dir.GetFiles())
            {
                if (fi.Name != "mod.json")
                    fi.Delete();
            }

            foreach (DirectoryInfo di in dir.GetDirectories())
            {
                ClearDirectory(di.FullName);
                di.Delete();
            }
        }
        private static async Task ExtractFile(string fileName, string output, GameBananaAPIV4 item)
        {
            await Task.Run(() =>
            {
                string _ArchiveSource = $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName}";
                // Extract somewhere temporary first so a corrupt archive can't wipe the installed mod
                string staging = $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}staging-{Guid.NewGuid():N}";
                try
                {
                    if (!File.Exists(_ArchiveSource))
                        return;
                    Directory.CreateDirectory(staging);
                    var options = new ExtractionOptions() { ExtractFullPath = true, Overwrite = true };
                    if (Path.GetExtension(_ArchiveSource).Equals(".7z", StringComparison.InvariantCultureIgnoreCase))
                    {
                        using (var archive = SevenZipArchive.OpenArchive(_ArchiveSource))
                        {
                            var reader = archive.ExtractAllEntries();
                            while (reader.MoveToNextEntry())
                                if (!reader.Entry.IsDirectory)
                                    reader.WriteEntryToDirectory(staging, options);
                        }
                    }
                    else
                    {
                        using (Stream stream = File.OpenRead(_ArchiveSource))
                        using (var reader = ReaderFactory.OpenReader(stream))
                        {
                            while (reader.MoveToNextEntry())
                                if (!reader.Entry.IsDirectory)
                                    reader.WriteEntryToDirectory(staging, options);
                        }
                    }
                    if (!Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).Any())
                        throw new InvalidDataException("the archive was empty");
                    // Extraction succeeded: replace the old files (mod.json is kept)
                    ClearDirectory(output);
                    foreach (var file in Directory.GetFiles(staging, "*", SearchOption.AllDirectories))
                    {
                        var target = Path.Combine(output, Path.GetRelativePath(staging, file));
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        File.Move(file, target, true);
                    }
                    if (File.Exists($@"{output}{Global.s}mod.json"))
                    {
                        var metadata = JsonSerializer.Deserialize<Metadata>(File.ReadAllText($@"{output}{Global.s}mod.json"));
                        metadata.submitter = item.Owner?.Name;
                        metadata.description = item.Description;
                        metadata.preview = item.Image;
                        metadata.homepage = item.Link;
                        metadata.avi = item.Owner?.Avatar;
                        metadata.upic = item.Owner?.Upic;
                        metadata.cat = item.CategoryName;
                        metadata.caticon = item.Category?.Icon;
                        metadata.lastupdate = item.DateUpdated;
                        string metadataString = JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true });
                        File.WriteAllText($@"{output}{Global.s}mod.json", metadataString);
                    }
                    Global.logger.WriteLine($"Updated {Path.GetFileName(output)}!", LoggerType.Info);
                }
                catch (Exception e)
                {
                    Global.logger.WriteLine($"Couldn't extract {fileName}, {Path.GetFileName(output)} was left unchanged. ({e.Message})", LoggerType.Error);
                }
                finally
                {
                    try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                    try { File.Delete(_ArchiveSource); } catch { }
                }
            });
        }
        private static Uri CreateUri(string url)
        {
            Uri uri;
            if ((Uri.TryCreate(url, UriKind.Absolute, out uri) || Uri.TryCreate("http://" + url, UriKind.Absolute, out uri)) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                // Use validated URI here
                string host = uri.DnsSafeHost;
                if (uri.Segments.Length != 3)
                    return null;
                switch (host)
                {
                    case "www.gamebanana.com":
                    case "gamebanana.com":
                        return uri;
                }
            }
            return null;
        }
    }
}
