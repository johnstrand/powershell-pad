using System.Windows.Media;

namespace PsPad.App.Models
{
    public enum PowerShellRuntimeKind
    {
        PowerShell7,
        WindowsPowerShell51
    }

    public enum AppThemeKind
    {
        Dark,
        Light,
        ClassicIse
    }

    public enum LayoutMode
    {
        TopBottom,
        SideBySide,
        EditorOnly,
        ConsoleOnly
    }

    public sealed class ConsoleChunk
    {
        public string Stream { get; init; } = "output";
        public string Text { get; init; } = string.Empty;
        public string? ForegroundColor { get; init; }
        public string? BackgroundColor { get; init; }
        public bool AppendNewLine { get; init; }
    }

    public sealed class RuntimeDescriptor
    {
        public PowerShellRuntimeKind Kind { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public string ShortBadge { get; init; } = string.Empty;
        public string ExecutablePath { get; init; } = string.Empty;
        public bool IsAvailable { get; init; }
    }

    public sealed class AnsiSegment
    {
        public string Text { get; init; } = string.Empty;
        public Color? Foreground { get; init; }
        public Color? Background { get; init; }
        public bool IsBold { get; init; }
    }
}
