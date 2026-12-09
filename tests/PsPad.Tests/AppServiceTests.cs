using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using PsPad.App.Models;
using PsPad.App.Services;
using PsPad.App.Themes;
using PsPad.App.ViewModels;

namespace PsPad.Tests
{
    public class AppServiceTests
    {
        [Fact]
        public void SettingsService_RoundTripsAndRecoversFromMissingOrCorruptFile()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "PsPadSettingsTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                var svc = new SettingsService(tempDir);

                // Missing file returns defaults
                var def = svc.Load();
                Assert.Equal(AppThemeKind.Dark, def.Theme);
                Assert.Equal(PowerShellRuntimeKind.PowerShell7, def.DefaultRuntime);
                Assert.False(def.LoadProfile);
                Assert.True(def.EnableScriptAnalyzer);

                // Save and reload custom settings
                var custom = new AppSettings
                {
                    Theme = AppThemeKind.ClassicIse,
                    DefaultRuntime = PowerShellRuntimeKind.WindowsPowerShell51,
                    LoadProfile = true,
                    EnableScriptAnalyzer = false,
                    EditorFontSize = 16,
                    ConsoleFontSize = 15,
                    Layout = LayoutMode.SideBySide,
                    ShowVariableExplorer = true,
                    ShowCommandExplorer = true,
                    StartupDirectory = @"C:\Temp"
                };
                svc.Save(custom);

                var loaded = svc.Load();
                Assert.Equal(AppThemeKind.ClassicIse, loaded.Theme);
                Assert.Equal(PowerShellRuntimeKind.WindowsPowerShell51, loaded.DefaultRuntime);
                Assert.True(loaded.LoadProfile);
                Assert.False(loaded.EnableScriptAnalyzer);
                Assert.Equal(16, loaded.EditorFontSize);
                Assert.Equal(15, loaded.ConsoleFontSize);
                Assert.Equal(LayoutMode.SideBySide, loaded.Layout);
                Assert.True(loaded.ShowVariableExplorer);
                Assert.True(loaded.ShowCommandExplorer);
                Assert.Equal(@"C:\Temp", loaded.StartupDirectory);

