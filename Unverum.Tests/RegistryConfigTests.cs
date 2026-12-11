using Unverum;

namespace Unverum.Tests
{
    public class RegistryConfigTests
    {
        private const string Me = @"C:\Tools\Unverum\Unverum.exe";
        private const string Other = @"D:\Games\Unverum\Unverum.exe";

        [Theory]
        [InlineData("\"C:\\Tools\\Unverum\\Unverum.exe\" -download \"%1\"", @"C:\Tools\Unverum\Unverum.exe")]
        [InlineData("C:\\NoQuotes\\Unverum.exe -download \"%1\"", @"C:\NoQuotes\Unverum.exe")]
        [InlineData(null, null)]
        public void ExtractsExeFromCommand(string command, string expected) => Assert.Equal(expected, RegistryConfig.ExeFromCommand(command));

        [Fact]
        public void AlreadyRegisteredDoesNothing() =>
            Assert.Equal(HandlerAction.None, RegistryConfig.Decide(RegistryConfig.CommandFor(Me), Me, false, _ => true));

        [Fact]
        public void NoHandlerRegisters() =>
            Assert.Equal(HandlerAction.Register, RegistryConfig.Decide(null, Me, true, _ => true));

        [Fact]
        public void StaleHandlerIsReplacedEvenByDevBuild() =>
            Assert.Equal(HandlerAction.Register, RegistryConfig.Decide(RegistryConfig.CommandFor(Other), Me, true, _ => false));

        [Fact]
        public void ReleaseBuildTakesOverFromAnotherInstall() =>
            Assert.Equal(HandlerAction.TakeOver, RegistryConfig.Decide(RegistryConfig.CommandFor(Other), Me, false, _ => true));

        [Fact]
        public void DevBuildLeavesAnotherInstallAlone() =>
            Assert.Equal(HandlerAction.LeaveOther, RegistryConfig.Decide(RegistryConfig.CommandFor(Other), Me, true, _ => true));
    }
}
