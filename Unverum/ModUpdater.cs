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
        // GameBanana's Multi endpoint gets slow (and returns 504s) when asked for many
        // records at once with heavy fields like _aFiles, so keep batches small.
        private const int BatchSize = 20;
        private const int MaxConcurrentRequests = 3;
        private const string MultiProperties = "_idRow,_sName,_aSubmitter,_aCategory,_aSuperCategory,_sProfileUrl,_sDescription,_bHasUpdates," +
            "_aLatestUpdates,_aFiles,_aPreviewMedia,_aAlternateFileSources,_tsDateUpdated";

        private record ModRef(string Folder, Metadata Metadata, string Type, int Id);

        public async static void CheckForUpdates(string path, MainWindow main)
        {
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
                var tally = new UpdateTally();
                foreach (var mod in mods)
                {
                    if (!results.TryGetValue((mod.Type, mod.Id), out var item))
                    {
                        failed++;
                        continue;
                    }
                    try
                    {
                        // Closing a progress box cancels only that mod's download
                        using var modCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken.Token);
                        tally.Add(await ModUpdate(item, mod.Folder, mod.Metadata, modCancellation));
                    }
                    catch (Exception e)
                    {
                        Global.logger.WriteLine($"Error while updating {Path.GetFileName(mod.Folder)} ({e.Message})", LoggerType.Error);
                    }
                }
                if (failed > 0)
                    Global.logger.WriteLine($"Couldn't check {failed} of {mods.Count} mods for updates (see errors above).", LoggerType.Warning);
                Global.logger.WriteLine(tally.Summary, LoggerType.Info);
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
        private static void SaveMetadata(string mod, Metadata metadata)
        {
            string metadataString = JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText($@"{mod}{Global.s}mod.json", metadataString);
        }
        /// <summary>
        /// Check one mod against its GameBanana data and, if there is a newer update, offer it:
        /// changelog prompt -> file choice -> (alternate sources) -> download -> extract.
        /// </summary>
        private static async Task<ModUpdateOutcome> ModUpdate(GameBananaAPIV4 item, string mod, Metadata metadata, CancellationTokenSource cancellationToken)
        {
            var name = Path.GetFileName(mod);
            var hasUpdates = item.HasUpdates == true && item.Updates != null && item.Updates.Length > 0;
            // If lastupdate doesn't exist, add one so future updates can be detected
            if (metadata.lastupdate == null)
            {
                metadata.lastupdate = hasUpdates ? item.Updates[0].DateAdded : new DateTime(1970, 1, 1);
                SaveMetadata(mod, metadata);
                return ModUpdateOutcome.NoUpdate;
            }
            if (!hasUpdates)
                return ModUpdateOutcome.NoUpdate;
            var update = item.Updates[0];
            // Compares dates of last update to current
            if (DateTime.Compare((DateTime)metadata.lastupdate, update.DateAdded) >= 0)
                return ModUpdateOutcome.NoUpdate;

            // Display the changelog and confirm they want to update
            Global.logger.WriteLine($"An update is available for {name}!", LoggerType.Info);
            ChangelogBox changelogBox = new ChangelogBox(update, name, $"A new update is available for {name}", item.Image, true);
            changelogBox.Activate();
            changelogBox.ShowDialog();
            switch (changelogBox.Result)
            {
                case ChangelogChoice.Skipped:
                    if (File.Exists($@"{mod}{Global.s}mod.json"))
                    {
                        Global.logger.WriteLine($"Skipped update for {name}...", LoggerType.Info);
                        metadata.lastupdate = update.DateAdded;
                        SaveMetadata(mod, metadata);
                    }
                    return ModUpdateOutcome.Skipped;
                case ChangelogChoice.Declined:
                    Global.logger.WriteLine($"Declined update for {name}...", LoggerType.Info);
                    return ModUpdateOutcome.Declined;
            }

            // Choose the file to download
            var files = item.Files ?? new List<GameBananaItemFile>();
            var selection = FileSelection.Automatic(files);
            if (selection == null)
            {
                // An update replaces the mod's files with a single archive, so "download all" isn't offered
                UpdateFileBox fileBox = new UpdateFileBox(files, name, allowDownloadAll: false);
                fileBox.Activate();
                fileBox.ShowDialog();
                selection = fileBox.Result;
            }
            else if (files.Count == 0)
                Global.logger.WriteLine($"An update is available for {name} but no downloadable files are available directly from GameBanana.", LoggerType.Info);
            var file = selection.Kind == FileSelectionKind.Single ? selection.Resolve(files).FirstOrDefault() : null;
            if (file != null && File.Exists($@"{mod}{Global.s}mod.json"))
            {
                metadata.filedescription = file.Description;
                SaveMetadata(mod, metadata);
            }

            if (item.AlternateFileSources != null)
            {
                var choice = MessageBox.Show($"Alternate file sources were found for {name}! Would you like to manually update?", "Unverum", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (choice == MessageBoxResult.Yes)
                {
                    new AltLinkWindow(item.AlternateFileSources, name, Global.config.CurrentGame, metadata.homepage.AbsoluteUri, true).ShowDialog();
                    return ModUpdateOutcome.ManualUpdate;
                }
            }
            if (file == null)
            {
                Global.logger.WriteLine($"Cancelled update for {name}", LoggerType.Info);
                return ModUpdateOutcome.Cancelled;
            }

            // Download and install the update
            Directory.CreateDirectory($@"{Global.assemblyLocation}{Global.s}Downloads");
            var result = await ProgressBox.DownloadAsync(file.DownloadUrl, $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{file.FileName}", file.FileName,
                "Download Progress", cancellationToken);
            switch (result.Outcome)
            {
                case DownloadOutcome.Cancelled:
                    return ModUpdateOutcome.Cancelled;
                case DownloadOutcome.Failed:
                    Global.logger.WriteLine($"Error whilst downloading {file.FileName} ({Net.Describe(result.Error)}), {name} was left unchanged", LoggerType.Error);
                    return ModUpdateOutcome.Failed;
            }
            return await ExtractFile(file.FileName, mod, item) ? ModUpdateOutcome.Updated : ModUpdateOutcome.Failed;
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
        /// <summary>Replace the mod's files with the downloaded archive's. Returns whether the mod was updated.</summary>
        private static async Task<bool> ExtractFile(string fileName, string output, GameBananaAPIV4 item)
        {
            return await Task.Run(() =>
            {
                string _ArchiveSource = $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName}";
                // Extract somewhere temporary first so a corrupt archive can't wipe the installed mod
                string staging = $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}staging-{Guid.NewGuid():N}";
                try
                {
                    if (!File.Exists(_ArchiveSource))
                        return false;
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
                    return true;
                }
                catch (Exception e)
                {
                    Global.logger.WriteLine($"Couldn't extract {fileName}, {Path.GetFileName(output)} was left unchanged. ({e.Message})", LoggerType.Error);
                    return false;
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