                // Corrupt JSON falls back gracefully
                File.WriteAllText(Path.Combine(tempDir, "settings.json"), "{ invalid json");
                var fallback = svc.Load();
                Assert.Equal(AppThemeKind.Dark, fallback.Theme);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void WorkspacePersistence_HandlesMissingAndCorruptFiles()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "PsPadWsMissing_" + Guid.NewGuid().ToString("N"));
            try
            {
                var svc = new WorkspacePersistenceService(tempDir);
                var missing = svc.Load();
                Assert.Empty(missing.Tabs);
                Assert.Equal(2, missing.NextScratchNumber);

                Directory.CreateDirectory(tempDir);
                File.WriteAllText(Path.Combine(tempDir, "workspace.json"), "not json");
                var corrupt = svc.Load();
                Assert.Empty(corrupt.Tabs);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void SnippetService_CategoriesBlankTitlesAndCorruptFileRecovery()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "PsPadSnipEdge_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(tempDir);
                File.WriteAllText(Path.Combine(tempDir, "snippets.json"), "{ bad json");

                var svc = new SnippetService(tempDir);
                var cats = svc.GetCategories();
                Assert.Contains("Functions", cats);
                Assert.Contains("Parameters", cats);

                var saved = svc.SaveCustomSnippet(new CodeSnippet
                {
                    Prefix = "quick",
                    Title = "",
                    Category = "",
                    Body = "Write-Host 'hi'"
                });
                Assert.Equal("quick", saved.Title);
                Assert.Equal("Custom", saved.Category);
                Assert.False(svc.DeleteCustomSnippet("builtin-func"));
                Assert.False(svc.DeleteCustomSnippet(""));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void TabSessionViewModel_RaisesPropertyChangedAndCapsBuffer()
        {
            using var vm = new TabSessionViewModel("t1", "Scratch 1", null, "", PowerShellRuntimeKind.PowerShell7);
            var changed = new List<string?>();
            vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

            Assert.Equal("PS 7", vm.RuntimeBadge);
            Assert.Equal("Scratch 1", vm.ToolTipText);

            vm.FilePath = @"C:\Scripts\demo.ps1";
            Assert.Equal("demo.ps1", vm.Title);
            Assert.Equal(@"C:\Scripts\demo.ps1", vm.ToolTipText);

            vm.Runtime = PowerShellRuntimeKind.WindowsPowerShell51;
            Assert.Equal("PS 5.1", vm.RuntimeBadge);

            vm.Content = "Get-Date";
            vm.IsRunning = true;
            vm.IsStarting = true;
            vm.IsSelected = true;
            vm.HasScriptAnalyzer = true;
            vm.PSVersion = "5.1";
            vm.PSEdition = "Desktop";
            vm.CurrentDirectory = @"C:\";
            vm.StatusText = "Running";

            Assert.Contains(nameof(TabSessionViewModel.FilePath), changed);
            Assert.Contains(nameof(TabSessionViewModel.RuntimeBadge), changed);
            Assert.Contains(nameof(TabSessionViewModel.IsRunning), changed);
            Assert.Contains(nameof(TabSessionViewModel.StatusText), changed);

            // Buffer cap trims to 8000 on the 10001st chunk
            for (int i = 0; i < 10001; i++)
            {
                vm.AppendConsoleChunk(new ConsoleChunk { Stream = "output", Text = "line" });
            }
            Assert.Equal(8000, vm.ConsoleBuffer.Count);
        }

        [Fact]
        public void AnsiParser_HandlesEdgeSequencesBackgroundsAndGrayscale256()
        {
            Assert.Empty(AnsiParser.Parse(null));
            Assert.Empty(AnsiParser.Parse(string.Empty));

            // Non-SGR CSI (\x1b[2J), bright fg (92), std bg (44), bright bg (101), bold off (22), 256 grayscale (240), 24-bit bg (48;2;1;2;3), resets (39, 49)
            var segs = AnsiParser.Parse("\x1b[2J\x1b[1;92;44mA\x1b[22;101mB\x1b[38;5;240;48;2;1;2;3mC\x1b[39;49mD\x1b");
            Assert.Equal(4, segs.Count);

            Assert.Equal("A", segs[0].Text);
            Assert.True(segs[0].IsBold);
            Assert.Equal(Color.FromRgb(22, 198, 12), segs[0].Foreground);
            Assert.Equal(Color.FromRgb(0, 55, 218), segs[0].Background);

            Assert.Equal("B", segs[1].Text);
            Assert.False(segs[1].IsBold);
            Assert.Equal(Color.FromRgb(231, 72, 86), segs[1].Background);

            Assert.Equal("C", segs[2].Text);
            Assert.Equal(Color.FromRgb(88, 88, 88), segs[2].Foreground);
            Assert.Equal(Color.FromRgb(1, 2, 3), segs[2].Background);

            Assert.Equal("D", segs[3].Text);
            Assert.Null(segs[3].Foreground);
            Assert.Null(segs[3].Background);
        }

        [Fact]
        public void ThemeManager_Locator_And_ElevationService_Work()
        {
            Assert.Equal("pspad-dark", ThemeManager.GetMonacoThemeName(AppThemeKind.Dark));
            Assert.Equal("pspad-light", ThemeManager.GetMonacoThemeName(AppThemeKind.Light));
            Assert.Equal("pspad-ise", ThemeManager.GetMonacoThemeName(AppThemeKind.ClassicIse));

            Assert.NotNull(PowerShellLocator.FindExecutableOnPath("cmd.exe"));
            Assert.Null(PowerShellLocator.FindExecutableOnPath("nonexistent_binary_pspad_xyz_123.exe"));

            // Should execute without throwing regardless of privilege level
            _ = ElevationService.IsAdministrator();
        }
    }
}
