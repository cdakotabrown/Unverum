using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Threading;
using System.Text.Json;
using SharpCompress.Common;
using SharpCompress.Readers;
using Unverum.UI;
using SharpCompress.Archives.SevenZip;
using SharpCompress.Archives;

namespace Unverum
{
    /// <summary>
    /// Installs mods from GameBanana, either picked in the Mod Browser or from a 1-click install link.
    /// Each step returns its result; nothing is carried between steps in fields.
    /// </summary>
    public class ModDownloader
    {
        // Cancelling this stops every download of this downloader; each download also gets its own linked source,
        // cancelled when its progress box is closed, so closing one box only cancels that file.
        private readonly CancellationTokenSource cancellationToken = new();

        /// <summary>The GameBanana item a 1-click link points at, and the file it asks for.</summary>
        private sealed record OneClickTarget(GameBananaAPIV4 Item, GameBananaItemFile File);

        public async void BrowserDownload(string game, GameBananaRecord record)
        {
            DownloadWindow downloadWindow = new DownloadWindow(record);
            downloadWindow.ShowDialog();
            if (!downloadWindow.Confirmed)
                return;
            var selection = FileSelection.Automatic(record.AllFiles);
            if (selection == null)
            {
                UpdateFileBox fileBox = new UpdateFileBox(record.AllFiles, record.Title);
                fileBox.Activate();
                fileBox.ShowDialog();
                selection = fileBox.Result;
            }
            // A failed or cancelled file doesn't stop the rest of a "download all"
            foreach (var file in selection.Resolve(record.AllFiles))
            {
                if (await DownloadFile(file.DownloadUrl, file.FileName) == DownloadOutcome.Completed)
                    await ExtractFile(file.FileName, game, record.Title, () => CreateMetadata(record, file.Description));
            }
        }

        /// <summary>
        /// 1-click install: parse the link, fetch the mod's info, confirm, download, extract.
        /// If another Unverum was already running this instance only existed for the download, so it exits afterwards.
        /// </summary>
        public async void Download(string line, bool running)
        {
            try
            {
                await OneClickInstall(line);
            }
            finally
            {
                if (running)
                    Environment.Exit(0);
            }
        }

