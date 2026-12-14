using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Unverum;

namespace Unverum.Tests
{
    /// <summary>Installing a downloaded archive: files land in a new mod folder alongside a mod.json.</summary>
    [CollectionDefinition("GlobalAssemblyLocation", DisableParallelization = true)]
    public class GlobalAssemblyLocationCollection { }

    [Collection("GlobalAssemblyLocation")]
    public class ModInstallTests
    {
        private static Task<string> Extract(string fileName, string game, string title, Metadata metadata, string into = null)
        {
            var extract = typeof(ModDownloader).GetMethod("ExtractFile", BindingFlags.NonPublic | BindingFlags.Static);
            return (Task<string>)extract.Invoke(null, new object[] { fileName, game, title, (Func<Metadata>)(() => metadata), into });
        }

        private static void Zip(string root, string name, params string[] entries)
        {
            using var zip = ZipFile.Open(Path.Combine(root, "Downloads", name), ZipArchiveMode.Create);
            foreach (var entry in entries)
                using (var w = new StreamWriter(zip.CreateEntry(entry).Open())) w.Write(entry);
        }

        [Fact]
        public async Task SecondFileOfAModGoesIntoTheSameFolder()
        {
            var root = Path.Combine(Path.GetTempPath(), "unverum-install-" + Guid.NewGuid().ToString("N"));
            var saved = Global.assemblyLocation;
            try
            {
                Global.assemblyLocation = root;
                Directory.CreateDirectory(Path.Combine(root, "Downloads"));
                Zip(root, "col06.zip", "Bombshell_06.pak");
                Zip(root, "col11.zip", "Bombshell_11.pak");

                var first = await Extract("col06.zip", "Guilty Gear -Strive-", "Bombshell May", new Metadata { submitter = "x" });
                var second = await Extract("col11.zip", "Guilty Gear -Strive-", "Bombshell May", new Metadata { submitter = "x" }, first);

                Assert.Equal(first, second);
                Assert.True(File.Exists(Path.Combine(first, "Bombshell_06.pak")));
                Assert.True(File.Exists(Path.Combine(first, "Bombshell_11.pak")));
                Assert.Single(Directory.GetDirectories(Path.Combine(root, "Mods", "Guilty Gear -Strive-")));
            }
            finally
            {
                Global.assemblyLocation = saved;
                try { Directory.Delete(root, true); } catch { }
            }
        }

        [Fact]
        public async Task NewModGetsItsFilesAndModJson()
        {
            var root = Path.Combine(Path.GetTempPath(), "unverum-install-" + Guid.NewGuid().ToString("N"));
            var saved = Global.assemblyLocation;
            try
            {
                Global.assemblyLocation = root;
                Directory.CreateDirectory(Path.Combine(root, "Downloads"));
                using (var zip = ZipFile.Open(Path.Combine(root, "Downloads", "demo.zip"), ZipArchiveMode.Create))
                {
                    using (var w = new StreamWriter(zip.CreateEntry("Demo.pak").Open())) w.Write("pak");
                    using (var w = new StreamWriter(zip.CreateEntry("Demo.sig").Open())) w.Write("sig");
                }

                var ok = await Extract("demo.zip", "Guilty Gear -Strive-", "Demo: Mod",
                    new Metadata { preview = new Uri("https://images.gamebanana.com/img/ss/mods/demo.jpg"), submitter = "someone" });

                var mod = Path.Combine(root, "Mods", "Guilty Gear -Strive-", "Demo Mod");
                Assert.Equal(mod, ok);
                Assert.True(File.Exists(Path.Combine(mod, "Demo.pak")));
                Assert.True(File.Exists(Path.Combine(mod, "Demo.sig")));
                var metadata = JsonSerializer.Deserialize<Metadata>(File.ReadAllText(Path.Combine(mod, "mod.json")));
                Assert.Equal("someone", metadata.submitter);
                Assert.NotNull(metadata.preview);
                Assert.False(File.Exists(Path.Combine(root, "Downloads", "demo.zip")));
            }
            finally
            {
                Global.assemblyLocation = saved;
                try { Directory.Delete(root, true); } catch { }
            }
        }
    }
}
