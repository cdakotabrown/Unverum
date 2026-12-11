using Unverum;

namespace Unverum.Tests
{
    public class Ue4ssModsTxtTests
    {
        private static readonly string BundledPath = Path.Combine(AppContext.BaseDirectory, "Dependencies", "ue4ss", "Mods", "mods.txt");

        [Fact]
        public void AddsNewModsBeforeKeybinds()
        {
            var result = Ue4ssModsTxt.Enable(new[] { "ConsoleEnablerMod : 1", "", "Keybinds : 1" }, new[] { "MyMod" });
            Assert.Equal(new[] { "ConsoleEnablerMod : 1", "", "MyMod : 1", "Keybinds : 1" }, result);
        }

        [Fact]
        public void EnablesExistingDisabledEntryInPlace()
        {
            var result = Ue4ssModsTxt.Enable(new[] { "BPModLoaderMod : 0", "Keybinds : 1" }, new[] { "BPModLoaderMod" });
            Assert.Equal(new[] { "BPModLoaderMod : 1", "Keybinds : 1" }, result);
        }

        [Fact]
        public void WorksWithoutKeybindsLine()
        {
            Assert.Equal(new[] { "A : 1" }, Ue4ssModsTxt.Enable(Array.Empty<string>(), new[] { "A" }));
        }

        [Fact]
        public void BundledModsTxtEnablesBlueprintLoaderForLogicMods()
        {
            // The shipped mods.txt keeps BPModLoaderMod off; a build with LogicMods must turn it on
            var bundled = File.ReadAllLines(BundledPath);
            Assert.Contains(bundled, l => l.Replace(" ", "") == "BPModLoaderMod:0");
            var result = Ue4ssModsTxt.Enable(bundled, new[] { "BPModLoaderMod", "BPML_GenericFunctions" });
            Assert.Contains("BPModLoaderMod : 1", result);
            Assert.Contains("BPML_GenericFunctions : 1", result);
            Assert.StartsWith("Keybinds", result.Last(l => l.Trim().Length > 0));
        }

        [Fact]
        public void BundledUe4ssFilesShipWithTheApp()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Dependencies", "ue4ss");
            foreach (var file in new[] { "dwmapi.dll", "ue4ss.dll", "UE4SS-settings.ini", Path.Combine("Mods", "BPModLoaderMod", "Scripts", "main.lua"), Path.Combine("Mods", "shared", "UEHelpers", "UEHelpers.lua") })
                Assert.True(File.Exists(Path.Combine(dir, file)), $"missing {file}");
        }
    }
}
