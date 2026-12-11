using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Unverum
{
    public static class Global
    {
        public static Config config;
        public static Logger logger;
        public static char s = Path.DirectorySeparatorChar;
        public static string assemblyLocation = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        public static List<string> games;
        public static ObservableCollection<String> LoadoutItems;
        public static ObservableCollection<Mod> ModList;
        // Many UI events change the config in quick bursts (every grid row, every checkbox); write it once they settle
        private static readonly DebouncedAction configSave = CreateConfigSave();
        private static DebouncedAction CreateConfigSave()
        {
            var save = new DebouncedAction(() =>
            {
                // Serialize on the UI thread, where the mod lists are changed
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess() && !dispatcher.HasShutdownStarted)
                    dispatcher.Invoke(WriteConfig);
                else
                    WriteConfig();
            }, TimeSpan.FromMilliseconds(400), flushAction: WriteConfig);
            // Environment.Exit / normal shutdown: write anything still pending
            AppDomain.CurrentDomain.ProcessExit += (_, _) => FlushConfig();
            return save;
        }

        /// <summary>Records the current loadout and schedules Config.json to be written.</summary>
        public static void UpdateConfig()
        {
            if (config?.CurrentGame != null && config.Configs != null && config.Configs.TryGetValue(config.CurrentGame, out var game)
                && game.Loadouts != null && game.CurrentLoadout != null && ModList != null)
                game.Loadouts[game.CurrentLoadout] = ModList;
            configSave.Request();
        }

        /// <summary>Writes Config.json now if a save is pending (call before closing or exiting).</summary>
        public static void FlushConfig()
        {
            try
            {
                configSave.Flush();
            }
            catch (Exception e)
            {
                logger?.WriteLine($"Couldn't write Config.json ({e.Message})", LoggerType.Error);
            }
        }

        private static void WriteConfig()
        {
            try
            {
                ConfigStore.Save(ConfigStore.DefaultPath, config);
            }
            catch (Exception e)
            {
                logger?.WriteLine($"Couldn't write Config.json ({e.Message})", LoggerType.Error);
            }
        }
    }
}
