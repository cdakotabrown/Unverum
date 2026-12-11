using Microsoft.Win32;
using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Unverum
{
    public enum HandlerAction
    {
        /// <summary>Already points at this copy of Unverum.</summary>
        None,
        /// <summary>No handler yet, or the registered exe no longer exists.</summary>
        Register,
        /// <summary>Another existing Unverum install owns 1-click; this copy takes over.</summary>
        TakeOver,
        /// <summary>Another existing install owns 1-click and this is a dev build: leave it alone.</summary>
        LeaveOther
    }

    public static class RegistryConfig
    {
        private const string KeyPath = @"Software\Classes\Unverum";

        public static string CommandFor(string exePath) => $"\"{exePath}\" -download \"%1\"";

        /// <summary>The exe path inside a registered "\"C:\...\Unverum.exe\" -download \"%1\"" command.</summary>
        public static string ExeFromCommand(string command)
        {
            if (string.IsNullOrWhiteSpace(command))
                return null;
            var match = Regex.Match(command, "^\\s*\"([^\"]+)\"");
            return match.Success ? match.Groups[1].Value : command.Split(' ')[0];
        }

        public static HandlerAction Decide(string existingCommand, string exePath, bool isDevBuild, Func<string, bool> fileExists)
        {
            if (string.Equals(existingCommand, CommandFor(exePath), StringComparison.OrdinalIgnoreCase))
                return HandlerAction.None;
            var other = ExeFromCommand(existingCommand);
            if (other == null || !fileExists(other))
                return HandlerAction.Register;
            return isDevBuild ? HandlerAction.LeaveOther : HandlerAction.TakeOver;
        }

        /// <summary>
        /// Registers the unverum: protocol used by GameBanana's 1-click install buttons, only when needed.
        /// Debug builds never steal it from a real install, so running a dev build doesn't break 1-click.
        /// </summary>
        public static bool InstallGBHandler()
        {
            string appPath = Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, ".exe");
            // Opt-out kept from upstream installs: an empty .disable_gb1click file next to the exe
            if (File.Exists(Path.Combine(Path.GetDirectoryName(appPath), ".disable_gb1click")))
                return false;
#if DEBUG
            const bool isDevBuild = true;
#else
            const bool isDevBuild = false;
#endif
            try
            {
                string existing;
                using (var command = Registry.CurrentUser.OpenSubKey($@"{KeyPath}\shell\open\command"))
                    existing = command?.GetValue("") as string;
                var action = Decide(existing, appPath, isDevBuild, File.Exists);
                switch (action)
                {
                    case HandlerAction.None:
                        return true;
                    case HandlerAction.LeaveOther:
                        Global.logger?.WriteLine($"Dev build: GameBanana 1-click installs still open {ExeFromCommand(existing)}.", LoggerType.Info);
                        return false;
                    case HandlerAction.TakeOver:
                        Global.logger?.WriteLine($"GameBanana 1-click installs now open this copy of Unverum (previously {ExeFromCommand(existing)}).", LoggerType.Info);
                        break;
                }
                using var reg = Registry.CurrentUser.CreateSubKey(KeyPath);
                reg.SetValue("", "URL:unverum");
                reg.SetValue("URL Protocol", "");
                using var cmd = reg.CreateSubKey(@"shell\open\command");
                cmd.SetValue("", CommandFor(appPath));
                return true;
            }
            catch (Exception e)
            {
                Global.logger?.WriteLine($"Couldn't register GameBanana 1-click install handler ({e.Message})", LoggerType.Warning);
                return false;
            }
        }
    }
}
