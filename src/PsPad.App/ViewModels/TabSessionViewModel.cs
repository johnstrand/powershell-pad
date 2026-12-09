using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using PsPad.App.Models;
using PsPad.App.Services;

namespace PsPad.App.ViewModels
{
    public sealed class TabSessionViewModel : INotifyPropertyChanged, IDisposable
    {
        private string _title;
        private string? _filePath;
        private string _content;
        private PowerShellRuntimeKind _runtime;
        private bool _isRunning;
        private bool _isStarting;
        private bool _isSelected;
        private bool _hasScriptAnalyzer;
        private string _psVersion = string.Empty;
        private string _psEdition = string.Empty;
        private string _currentDirectory = string.Empty;
        private string _statusText = "Starting...";

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Id { get; }
        public List<ConsoleChunk> ConsoleBuffer { get; } = new List<ConsoleChunk>();
        public List<string> CommandHistory { get; } = new List<string>();
        public PowerShellWorkerClient? Worker { get; set; }

        public TabSessionViewModel(
            string id,
            string title,
            string? filePath,
            string content,
            PowerShellRuntimeKind runtime)
        {
            Id = id;
            _title = title;
            _filePath = filePath;
            _content = content;
            _runtime = runtime;
        }

        public string Title
        {
            get => _title;
            set => SetField(ref _title, value);
        }

        public string? FilePath
        {
            get => _filePath;
            set
            {
                if (SetField(ref _filePath, value))
                {
                    if (!string.IsNullOrEmpty(value))
                    {
                        Title = Path.GetFileName(value);
                    }
                    OnPropertyChanged(nameof(ToolTipText));
                }
            }
        }

        public string Content
        {
            get => _content;
            set => SetField(ref _content, value);
        }

        public PowerShellRuntimeKind Runtime
        {
            get => _runtime;
            set
            {
                if (SetField(ref _runtime, value))
                {
                    OnPropertyChanged(nameof(RuntimeBadge));
                }
            }
        }

        public string RuntimeBadge => Runtime == PowerShellRuntimeKind.PowerShell7 ? "PS 7" : "PS 5.1";

        public bool IsRunning
        {
            get => _isRunning;
            set => SetField(ref _isRunning, value);
        }

        public bool IsStarting
        {
            get => _isStarting;
            set => SetField(ref _isStarting, value);
        }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetField(ref _isSelected, value);
        }

        public bool HasScriptAnalyzer
        {
            get => _hasScriptAnalyzer;
            set => SetField(ref _hasScriptAnalyzer, value);
        }

        public string PSVersion
        {
            get => _psVersion;
            set => SetField(ref _psVersion, value);
        }

        public string PSEdition
        {
            get => _psEdition;
            set => SetField(ref _psEdition, value);
        }

        public string CurrentDirectory
        {
            get => _currentDirectory;
            set => SetField(ref _currentDirectory, value);
        }

        public string StatusText
        {
            get => _statusText;
            set => SetField(ref _statusText, value);
        }

        public string ToolTipText => string.IsNullOrEmpty(FilePath) ? Title : FilePath!;

        public void AppendConsoleChunk(ConsoleChunk chunk)
        {
            ConsoleBuffer.Add(chunk);
            if (ConsoleBuffer.Count > 10000)
            {
                ConsoleBuffer.RemoveRange(0, ConsoleBuffer.Count - 8000);
            }
        }

        private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        public void Dispose()
        {
            try
            {
                Worker?.Dispose();
            }
            catch { }
            Worker = null;
        }
    }
}
