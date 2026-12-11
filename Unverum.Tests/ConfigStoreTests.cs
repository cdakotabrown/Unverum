using Unverum;

namespace Unverum.Tests
{
    public class ConfigStoreTests : IDisposable
    {
        private readonly string dir = Path.Combine(Path.GetTempPath(), $"unverum-config-{Guid.NewGuid():N}");
        private string ConfigPath => Path.Combine(dir, "Config.json");

        public ConfigStoreTests() => Directory.CreateDirectory(dir);
        public void Dispose() => Directory.Delete(dir, true);

        private static Config Sample(string game) => new Config { CurrentGame = game, Configs = new() };

        [Fact]
        public void MissingConfigIsFirstRun()
        {
            var result = ConfigStore.Load(ConfigPath);
            Assert.Equal(ConfigLoadStatus.Missing, result.Status);
            Assert.NotNull(result.Config);
        }

        [Fact]
        public void SaveThenLoadRoundTrips()
        {
            ConfigStore.Save(ConfigPath, Sample("Jump Force"));
            var result = ConfigStore.Load(ConfigPath);
            Assert.Equal(ConfigLoadStatus.Loaded, result.Status);
            Assert.Equal("Jump Force", result.Config.CurrentGame);
            Assert.False(File.Exists(ConfigPath + ".tmp"));
        }

        [Fact]
        public void SecondSaveKeepsPreviousAsBackup()
        {
            ConfigStore.Save(ConfigPath, Sample("Jump Force"));
            ConfigStore.Save(ConfigPath, Sample("Scarlet Nexus"));
            Assert.Contains("Jump Force", File.ReadAllText(ConfigPath + ".bak"));
            Assert.Contains("Scarlet Nexus", File.ReadAllText(ConfigPath));
        }

        [Fact]
        public void TruncatedConfigRecoversFromBackupAndKeepsBadFile()
        {
            ConfigStore.Save(ConfigPath, Sample("Jump Force"));
            ConfigStore.Save(ConfigPath, Sample("Scarlet Nexus"));
            File.WriteAllText(ConfigPath, "{\"CurrentGame\": \"Scar");   // half-written
            var result = ConfigStore.Load(ConfigPath);
            Assert.Equal(ConfigLoadStatus.RecoveredFromBackup, result.Status);
            Assert.Equal("Jump Force", result.Config.CurrentGame);
            Assert.True(File.Exists(result.SetAsidePath));
            Assert.Contains("Scar", File.ReadAllText(result.SetAsidePath));
        }

        [Fact]
        public void CorruptWithoutBackupUsesDefaultsButKeepsFile()
        {
            File.WriteAllText(ConfigPath, "not json");
            var result = ConfigStore.Load(ConfigPath);
            Assert.Equal(ConfigLoadStatus.Corrupt, result.Status);
            Assert.NotNull(result.Config);
            Assert.Equal("not json", File.ReadAllText(result.SetAsidePath));
        }
    }
}
