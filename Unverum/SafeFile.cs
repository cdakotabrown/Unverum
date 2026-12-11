using System;
using System.IO;
using System.Text.Json;

namespace Unverum
{
    public static class SafeFile
    {
        /// <summary>
        /// Write text so a crash or power cut can never leave a half-written file: write a temp
        /// file next to the target, flush it to disk, then swap it in. The previous version is
        /// kept as {path}.bak when keepBackup is true.
        /// </summary>
        public static void WriteAllTextAtomic(string path, string contents, bool keepBackup = false)
        {
            var temp = $"{path}.tmp";
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(contents);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path))
                File.Replace(temp, path, keepBackup ? $"{path}.bak" : null, ignoreMetadataErrors: true);
            else
                File.Move(temp, path);
        }
    }

    public enum ConfigLoadStatus
    {
        /// <summary>No config yet (first run).</summary>
        Missing,
        Loaded,
        /// <summary>Config.json was unreadable; the last good backup was used instead.</summary>
        RecoveredFromBackup,
        /// <summary>Config.json and its backup were unreadable; the bad file was set aside and defaults are used.</summary>
        Corrupt
    }

    public record ConfigLoadResult(Config Config, ConfigLoadStatus Status, string SetAsidePath = null, string Error = null);

    /// <summary>Loads and saves Config.json without ever silently discarding the user's setup.</summary>
    public static class ConfigStore
    {
        public static string DefaultPath => Path.Combine(Global.assemblyLocation, "Config.json");

        public static ConfigLoadResult Load(string path)
        {
            if (!File.Exists(path))
                return new ConfigLoadResult(new Config(), ConfigLoadStatus.Missing);
            if (TryRead(path, out var config, out var error))
                return new ConfigLoadResult(config, ConfigLoadStatus.Loaded);

            // Keep the unreadable file so nothing is lost, whatever happens next
            var setAside = $"{Path.ChangeExtension(path, null)}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}.json";
            try
            {
                File.Copy(path, setAside, true);
            }
            catch
            {
                setAside = null;
            }

            if (TryRead($"{path}.bak", out var backup, out _))
                return new ConfigLoadResult(backup, ConfigLoadStatus.RecoveredFromBackup, setAside, error);
            return new ConfigLoadResult(new Config(), ConfigLoadStatus.Corrupt, setAside, error);
        }

        public static void Save(string path, Config config)
        {
            var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
            SafeFile.WriteAllTextAtomic(path, json, keepBackup: true);
        }

        private static bool TryRead(string path, out Config config, out string error)
        {
            config = null;
            error = null;
            try
            {
                if (!File.Exists(path))
                    return false;
                config = JsonSerializer.Deserialize<Config>(File.ReadAllText(path));
                if (config == null)
                {
                    error = "the file is empty";
                    return false;
                }
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }
    }
}
