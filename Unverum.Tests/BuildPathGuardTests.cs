using Unverum;

namespace Unverum.Tests
{
    public class BuildPathGuardTests
    {
        private const string Game = @"C:\Games\steamapps\common\DRAGON BALL FighterZ\RED";

        [Theory]
        [InlineData(Game + @"\Content\Paks\~mods", true)]
        [InlineData(Game + @"\Content\Paks\~mods\", true)]
        [InlineData(@"D:\Switch\atmosphere\contents\010063B012DC6000\Unverum Mods\romfs\Project\Content\Paks\~mods", true)]
        [InlineData(Game + @"\Content\Paks", false)]           // the game's own paks
        [InlineData(Game + @"\Content", false)]
        [InlineData(@"C:\", false)]
        [InlineData(@"C:\~mods", false)]                        // no Paks parent
        [InlineData(@"C:\Users\me\Documents\~mods", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void ModsFolder(string path, bool expected) => Assert.Equal(expected, BuildPathGuard.IsModsFolder(path));

        [Theory]
        [InlineData(@"D:\Switch\Unverum Mods\exefs", true)]
        [InlineData(@"D:\Switch\exefs", false)]
        [InlineData(@"D:\Switch\Unverum Mods", false)]
        public void SwitchPatchesFolder(string path, bool expected) => Assert.Equal(expected, BuildPathGuard.IsSwitchPatchesFolder(path));

        [Theory]
        [InlineData(Game + @"\Binaries\Win64\Mods", true)]
        [InlineData(Game + @"\Binaries\Mods", false)]
        [InlineData(@"C:\Win64\Mods", false)]
        public void Ue4ssModsFolder(string path, bool expected) => Assert.Equal(expected, BuildPathGuard.IsUe4ssModsFolder(path));

        [Theory]
        [InlineData(Game + @"\Binaries\Win64", true)]
        [InlineData(@"C:\Win64", false)]
        public void Win64Folder(string path, bool expected) => Assert.Equal(expected, BuildPathGuard.IsWin64Folder(path));

        [Fact]
        public void SparkingZeroModsFolderMustBeTheProjectsOwn()
        {
            var project = @"C:\Games\DRAGON BALL Sparking! ZERO\SparkingZERO";
            var mods = project + @"\Content\Paks\~mods";
            Assert.True(BuildPathGuard.IsProjectModsFolder(project + @"\Mods", mods));
            Assert.False(BuildPathGuard.IsProjectModsFolder(@"C:\Games\Mods", mods));
            Assert.False(BuildPathGuard.IsProjectModsFolder(project + @"\Mods", @"C:\Games\Content"));
        }

        [Fact]
        public void LogicModsFolder()
        {
            Assert.True(BuildPathGuard.IsLogicModsFolder(Game + @"\Content\Paks\LogicMods"));
            Assert.False(BuildPathGuard.IsLogicModsFolder(Game + @"\LogicMods"));
        }
    }
}
