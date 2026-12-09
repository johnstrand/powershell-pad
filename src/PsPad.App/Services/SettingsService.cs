using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PsPad.App.Models;

namespace PsPad.App.Services
{
    public sealed class AppSettings
    {
        public AppThemeKind Theme { get; set; } = AppThemeKind.Dark;
        public PowerShellRuntimeKind DefaultRuntime { get; set; } = PowerShellRuntimeKind.PowerShell7;
        public bool LoadProfile { get; set; }
        public bool EnableScriptAnalyzer { get; set; } = true;
        public int EditorFontSize { get; set; } = 14;
        public int ConsoleFontSize { get; set; } = 13;
        public LayoutMode Layout { get; set; } = LayoutMode.TopBottom;
        public bool ShowVariableExplorer { get; set; }
        public bool ShowCommandExplorer { get; set; }
        public string StartupDirectory { get; set; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public sealed class SettingsService
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly string _settingsPath;

        public SettingsService(string? baseDir = null)
        {
            var root = baseDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PsPad");
            _settingsPath = Path.Combine(root, "settings.json");
        }

        public AppSettings Load()
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    var json = File.ReadAllText(_settingsPath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                    if (loaded != null)
                    {
                        return loaded;
                    }
                }
            }
            catch
            {
                // Return defaults on corrupt file
            }

            return new AppSettings();
        }

        public void Save(AppSettings settings)
        {
            var dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
    }
}
