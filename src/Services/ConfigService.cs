using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;
using WindowsHider.Models;
using WindowsHider.Native;

namespace WindowsHider.Services
{
    public class ConfigService
    {
        private readonly string _primaryPath;
        private readonly string _fallbackPath;
        private string _activePath;

        public ConfigService()
            : this(null)
        {
        }

        public ConfigService(string customConfigPath)
        {
            if (!string.IsNullOrEmpty(customConfigPath))
            {
                _primaryPath = customConfigPath;
                _fallbackPath = customConfigPath;
                _activePath = customConfigPath;
            }
            else
            {
                _primaryPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "settings.json");
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                _fallbackPath = Path.Combine(Path.Combine(localAppData, "WindowsHider"), "settings.json");
                _activePath = File.Exists(_primaryPath) || !File.Exists(_fallbackPath) ? _primaryPath : _fallbackPath;
            }
        }

        public string ActiveConfigPath
        {
            get { return _activePath; }
        }

        public AppConfig Load()
        {
            string pathToRead = File.Exists(_activePath)
                ? _activePath
                : (File.Exists(_fallbackPath) ? _fallbackPath : null);

            if (string.IsNullOrEmpty(pathToRead))
            {
                return AppConfig.CreateDefault();
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(pathToRead);
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppConfig));
                    AppConfig loaded = serializer.ReadObject(ms) as AppConfig;
                    if (loaded == null)
                    {
                        return AppConfig.CreateDefault();
                    }

                    Sanitize(loaded);
                    _activePath = pathToRead;
                    return loaded;
                }
            }
            catch
            {
                return AppConfig.CreateDefault();
            }
        }

        public void Save(AppConfig config)
        {
            if (config == null)
            {
                return;
            }

            Sanitize(config);

            byte[] jsonBytes;
            using (MemoryStream ms = new MemoryStream())
            {
                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(AppConfig));
                serializer.WriteObject(ms, config);
                jsonBytes = ms.ToArray();
            }

            try
            {
                WriteAtomic(_activePath, jsonBytes);
            }
            catch (UnauthorizedAccessException)
            {
                if (!string.Equals(_activePath, _fallbackPath, StringComparison.OrdinalIgnoreCase))
                {
                    _activePath = _fallbackPath;
                    WriteAtomic(_activePath, jsonBytes);
                }
            }
            catch (IOException)
            {
                if (!string.Equals(_activePath, _fallbackPath, StringComparison.OrdinalIgnoreCase))
                {
                    _activePath = _fallbackPath;
                    WriteAtomic(_activePath, jsonBytes);
                }
            }
        }

        public static string NormalizeProgramKey(string exePath, string exeName)
        {
            if (!string.IsNullOrEmpty(exePath))
            {
                return exePath.Trim().ToLowerInvariant();
            }
            if (!string.IsNullOrEmpty(exeName))
            {
                return exeName.Trim().ToLowerInvariant();
            }
            return string.Empty;
        }

        private static void WriteAtomic(string targetPath, byte[] bytes)
        {
            string dir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = targetPath + ".tmp";
            File.WriteAllBytes(tempPath, bytes);
            if (File.Exists(targetPath))
            {
                File.Replace(tempPath, targetPath, null);
            }
            else
            {
                File.Move(tempPath, targetPath);
            }
        }

        private static void Sanitize(AppConfig config)
        {
            config.Language = LocalizationService.NormalizeLanguage(config.Language);
            config.Theme = ThemeService.NormalizeTheme(config.Theme);

            if (config.HideHotkey == null || config.HideHotkey.VirtualKey == 0 || config.HideHotkey.Modifiers == 0)
            {
                config.HideHotkey = new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x43);
            }

            if (config.ShowHotkey == null || config.ShowHotkey.VirtualKey == 0 || config.ShowHotkey.Modifiers == 0)
            {
                config.ShowHotkey = new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x56);
            }

            if (config.CloseHotkey == null || config.CloseHotkey.VirtualKey == 0 || config.CloseHotkey.Modifiers == 0)
            {
                config.CloseHotkey = new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x58);
            }

            if (config.HideHotkey.EqualsBinding(config.ShowHotkey))
            {
                config.ShowHotkey = (config.HideHotkey.VirtualKey == 0x56)
                    ? new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x43)
                    : new HotkeyConfig(NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT, 0x56);
            }

            if (config.CloseHotkey.EqualsBinding(config.HideHotkey) || config.CloseHotkey.EqualsBinding(config.ShowHotkey))
            {
                uint[] fallbacks = new uint[] { 0x58, 0x5A, 0x43, 0x56 };
                uint defaultMods = NativeMethods.MOD_SHIFT | NativeMethods.MOD_ALT;
                for (int f = 0; f < fallbacks.Length; f++)
                {
                    HotkeyConfig candidate = new HotkeyConfig(defaultMods, fallbacks[f]);
                    if (!candidate.EqualsBinding(config.HideHotkey) && !candidate.EqualsBinding(config.ShowHotkey))
                    {
                        config.CloseHotkey = candidate;
                        break;
                    }
                }
            }

            if (config.MarkedPrograms == null)
            {
                config.MarkedPrograms = new List<SavedProgramEntry>();
            }
            else
            {
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                List<SavedProgramEntry> deduped = new List<SavedProgramEntry>();
                for (int i = 0; i < config.MarkedPrograms.Count; i++)
                {
                    SavedProgramEntry entry = config.MarkedPrograms[i];
                    if (entry == null)
                    {
                        continue;
                    }
                    string key = NormalizeProgramKey(entry.ExePath, entry.ExeName);
                    if (string.IsNullOrEmpty(key) || seen.Contains(key))
                    {
                        continue;
                    }
                    seen.Add(key);
                    deduped.Add(entry);
                }
                config.MarkedPrograms = deduped;
            }
        }
    }
}
