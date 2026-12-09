using System;
using System.IO;
using System.Windows.Media;
using PsPad.App.Models;
using PsPad.App.Services;

namespace PsPad.Tests
{
    public class UnitTests
    {
        [Fact]
        public void AnsiParser_ParsesStandardBold256TrueColorAndReset()
        {
            var input = "\x1b[1;31mRedBold\x1b[0mNormal\x1b[38;5;46mC256\x1b[38;2;10;20;30mRGB\x1b[39mDefault";
            var segs = AnsiParser.Parse(input);

            Assert.Equal(5, segs.Count);

            Assert.Equal("RedBold", segs[0].Text);
            Assert.True(segs[0].IsBold);
            Assert.Equal(Color.FromRgb(231, 72, 86), segs[0].Foreground);

            Assert.Equal("Normal", segs[1].Text);
            Assert.False(segs[1].IsBold);
            Assert.Null(segs[1].Foreground);

            Assert.Equal("C256", segs[2].Text);
            Assert.NotNull(segs[2].Foreground);

            Assert.Equal("RGB", segs[3].Text);
            Assert.Equal(Color.FromRgb(10, 20, 30), segs[3].Foreground);

            Assert.Equal("Default", segs[4].Text);
            Assert.Null(segs[4].Foreground);
        }

        [Fact]
        public void WorkspacePersistence_RoundTripsTabsAndActiveSelection()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "PsPadTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                var svc = new WorkspacePersistenceService(tempDir);
                var state = new WorkspaceState
                {
                    ActiveTabId = "t2",
                    NextScratchNumber = 4,
                    Tabs =
                    {
                        new SavedTabState
                        {
                            Id = "t1",
                            Title = "Scratch 1",
                            Content = "Get-Date",
                            Runtime = PowerShellRuntimeKind.PowerShell7
                        },
                        new SavedTabState
                        {
                            Id = "t2",
                            Title = "script.ps1",
                            FilePath = @"C:\Temp\script.ps1",
                            Content = "$PSVersionTable",
                            Runtime = PowerShellRuntimeKind.WindowsPowerShell51
                        }
                    }
                };

                svc.Save(state);
                var loaded = svc.Load();

                Assert.Equal("t2", loaded.ActiveTabId);
                Assert.Equal(4, loaded.NextScratchNumber);
                Assert.Equal(2, loaded.Tabs.Count);
                Assert.Equal("Get-Date", loaded.Tabs[0].Content);
                Assert.Equal(PowerShellRuntimeKind.WindowsPowerShell51, loaded.Tabs[1].Runtime);
                Assert.Equal(@"C:\Temp\script.ps1", loaded.Tabs[1].FilePath);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void PowerShellLocator_FindsBothPwshAndWindowsPowerShell()
        {
            var runtimes = PowerShellLocator.DiscoverRuntimes();
            Assert.Equal(2, runtimes.Count);
            Assert.Contains(runtimes, r => r.Kind == PowerShellRuntimeKind.PowerShell7 && r.IsAvailable && File.Exists(r.ExecutablePath));
            Assert.Contains(runtimes, r => r.Kind == PowerShellRuntimeKind.WindowsPowerShell51 && r.IsAvailable && File.Exists(r.ExecutablePath));
        }

        [Fact]
        public void SnippetService_HasBuiltInCatalogAndPersistsCustomSnippets()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "PsPadSnipTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                var svc = new SnippetService(tempDir);
                var builtIn = svc.GetAllSnippets();

                Assert.Contains(builtIn, s => s.Prefix == "func" && s.IsBuiltIn);
                Assert.Contains(builtIn, s => s.Prefix == "advfunc" && s.IsBuiltIn);
                Assert.Contains(builtIn, s => s.Prefix == "param" && s.IsBuiltIn);
                Assert.Contains(builtIn, s => s.Prefix == "param-mandatory" && s.IsBuiltIn);
                Assert.Contains(builtIn, s => s.Prefix == "validate-set" && s.IsBuiltIn);
                Assert.Contains(builtIn, s => s.Prefix == "foreach" && s.IsBuiltIn);
                Assert.Contains(builtIn, s => s.Prefix == "try" && s.IsBuiltIn);
                Assert.All(builtIn, s =>
                {
                    Assert.False(string.IsNullOrWhiteSpace(s.Prefix));
                    Assert.False(string.IsNullOrWhiteSpace(s.Title));
                    Assert.False(string.IsNullOrWhiteSpace(s.Body));
                });

                var saved = svc.SaveCustomSnippet(new CodeSnippet
                {
                    Prefix = "mylog",
                    Title = "Write Timestamped Log",
                    Category = "Custom",
                    Description = "Logs message with timestamp",
                    Body = "Write-Host \"[$(Get-Date -Format o)] ${1:Message}\"$0"
                });

                // Reload in fresh instance
                var reloaded = new SnippetService(tempDir);
                var all = reloaded.GetAllSnippets();
                var custom = Assert.Single(all, s => s.Id == saved.Id);
                Assert.False(custom.IsBuiltIn);
                Assert.Equal("mylog", custom.Prefix);

                // Update custom snippet
                reloaded.SaveCustomSnippet(new CodeSnippet
                {
                    Id = saved.Id,
                    Prefix = "mylog2",
                    Title = "Updated Log",
                    Category = "Custom",
                    Body = "Write-Output $0"
                });

                var afterUpdate = new SnippetService(tempDir).GetAllSnippets();
                Assert.Contains(afterUpdate, s => s.Id == saved.Id && s.Prefix == "mylog2");

                // Delete custom snippet
                Assert.True(reloaded.DeleteCustomSnippet(saved.Id));
                Assert.DoesNotContain(new SnippetService(tempDir).GetAllSnippets(), s => s.Id == saved.Id);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }
    }
}
