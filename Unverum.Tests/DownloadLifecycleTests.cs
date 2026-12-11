using Unverum;
using Unverum.UI;

namespace Unverum.Tests
{
    public class OneClickRequestTests
    {
        [Fact]
        public void ParsesAValidLink()
        {
            var request = OneClickRequest.Parse("unverum:https://gamebanana.com/mmdl/1234567,Mod,98765");
            Assert.NotNull(request);
            Assert.Equal("https://gamebanana.com/mmdl/1234567", request.ArchiveUrl);
            Assert.Equal("1234567", request.FileId);
            Assert.Equal("Mod", request.ModType);
            Assert.Equal("98765", request.ModId);
            Assert.StartsWith("https://gamebanana.com/apiv6/Mod/98765?_csvProperties=", request.MetadataUrl);
            Assert.Contains("_aFiles", request.MetadataUrl);
        }

        [Theory]
        [InlineData("UNVERUM:https://gamebanana.com/dl/42,Sound,7")]
        [InlineData("https://gamebanana.com/dl/42,Sound,7")]
        [InlineData("  unverum:https://gamebanana.com/dl/42,Sound,7/  ")]
        [InlineData("unverum:https://gamebanana.com/dl/42/,Sound,7")]
        [InlineData("unverum:https://gamebanana.com/dl/42,Sound,7,extra")]
        public void ToleratesSchemeCaseMissingSchemeAndStraySlashes(string line)
        {
            var request = OneClickRequest.Parse(line);
            Assert.NotNull(request);
            Assert.Equal("42", request.FileId);
            Assert.Equal("Sound", request.ModType);
            Assert.Equal("7", request.ModId);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("unverum:")]
        [InlineData("unverum:https://gamebanana.com/mmdl/1234567")]
        [InlineData("unverum:https://gamebanana.com/mmdl/1234567,Mod")]
        [InlineData("unverum:https://gamebanana.com/mmdl/abc,Mod,98765")]
        [InlineData("unverum:not a url 123,Mod,98765")]
        [InlineData("unverum:ftp://gamebanana.com/mmdl/1234567,Mod,98765")]
        [InlineData("unverum:https://gamebanana.com/mmdl/1234567,,98765")]
        [InlineData("unverum:https://gamebanana.com/mmdl/1234567,Mod,")]
        [InlineData("unverum:https://gamebanana.com/mmdl/1234567,Mod,98765abc")]
        [InlineData("unverum:https://gamebanana.com/mmdl/1234567,Mod?x=1,98765")]
        [InlineData("unverum:https://gamebanana.com/mmdl/1234567,Mod,98765?_csvProperties=_aSubmitter")]
        public void RejectsMalformedLinks(string line)
        {
            Assert.Null(OneClickRequest.Parse(line));
        }

        [Fact]
        public void FindsTheRequestedFile()
        {
            var request = OneClickRequest.Parse("unverum:https://gamebanana.com/mmdl/2,Mod,1");
            var files = new List<GameBananaItemFile>
            {
                new() { Id = "1", FileName = "a.zip" },
                null,
                new() { Id = "2", FileName = "b.zip" }
            };
            Assert.Equal("b.zip", request.FindFile(files).FileName);
            Assert.Null(request.FindFile(files.Take(2)));
            Assert.Null(request.FindFile(null));
        }
    }

    public class FileSelectionTests
    {
        private static GameBananaItemFile File(string name) => new() { FileName = name, DownloadUrl = $"https://example.com/{name}" };

        [Fact]
        public void AutomaticNeedsNoPromptForZeroOrOneFile()
        {
            Assert.Equal(FileSelection.None, FileSelection.Automatic(null));
            Assert.Equal(FileSelection.None, FileSelection.Automatic(new List<GameBananaItemFile>()));
            var only = File("only.zip");
            var single = FileSelection.Automatic(new List<GameBananaItemFile> { only });
            Assert.Equal(FileSelectionKind.Single, single.Kind);
            Assert.Same(only, single.File);
            Assert.Null(FileSelection.Automatic(new List<GameBananaItemFile> { File("a.zip"), File("b.zip") }));
        }

        [Fact]
        public void ResolveReturnsTheFilesToDownload()
        {
            var a = File("a.zip");
            var b = File("b.zip");
            var broken = new GameBananaItemFile { FileName = "c.zip" };
            var files = new List<GameBananaItemFile> { a, broken, b };
            Assert.Empty(FileSelection.None.Resolve(files));
            Assert.Equal(new[] { b }, FileSelection.Single(b).Resolve(files));
            Assert.Equal(new[] { a, b }, FileSelection.All.Resolve(files));
            Assert.Empty(FileSelection.All.Resolve(null));
            Assert.Empty(FileSelection.Single(broken).Resolve(files));
        }
    }