        private async Task<DownloadOutcome> OneClickInstall(string line)
        {
            var request = OneClickRequest.Parse(line);
            if (request == null)
            {
                MessageBox.Show($"Error while parsing {line}: it isn't a valid 1-click install link.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return DownloadOutcome.Failed;
            }
            var target = await GetData(request);
            if (target == null)
                return DownloadOutcome.Failed;
            DownloadWindow downloadWindow = new DownloadWindow(target.Item);
            downloadWindow.ShowDialog();
            if (!downloadWindow.Confirmed)
                return DownloadOutcome.Cancelled;
            var outcome = await DownloadFile(request.ArchiveUrl, target.File.FileName);
            if (outcome == DownloadOutcome.Completed)
                await ExtractFile(target.File.FileName, target.Item.Game.Name.Replace(":", String.Empty), target.Item.Title,
                    () => CreateMetadata(target.Item, target.File.Description));
            return outcome;
        }

        /// <summary>
        /// Installs chosen files of one GameBanana mod into a single new mod folder (Characters tab plan).
        /// The caller has already confirmed. Returns how many files were installed.
        /// </summary>
        public async Task<int> InstallFiles(int modId, System.Collections.Generic.IReadOnlyCollection<int> fileIds)
        {
            GameBananaAPIV4 item;
            try
            {
                item = await Net.GetJsonAsync<GameBananaAPIV4>(new OneClickRequest("", "", "Mod", modId.ToString()).MetadataUrl);
            }
            catch (Exception e)
            {
                MessageBox.Show($"Error while fetching mod info from GameBanana: {Net.Describe(e)}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return 0;
            }
            var wanted = fileIds.Select(id => id.ToString()).ToHashSet();
            var files = (item.Files ?? new()).Where(f => f?.Id != null && wanted.Contains(f.Id) && f.DownloadUrl != null && f.FileName != null).ToList();
            var missing = wanted.Count - files.Count;
            if (missing > 0)
                Global.logger.WriteLine($"{missing} chosen file(s) of {item.Title} are no longer on GameBanana", LoggerType.Warning);
            string destination = null;
            var installed = 0;
            foreach (var file in files)
            {
                if (await DownloadFile(file.DownloadUrl, file.FileName) != DownloadOutcome.Completed)
                    continue;
                var description = string.Join("; ", files.Select(f => f.Description).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct());
                var result = await ExtractFile(file.FileName, item.Game.Name.Replace(":", String.Empty), item.Title,
                    () => CreateMetadata(item, description), destination);
                if (result != null)
                {
                    destination = result;
                    installed++;
                }
            }
            return installed;
        }

        private static async Task<OneClickTarget> GetData(OneClickRequest request)
        {
            try
            {
                var item = await Net.GetJsonAsync<GameBananaAPIV4>(request.MetadataUrl);
                var file = request.FindFile(item.Files);
                if (file == null)
                {
                    MessageBox.Show($"Couldn't find the requested file on {item.Title}'s GameBanana page. It may have been removed.", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
                return new OneClickTarget(item, file);
            }
            catch (Exception e)
            {
                MessageBox.Show($"Error while fetching mod info from GameBanana: {Net.Describe(e)}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }

        private static Metadata CreateMetadata(GameBananaRecord record, string fileDescription) => new Metadata()
        {
            submitter = record.Owner.Name,
            description = record.Description,
            filedescription = fileDescription,
            preview = record.Image,
            homepage = record.Link,
            avi = record.Owner.Avatar,
            upic = record.Owner.Upic,
            cat = record.CategoryName,
            caticon = record.Category.Icon,
            lastupdate = record.DateUpdated
        };

        private static Metadata CreateMetadata(GameBananaAPIV4 record, string fileDescription) => new Metadata()
        {
            submitter = record.Owner.Name,
            description = record.Description,
            filedescription = fileDescription,
            preview = record.Image,
            homepage = record.Link,
            avi = record.Owner.Avatar,
            upic = record.Owner.Upic,
            cat = record.CategoryName,
            caticon = record.Category.Icon,
            lastupdate = record.DateUpdated
        };

        /// <summary>Extract a downloaded archive into a new mod folder, or into <paramref name="into"/> if given.
        /// Returns the folder it extracted into, or null if nothing was extracted.</summary>
        /// <param name="createMetadata">Builds the mod.json written when the archive doesn't include one.</param>
        private static async Task<string> ExtractFile(string fileName, string game, string title, Func<Metadata> createMetadata, string into = null)
        {
            return await Task.Run(() =>
            {
                switch (game)
                {
                    case "Demon Slayer The Hinokami Chronicles":
                        game = "Demon Slayer";
                        break;
                    case "THE IDOLM@STER STARLIT SEASON":
                        game = "IDOLM@STER";
                        break;
                    case "Dragon Ball: Sparking! ZERO":
                        game = "Dragon Ball Sparking! ZERO";
                        break;
                }
                string _ArchiveSource = $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName}";
                string folderName = string.Concat(title.Split(Path.GetInvalidFileNameChars()));
                string ArchiveDestination = into ?? $@"{Global.assemblyLocation}{Global.s}Mods{Global.s}{game}{Global.s}{folderName}";
                // Find a unique destination if it already exists
                var counter = 2;
                while (into == null && Directory.Exists(ArchiveDestination))
                {
                    ArchiveDestination = $@"{Global.assemblyLocation}{Global.s}Mods{Global.s}{game}{Global.s}{folderName} ({counter})";
                    ++counter;
                }
                if (File.Exists(_ArchiveSource))
                {
                    try
                    {
                        // SharpCompress won't create the folder it extracts into
                        Directory.CreateDirectory(ArchiveDestination);
                        var options = new ExtractionOptions() { ExtractFullPath = true, Overwrite = true };
                        if (Path.GetExtension(_ArchiveSource).Equals(".7z", StringComparison.InvariantCultureIgnoreCase))
                        {
                            using (var archive = SevenZipArchive.OpenArchive(_ArchiveSource))
                            {
                                var reader = archive.ExtractAllEntries();
                                while (reader.MoveToNextEntry())
                                    if (!reader.Entry.IsDirectory)
                                        reader.WriteEntryToDirectory(ArchiveDestination, options);
                            }
                        }
                        else
                        {
                            using (Stream stream = File.OpenRead(_ArchiveSource))
                            using (var reader = ReaderFactory.OpenReader(stream))
                            {
                                while (reader.MoveToNextEntry())
                                    if (!reader.Entry.IsDirectory)
                                        reader.WriteEntryToDirectory(ArchiveDestination, options);
                            }
                        }
                        if (!File.Exists($@"{ArchiveDestination}{Global.s}mod.json"))
                        {
                            string metadataString = JsonSerializer.Serialize(createMetadata(), new JsonSerializerOptions { WriteIndented = true });
                            SafeFile.WriteAllTextAtomic($@"{ArchiveDestination}{Global.s}mod.json", metadataString);
                        }
                    }
                    catch (Exception e)
                    {
                        Global.logger.WriteLine($"Couldn't extract {fileName}: {e}", LoggerType.Error);
                        MessageBox.Show($"Couldn't extract {fileName}: {e.Message}", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                // Nothing extracted: don't leave an empty mod folder behind
                if (Directory.Exists(ArchiveDestination) && !Directory.EnumerateFileSystemEntries(ArchiveDestination).Any())
                    Directory.Delete(ArchiveDestination);
                if (!Directory.Exists(ArchiveDestination))
                {
                    MessageBox.Show($"Didn't extract {fileName} due to improper format", "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
                // Only delete if successfully extracted
                File.Delete(_ArchiveSource);
                return ArchiveDestination;
            });
        }

        /// <summary>Download a file into the Downloads folder. A failure is reported to the user here.</summary>
        private async Task<DownloadOutcome> DownloadFile(string uri, string fileName)
        {
            Directory.CreateDirectory($@"{Global.assemblyLocation}{Global.s}Downloads");
            using var fileCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken.Token);
            var result = await ProgressBox.DownloadAsync(uri, $@"{Global.assemblyLocation}{Global.s}Downloads{Global.s}{fileName}", fileName,
                "Download Progress", fileCancellation);
            if (result.Outcome == DownloadOutcome.Failed)
                MessageBox.Show($"Error whilst downloading {fileName}: {Net.Describe(result.Error)}", "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
            return result.Outcome;
        }
    }
}
