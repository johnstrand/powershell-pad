using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using PsPad.App.Models;

namespace PsPad.App.Services
{
    public sealed class SavedTabState
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = "Scratch 1";
        public string? FilePath { get; set; }
        public string Content { get; set; } = string.Empty;
        public PowerShellRuntimeKind Runtime { get; set; } = PowerShellRuntimeKind.PowerShell7;
    }

    public sealed class WorkspaceState
    {
        public List<SavedTabState> Tabs { get; set; } = new List<SavedTabState>();
        public string? ActiveTabId { get; set; }
        public int NextScratchNumber { get; set; } = 2;
    }

    public sealed class WorkspacePersistenceService
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly string _workspacePath;

        public WorkspacePersistenceService(string? baseDir = null)
        {
            var root = baseDir ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PsPad");
            _workspacePath = Path.Combine(root, "workspace.json");
        }

        public WorkspaceState Load()
        {
            try
            {
                if (File.Exists(_workspacePath))
                {
                    var json = File.ReadAllText(_workspacePath);
                    var loaded = JsonSerializer.Deserialize<WorkspaceState>(json, JsonOptions);
                    if (loaded != null)
                    {
                        return loaded;
                    }
                }
            }
            catch
            {
                // Start clean on corrupt state
            }

            return new WorkspaceState();
        }

        public void Save(WorkspaceState state)
        {
            var dir = Path.GetDirectoryName(_workspacePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(state, JsonOptions);
            File.WriteAllText(_workspacePath, json);
        }
    }
}