    public class ProgressLifecycleTests
    {
        [Fact]
        public void StartsRunning()
        {
            Assert.Equal(ProgressState.Running, new ProgressLifecycle().State);
        }

        [Fact]
        public void ClosingWhileRunningCancelsOnce()
        {
            var lifecycle = new ProgressLifecycle();
            Assert.True(lifecycle.Close());
            Assert.Equal(ProgressState.Cancelled, lifecycle.State);
            Assert.False(lifecycle.Close());
            // Completing after the user cancelled doesn't hide the cancellation
            lifecycle.Complete();
            Assert.Equal(ProgressState.Cancelled, lifecycle.State);
        }

        [Fact]
        public void ClosingAfterCompleteDoesNotCancel()
        {
            var lifecycle = new ProgressLifecycle();
            lifecycle.Complete();
            Assert.Equal(ProgressState.Completed, lifecycle.State);
            Assert.False(lifecycle.Close());
            Assert.Equal(ProgressState.Completed, lifecycle.State);
        }
    }

    public class UpdateTallyTests
    {
        [Fact]
        public void NoUpdatesWhenEverythingIsUpToDate()
        {
            var tally = new UpdateTally();
            Assert.Equal(0, tally.UpdatesFound);
            Assert.Equal("No updates available.", tally.Summary);
            tally.Add(ModUpdateOutcome.NoUpdate);
            tally.Add(ModUpdateOutcome.NoUpdate);
            Assert.Equal(2, tally.Count(ModUpdateOutcome.NoUpdate));
            Assert.Equal(0, tally.UpdatesFound);
            Assert.Equal("No updates available.", tally.Summary);
        }

        [Theory]
        [InlineData(ModUpdateOutcome.Updated)]
        [InlineData(ModUpdateOutcome.Skipped)]
        [InlineData(ModUpdateOutcome.Declined)]
        [InlineData(ModUpdateOutcome.ManualUpdate)]
        [InlineData(ModUpdateOutcome.Cancelled)]
        [InlineData(ModUpdateOutcome.Failed)]
        public void AnyOfferedUpdateCountsAsFound(ModUpdateOutcome outcome)
        {
            var tally = new UpdateTally();
            tally.Add(ModUpdateOutcome.NoUpdate);
            tally.Add(outcome);
            tally.Add(outcome);
            Assert.Equal(2, tally.Count(outcome));
            Assert.Equal(2, tally.UpdatesFound);
            Assert.Equal("Done checking for updates!", tally.Summary);
        }
    }

    public class StartupArgsTests
    {
        [Fact]
        public void NormalLaunchChecksForSelfUpdate()
        {
            var args = StartupArgs.Parse(Array.Empty<string>());
            Assert.True(args.CheckForSelfUpdate);
            Assert.Null(args.OneClickLine);
            Assert.True(StartupArgs.Parse(null).CheckForSelfUpdate);
        }

        [Fact]
        public void OneClickLaunchSkipsSelfUpdate()
        {
            var args = StartupArgs.Parse(new[] { "-download", "unverum:https://gamebanana.com/mmdl/1,Mod,2" });
            Assert.False(args.CheckForSelfUpdate);
            Assert.Equal("unverum:https://gamebanana.com/mmdl/1,Mod,2", args.OneClickLine);
        }

        [Theory]
        [InlineData("-download")]
        [InlineData("-other", "x")]
        [InlineData("x")]
        public void OtherArgumentsDoNothing(params string[] raw)
        {
            var args = StartupArgs.Parse(raw);
            Assert.False(args.CheckForSelfUpdate);
            Assert.Null(args.OneClickLine);
        }
    }

    /// <summary>Builds a real 1-click link from a live mod and checks it resolves to the right file. Needs internet.</summary>
    [Trait("Category", "Live")]
    public class OneClickLiveTests
    {
        [Fact]
        public async Task OneClickLinkResolvesToItsFile()
        {
            var url = FeedGenerator.GenerateUrl(1, GameFilter.DBFZ, TypeFilter.Mods, FeedFilter.Recent, new GameBananaCategory { ID = null },
                new GameBananaCategory { ID = null }, 20, false, null, false, false);
            var records = await Net.GetJsonAsync<List<GameBananaRecord>>(url, TestContext.Current.CancellationToken);
            var record = records.First(r => r.AllFiles?.Count > 0);
            var file = record.AllFiles[0];
            var modId = record.Link.Segments[2].TrimEnd('/');

            var request = OneClickRequest.Parse($"unverum:{file.DownloadUrl},Mod,{modId}");
            Assert.NotNull(request);
            var item = await Net.GetJsonAsync<GameBananaAPIV4>(request.MetadataUrl, TestContext.Current.CancellationToken);
            var found = request.FindFile(item.Files);
            Assert.NotNull(found);
            Assert.Equal(file.FileName, found.FileName);
            Assert.False(string.IsNullOrEmpty(item.Game?.Name));
        }
    }
}
