using System;
using System.Collections.Generic;
using System.IO;
using PsPad.App.Models;

namespace PsPad.App.Services
{
    public static class PowerShellLocator
    {
        public static IReadOnlyList<RuntimeDescriptor> DiscoverRuntimes()
        {
            var pwsh = FindPwshPath();
            var winPs = FindWindowsPowerShellPath();

            return new[]
            {
                new RuntimeDescriptor
                {
                    Kind = PowerShellRuntimeKind.PowerShell7,
                    DisplayName = "PowerShell 7+ (pwsh)",
                    ShortBadge = "PS 7",
                    ExecutablePath = pwsh ?? string.Empty,
                    IsAvailable = !string.IsNullOrEmpty(pwsh)
                },
                new RuntimeDescriptor
                {
                    Kind = PowerShellRuntimeKind.WindowsPowerShell51,
                    DisplayName = "Windows PowerShell 5.1",
                    ShortBadge = "PS 5.1",
                    ExecutablePath = winPs ?? string.Empty,
                    IsAvailable = !string.IsNullOrEmpty(winPs)
                }
            };
        }

        public static string? FindPwshPath()
        {
            var fromPath = FindExecutableOnPath("pwsh.exe");
            if (!string.IsNullOrEmpty(fromPath))
            {
                return fromPath;
            }

            var candidates = new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7-preview", "pwsh.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "pwsh.exe")
            };

            foreach (var candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        public static string? FindWindowsPowerShellPath()
        {
            var systemPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe");
            if (File.Exists(systemPath))
            {
                return systemPath;
            }

            return FindExecutableOnPath("powershell.exe");
        }

        public static string? FindExecutableOnPath(string fileName)
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathEnv))
            {
                return null;
            }

            foreach (var rawDir in pathEnv.Split(Path.PathSeparator))
            {
                var dir = rawDir.Trim().Trim('"');
                if (string.IsNullOrEmpty(dir))
                {
                    continue;
                }

                try
                {
                    var full = Path.Combine(dir, fileName);
                    if (File.Exists(full))
                    {
                        return full;
                    }
                }
                catch
                {
                    // Ignore malformed PATH segments
                }
            }

            return null;
        }
    }
}
