using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using PsPad.App.Dialogs;
using PsPad.App.Models;
using PsPad.App.Services;
using PsPad.App.Themes;
using PsPad.App.ViewModels;
using PsPad.Protocol;

namespace PsPad.App
{
    public partial class MainWindow : Window
    {
        private static readonly JsonSerializerOptions WebJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly SettingsService _settingsService = new SettingsService();
        private readonly WorkspacePersistenceService _workspaceService = new WorkspacePersistenceService();
        private readonly SnippetService _snippetService = new SnippetService();
        private readonly IReadOnlyList<RuntimeDescriptor> _runtimes = PowerShellLocator.DiscoverRuntimes();
        private readonly DispatcherTimer _workspaceSaveTimer;
        private readonly DispatcherTimer _diagnosticsTimer;
        private readonly string[] _startupArgs;

        private AppSettings _settings;
        private TabSessionViewModel? _activeTab;
        private int _nextScratchNumber = 2;
        private bool _editorReady;
        private bool _updatingSelectors;
        private CancellationTokenSource? _diagnosticsCts;

        public ObservableCollection<TabSessionViewModel> Tabs { get; } = new ObservableCollection<TabSessionViewModel>();

        public MainWindow(string[]? startupArgs = null)
        {
            _startupArgs = startupArgs ?? Array.Empty<string>();
            InitializeComponent();

            _settings = _settingsService.Load();
            ThemeManager.ApplyTheme(_settings.Theme);

            TabStripItems.ItemsSource = Tabs;
            InitializePickers();
            InitializeElevationUi();
            ApplyLayoutMode(_settings.Layout);
            ApplyExplorerVisibility();
            RegisterKeyboardShortcuts();
            WirePanelEvents();

            _workspaceSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _workspaceSaveTimer.Tick += (_, _) =>
            {
                _workspaceSaveTimer.Stop();
                SaveWorkspaceNow();
            };

            _diagnosticsTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _diagnosticsTimer.Tick += async (_, _) =>
            {
                _diagnosticsTimer.Stop();
                await RefreshDiagnosticsForActiveTabAsync();
            };

            Loaded += MainWindow_Loaded;
        }

        private void InitializePickers()
        {
            _updatingSelectors = true;
            try
            {
                RuntimeSelectorCombo.ItemsSource = _runtimes;
                RuntimeSelectorCombo.DisplayMemberPath = "DisplayName";

                LayoutCombo.ItemsSource = new[]
                {
                    new KeyValuePair<LayoutMode, string>(LayoutMode.TopBottom, "Top / Bottom"),
                    new KeyValuePair<LayoutMode, string>(LayoutMode.SideBySide, "Side by Side"),
                    new KeyValuePair<LayoutMode, string>(LayoutMode.EditorOnly, "Editor Only"),
                    new KeyValuePair<LayoutMode, string>(LayoutMode.ConsoleOnly, "Console Only")
                };
                LayoutCombo.DisplayMemberPath = "Value";
                LayoutCombo.SelectedValuePath = "Key";
                LayoutCombo.SelectedValue = _settings.Layout;

                ThemeCombo.ItemsSource = new[]
                {
                    new KeyValuePair<AppThemeKind, string>(AppThemeKind.Dark, "Dark"),
                    new KeyValuePair<AppThemeKind, string>(AppThemeKind.Light, "Light"),
                    new KeyValuePair<AppThemeKind, string>(AppThemeKind.ClassicIse, "Classic ISE")
                };
                ThemeCombo.DisplayMemberPath = "Value";
                ThemeCombo.SelectedValuePath = "Key";
                ThemeCombo.SelectedValue = _settings.Theme;

                VariablesToggle.IsChecked = _settings.ShowVariableExplorer;
                CommandsToggle.IsChecked = _settings.ShowCommandExplorer;
                ConsolePaneControl.SetFontSize(_settings.ConsoleFontSize);
            }
            finally
            {
                _updatingSelectors = false;
            }
        }

        private void InitializeElevationUi()
        {
            bool isAdmin = ElevationService.IsAdministrator();
            AdminBadge.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
            RestartAdminButton.Visibility = isAdmin ? Visibility.Collapsed : Visibility.Visible;
            Title = isAdmin ? "PsPad [Administrator]" : "PsPad";
        }

        private void RegisterKeyboardShortcuts()
        {
            void Bind(Key key, ModifierKeys mods, ExecutedRoutedEventHandler handler)
            {
                var cmd = new RoutedCommand();
                cmd.InputGestures.Add(new KeyGesture(key, mods));
                CommandBindings.Add(new CommandBinding(cmd, handler));
            }

            Bind(Key.F5, ModifierKeys.None, (_, _) => RunScript_Click(this, new RoutedEventArgs()));
            Bind(Key.F8, ModifierKeys.None, (_, _) => RunSelection_Click(this, new RoutedEventArgs()));
            Bind(Key.F5, ModifierKeys.Shift, (_, _) => StopExecution_Click(this, new RoutedEventArgs()));
            Bind(Key.L, ModifierKeys.Control, (_, _) => ClearConsole());
            Bind(Key.N, ModifierKeys.Control, (_, _) => NewTab_Click(this, new RoutedEventArgs()));
            Bind(Key.W, ModifierKeys.Control, (_, _) => { if (_activeTab != null) CloseTab(_activeTab); });
            Bind(Key.S, ModifierKeys.Control, (_, _) => SaveFile_Click(this, new RoutedEventArgs()));
            Bind(Key.O, ModifierKeys.Control, (_, _) => OpenFile_Click(this, new RoutedEventArgs()));
            Bind(Key.J, ModifierKeys.Control, (_, _) => OpenSnippetsDialog());
        }

        private void WirePanelEvents()
        {
            ConsolePaneControl.CommandSubmitted += async cmd =>
            {
                if (_activeTab != null)
                {
                    await ExecuteInTabAsync(_activeTab, cmd, isConsoleCommand: true);
                }
            };
            ConsolePaneControl.ClearRequested += ClearConsole;
            ConsolePaneControl.CompletePromptAsync = async (text, caret) =>
            {
                if (_activeTab?.Worker == null || !_activeTab.Worker.IsReady)
                {
                    return null;
                }
                return await _activeTab.Worker.CompleteAsync(text, caret);
            };

            VariableExplorer.RefreshRequested += async includeAuto => await RefreshVariablesAsync(includeAuto);
            VariableExplorer.InsertTextRequested += text => PostToMonaco(new { type = "insertText", text });
            VariableExplorer.InspectCommandRequested += async cmd =>
            {
                if (_activeTab != null)
                {
                    await ExecuteInTabAsync(_activeTab, cmd, isConsoleCommand: true);
                }
            };

            CommandExplorer.RefreshRequested += async force => await RefreshCommandsAsync(force);
            CommandExplorer.InsertTextRequested += text => PostToMonaco(new { type = "insertText", text });
            CommandExplorer.RunHelpRequested += async cmd =>
            {
                if (_activeTab != null)
                {
                    await ExecuteInTabAsync(_activeTab, cmd, isConsoleCommand: true);
                }
            };
            CommandExplorer.FetchDetailAsync = async name =>
            {
                if (_activeTab?.Worker == null || !_activeTab.Worker.IsReady)
                {
                    return null;
                }
                return await _activeTab.Worker.GetCommandDetailAsync(name);
            };
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            RestoreWorkspaceAndArgs();
            await InitializeWebViewAsync();
        }

        private async Task InitializeWebViewAsync()
        {
            try
            {
                var userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "PsPad", "WebView2");
                Directory.CreateDirectory(userDataFolder);

                var env = await CoreWebView2Environment.CreateAsync(null, userDataFolder);
                await MonacoWebView.EnsureCoreWebView2Async(env);

                var monacoDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Monaco");
                MonacoWebView.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    "pspad.local",
                    monacoDir,
                    CoreWebView2HostResourceAccessKind.Allow);

                MonacoWebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                MonacoWebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                MonacoWebView.CoreWebView2.WebMessageReceived += CoreWebView2_WebMessageReceived;
                MonacoWebView.CoreWebView2.Navigate("https://pspad.local/index.html");
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    this,
                    $"Failed to initialize WebView2 Monaco editor:\n{ex.Message}",
                    "PsPad Initialization Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void CoreWebView2_WebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            JsonNode? node;
            try
            {
                node = JsonNode.Parse(e.WebMessageAsJson);
            }
            catch
            {
                return;
            }

            if (node == null) return;
            var msgType = node["type"]?.GetValue<string>();

            switch (msgType)
            {
                case "editorReady":
                {
                    _editorReady = true;
                    PostToMonaco(new { type = "setTheme", theme = ThemeManager.GetMonacoThemeName(_settings.Theme) });
                    PostToMonaco(new { type = "setFontSize", fontSize = _settings.EditorFontSize });
                    PushSnippetsToMonaco();
                    if (_activeTab != null)
                    {
                        PostToMonaco(new { type = "openTab", tabId = _activeTab.Id, content = _activeTab.Content });
                        ScheduleDiagnostics();
                    }
                    break;
                }
                case "contentChanged":
                {
                    var tabId = node["tabId"]?.GetValue<string>();
                    var content = node["content"]?.GetValue<string>() ?? string.Empty;
                    var tab = Tabs.FirstOrDefault(t => t.Id == tabId);
                    if (tab != null)
                    {
                        tab.Content = content;
                        ScheduleWorkspaceSave();
                        if (tab == _activeTab)
                        {
                            ScheduleDiagnostics();
                        }
                    }
                    break;
                }
                case "cursorChanged":
                {
                    int line = node["line"]?.GetValue<int>() ?? 1;
                    int col = node["column"]?.GetValue<int>() ?? 1;
                    StatusCursorText.Text = $"Ln {line}, Col {col}";
                    break;
                }
                case "action":
                {
                    var action = node["action"]?.GetValue<string>();
                    HandleMonacoAction(action);
                    break;
                }
                case "rpcRequest":
                {
                    var id = node["id"]?.GetValue<string>() ?? string.Empty;
                    var method = node["method"]?.GetValue<string>() ?? string.Empty;
                    var parameters = node["params"];
                    await HandleMonacoRpcAsync(id, method, parameters);
                    break;
                }
            }
        }

        private void HandleMonacoAction(string? action)
        {
            switch (action)
            {
                case "runScript": RunScript_Click(this, new RoutedEventArgs()); break;
                case "runSelection": RunSelection_Click(this, new RoutedEventArgs()); break;
                case "stopExecution": StopExecution_Click(this, new RoutedEventArgs()); break;
                case "clearConsole": ClearConsole(); break;
                case "newTab": NewTab_Click(this, new RoutedEventArgs()); break;
                case "closeTab": if (_activeTab != null) CloseTab(_activeTab); break;
                case "saveTab": SaveFile_Click(this, new RoutedEventArgs()); break;
                case "openFile": OpenFile_Click(this, new RoutedEventArgs()); break;
                case "openSnippets": OpenSnippetsDialog(); break;
            }
        }

        private async Task HandleMonacoRpcAsync(string id, string method, JsonNode? parameters)
        {
            var tabId = parameters?["tabId"]?.GetValue<string>();
            var tab = Tabs.FirstOrDefault(t => t.Id == tabId) ?? _activeTab;
            var worker = tab?.Worker;

            if (worker == null || !worker.IsReady)
            {
                PostToMonaco(new { type = "rpcResponse", id, result = (object?)null });
                return;
            }

            try
            {
                object? result = null;
                switch (method)
                {
                    case "complete":
                    {
                        var script = parameters?["script"]?.GetValue<string>() ?? string.Empty;
                        var offset = parameters?["cursorOffset"]?.GetValue<int>() ?? 0;
                        result = await worker.CompleteAsync(script, offset);
                        break;
                    }
                    case "hover":
                    {
                        var script = parameters?["script"]?.GetValue<string>() ?? string.Empty;
                        var line = parameters?["line"]?.GetValue<int>() ?? 1;
                        var col = parameters?["column"]?.GetValue<int>() ?? 1;
                        var offset = parameters?["cursorOffset"]?.GetValue<int>() ?? 0;
                        result = await worker.GetHoverAsync(script, line, col, offset);
                        break;
                    }
                    case "signatureHelp":
                    {
                        var script = parameters?["script"]?.GetValue<string>() ?? string.Empty;
                        var offset = parameters?["cursorOffset"]?.GetValue<int>() ?? 0;
                        result = await worker.GetSignatureHelpAsync(script, offset);
                        break;
                    }
                    case "format":
                    {
                        var script = parameters?["script"]?.GetValue<string>() ?? string.Empty;
                        result = await worker.FormatAsync(script);
                        break;
                    }
                }

                PostToMonaco(new { type = "rpcResponse", id, result });
            }
            catch (Exception ex)
            {
                PostToMonaco(new { type = "rpcResponse", id, error = ex.Message });
            }
        }

        private void PostToMonaco(object payload)
        {
            if (!_editorReady && MonacoWebView.CoreWebView2 == null)
            {
                return;
            }

            try
            {
                var json = JsonSerializer.Serialize(payload, WebJsonOptions);
                MonacoWebView.CoreWebView2?.PostWebMessageAsJson(json);
            }
            catch
            {
                // Ignore if WebView2 not ready yet
            }
        }

        private void RestoreWorkspaceAndArgs()
        {
            var saved = _workspaceService.Load();
            _nextScratchNumber = Math.Max(1, saved.NextScratchNumber);

            foreach (var st in saved.Tabs)
            {
                var tab = new TabSessionViewModel(
                    string.IsNullOrEmpty(st.Id) ? Guid.NewGuid().ToString("N") : st.Id,
                    st.Title,
                    st.FilePath,
                    st.Content,
                    ResolveAvailableRuntime(st.Runtime));
                Tabs.Add(tab);
                _ = StartWorkerForTabAsync(tab);
            }

            // Open any .ps1 files passed on command line
            TabSessionViewModel? argTab = null;
            foreach (var arg in _startupArgs)
            {
                if (!string.IsNullOrWhiteSpace(arg) && File.Exists(arg))
                {
                    argTab = OpenFileInTab(arg);
                }
            }

            if (Tabs.Count == 0)
            {
                var first = CreateScratchTab("# PowerShell Scratchpad — press F5 to run script, F8 to run line/selection\r\n");
                SelectTab(first);
            }
            else if (argTab != null)
            {
                SelectTab(argTab);
            }
            else
            {
                var target = Tabs.FirstOrDefault(t => t.Id == saved.ActiveTabId) ?? Tabs[0];
                SelectTab(target);
            }
        }

        private PowerShellRuntimeKind ResolveAvailableRuntime(PowerShellRuntimeKind preferred)
        {
            var match = _runtimes.FirstOrDefault(r => r.Kind == preferred && r.IsAvailable);
            if (match != null) return match.Kind;
            var fallback = _runtimes.FirstOrDefault(r => r.IsAvailable);
            return fallback?.Kind ?? preferred;
        }

        private TabSessionViewModel CreateScratchTab(string initialContent = "")
        {
            var title = $"Scratch {_nextScratchNumber++}";
            var runtime = ResolveAvailableRuntime(_settings.DefaultRuntime);
            var tab = new TabSessionViewModel(Guid.NewGuid().ToString("N"), title, null, initialContent, runtime);
            Tabs.Add(tab);
            _ = StartWorkerForTabAsync(tab);
            ScheduleWorkspaceSave();
            return tab;
        }

        private TabSessionViewModel OpenFileInTab(string filePath)
        {
            var existing = Tabs.FirstOrDefault(t =>
                !string.IsNullOrEmpty(t.FilePath) &&
                string.Equals(Path.GetFullPath(t.FilePath), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                return existing;
            }

            var content = File.ReadAllText(filePath);
            var runtime = ResolveAvailableRuntime(_settings.DefaultRuntime);
            var tab = new TabSessionViewModel(
                Guid.NewGuid().ToString("N"),
                Path.GetFileName(filePath),
                filePath,
                content,
                runtime);
            Tabs.Add(tab);
            _ = StartWorkerForTabAsync(tab);
            ScheduleWorkspaceSave();
            return tab;
        }

        private void SelectTab(TabSessionViewModel tab)
        {
            if (_activeTab != null)
            {
                _activeTab.IsSelected = false;
            }

            _activeTab = tab;
            tab.IsSelected = true;

            ConsolePaneControl.LoadTab(tab);
            UpdateToolbarAndStatus(tab);

            if (_editorReady)
            {
                PostToMonaco(new { type = "openTab", tabId = tab.Id, content = tab.Content });
                ScheduleDiagnostics();
            }

            if (_settings.ShowVariableExplorer)
            {
                _ = RefreshVariablesAsync(VariableExplorer.IncludeAutomatic);
            }
            if (_settings.ShowCommandExplorer)
            {
                _ = RefreshCommandsAsync(forceRefresh: false);
            }

            ScheduleWorkspaceSave();
        }

        private void CloseTab(TabSessionViewModel tab)
        {
            int idx = Tabs.IndexOf(tab);
            if (idx < 0) return;

            bool wasActive = _activeTab == tab;
            Tabs.RemoveAt(idx);
            PostToMonaco(new { type = "closeTab", tabId = tab.Id });
            tab.Dispose();

            if (Tabs.Count == 0)
            {
                var fresh = CreateScratchTab();
                SelectTab(fresh);
            }
            else if (wasActive)
            {
                var nextIdx = Math.Min(idx, Tabs.Count - 1);
                SelectTab(Tabs[nextIdx]);
            }

            ScheduleWorkspaceSave();
        }

        private async Task StartWorkerForTabAsync(TabSessionViewModel tab)
        {
            tab.Dispose();
            tab.IsStarting = true;
            tab.IsRunning = false;
            tab.StatusText = "Starting session...";

            var descriptor = _runtimes.FirstOrDefault(r => r.Kind == tab.Runtime);
            if (descriptor == null || !descriptor.IsAvailable)
            {
                tab.IsStarting = false;
                tab.StatusText = $"{tab.RuntimeBadge} unavailable";
                ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                {
                    Stream = "error",
                    Text = $"PowerShell executable for {tab.RuntimeBadge} was not found on this machine.",
                    AppendNewLine = true
                });
                UpdateToolbarAndStatus(tab);
                return;
            }

            var initialDir = !string.IsNullOrEmpty(tab.FilePath)
                ? Path.GetDirectoryName(tab.FilePath)
                : _settings.StartupDirectory;

            var client = new PowerShellWorkerClient(descriptor.ExecutablePath, _settings.LoadProfile, initialDir);
            tab.Worker = client;

            client.OutputReceived += evt => Dispatcher.BeginInvoke(() =>
            {
                ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                {
                    Stream = evt.Stream,
                    Text = evt.Text,
                    ForegroundColor = evt.ForegroundColor,
                    BackgroundColor = evt.BackgroundColor,
                    AppendNewLine = evt.AppendNewLine
                });
            });

            client.ProgressReceived += evt => Dispatcher.BeginInvoke(() =>
            {
                ConsolePaneControl.UpdateProgress(tab, evt);
            });

            client.ExecutionStateChanged += evt => Dispatcher.BeginInvoke(async () =>
            {
                tab.IsRunning = evt.IsRunning;
                if (!string.IsNullOrEmpty(evt.CurrentDirectory))
                {
                    tab.CurrentDirectory = evt.CurrentDirectory;
                }

                tab.StatusText = evt.IsRunning
                    ? "Running..."
                    : (evt.ExitSuccess ? $"Ready ({evt.DurationMs} ms)" : $"Completed with errors ({evt.DurationMs} ms)");

                if (tab == _activeTab)
                {
                    ConsolePaneControl.UpdatePromptInfo(tab);
                    UpdateToolbarAndStatus(tab);
                }

                if (!evt.IsRunning && tab == _activeTab && _settings.ShowVariableExplorer)
                {
                    await RefreshVariablesAsync(VariableExplorer.IncludeAutomatic);
                }
            });

            client.PromptRequested += evt => Dispatcher.BeginInvoke(async () =>
            {
                var dlg = new InteractivePromptDialog(evt) { Owner = this };
                dlg.ShowDialog();
                await client.SendPromptResponseAsync(dlg.ResultMessage);
            });

            client.WorkerExited += msg => Dispatcher.BeginInvoke(() =>
            {
                if (tab.Worker != client) return;
                tab.IsRunning = false;
                tab.IsStarting = false;
                tab.StatusText = "Session exited";
                ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                {
                    Stream = "warning",
                    Text = $"[{msg}] Click 'Reset Session' to restart.",
                    AppendNewLine = true
                });
                if (tab == _activeTab)
                {
                    UpdateToolbarAndStatus(tab);
                }
            });

            UpdateToolbarAndStatus(tab);

            try
            {
                var ready = await client.StartAsync();
                tab.IsStarting = false;
                tab.PSVersion = ready.PSVersion;
                tab.PSEdition = ready.Edition;
                tab.CurrentDirectory = ready.CurrentDirectory;
                tab.HasScriptAnalyzer = ready.HasScriptAnalyzer;
                tab.StatusText = "Ready";

                if (!string.IsNullOrEmpty(ready.ProfileError))
                {
                    ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                    {
                        Stream = "warning",
                        Text = $"$PROFILE load warning: {ready.ProfileError}",
                        AppendNewLine = true
                    });
                }

                if (tab == _activeTab)
                {
                    ConsolePaneControl.UpdatePromptInfo(tab);
                    UpdateToolbarAndStatus(tab);
                    ScheduleDiagnostics();
                    if (_settings.ShowVariableExplorer)
                    {
                        await RefreshVariablesAsync(VariableExplorer.IncludeAutomatic);
                    }
                    if (_settings.ShowCommandExplorer)
                    {
                        await RefreshCommandsAsync(forceRefresh: false);
                    }
                }
            }
            catch (Exception ex)
            {
                tab.IsStarting = false;
                tab.StatusText = "Failed to start";
                ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                {
                    Stream = "error",
                    Text = $"Failed to start {descriptor.DisplayName}: {ex.Message}",
                    AppendNewLine = true
                });
                if (tab == _activeTab)
                {
                    UpdateToolbarAndStatus(tab);
                }
            }
        }

        private void UpdateToolbarAndStatus(TabSessionViewModel tab)
        {
            if (tab != _activeTab) return;

            _updatingSelectors = true;
            try
            {
                RuntimeSelectorCombo.SelectedItem = _runtimes.FirstOrDefault(r => r.Kind == tab.Runtime);
            }
            finally
            {
                _updatingSelectors = false;
            }

            RunButton.IsEnabled = !tab.IsRunning && !tab.IsStarting;
            RunSelectionButton.IsEnabled = !tab.IsRunning && !tab.IsStarting;
            StopButton.IsEnabled = tab.IsRunning;

            StatusRuntimeText.Text = string.IsNullOrEmpty(tab.PSVersion)
                ? tab.RuntimeBadge
                : $"{tab.RuntimeBadge} (v{tab.PSVersion} {tab.PSEdition})";
            StatusStateText.Text = tab.StatusText;
            StatusCwdText.Text = string.IsNullOrEmpty(tab.CurrentDirectory) ? string.Empty : tab.CurrentDirectory;
            StatusAnalyzerText.Text = tab.HasScriptAnalyzer
                ? (_settings.EnableScriptAnalyzer ? "PSScriptAnalyzer: On" : "PSScriptAnalyzer: Off")
                : "PSScriptAnalyzer: Not installed (AST + Built-in Formatter)";
        }

        private async Task ExecuteInTabAsync(TabSessionViewModel tab, string script, bool isConsoleCommand)
        {
            if (string.IsNullOrWhiteSpace(script))
            {
                return;
            }

            if (tab.Worker == null || !tab.Worker.IsReady)
            {
                ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                {
                    Stream = "warning",
                    Text = "Session is still starting or unavailable. Please wait or click Reset Session.",
                    AppendNewLine = true
                });
                return;
            }

            if (tab.IsRunning)
            {
                ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                {
                    Stream = "warning",
                    Text = "A script is already running in this tab. Click Stop or wait for completion.",
                    AppendNewLine = true
                });
                return;
            }

            if (isConsoleCommand)
            {
                var cwd = string.IsNullOrEmpty(tab.CurrentDirectory) ? "~" : tab.CurrentDirectory;
                ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                {
                    Stream = "prompt",
                    Text = $"PS {cwd}> {script}",
                    AppendNewLine = true
                });
            }
            else
            {
                ConsolePaneControl.AppendChunk(tab, new ConsoleChunk
                {
                    Stream = "information",
                    Text = $"--- Running {tab.Title} ({tab.RuntimeBadge}) ---",
                    AppendNewLine = true
                });
            }

            int cols = ConsolePaneControl.EstimateColumns();
            await tab.Worker.ExecuteAsync(script, cols, isConsoleCommand);
        }

        private async Task<string> GetEditorTextAsync(string fn)
        {
            if (!_editorReady || MonacoWebView.CoreWebView2 == null)
            {
                return _activeTab?.Content ?? string.Empty;
            }

            try
            {
                var json = await MonacoWebView.ExecuteScriptAsync(fn);
                return JsonSerializer.Deserialize<string>(json) ?? string.Empty;
            }
            catch
            {
                return _activeTab?.Content ?? string.Empty;
            }
        }

        private void ScheduleDiagnostics()
        {
            _diagnosticsTimer.Stop();
            _diagnosticsTimer.Start();
        }

        private async Task RefreshDiagnosticsForActiveTabAsync()
        {
            var tab = _activeTab;
            if (tab?.Worker == null || !tab.Worker.IsReady)
            {
                return;
            }

            _diagnosticsCts?.Cancel();
            _diagnosticsCts = new CancellationTokenSource();
            var ct = _diagnosticsCts.Token;

            try
            {
                var resp = await tab.Worker.GetDiagnosticsAsync(tab.Content, _settings.EnableScriptAnalyzer, ct);
                if (resp != null && !ct.IsCancellationRequested && tab == _activeTab)
                {
                    PostToMonaco(new { type = "setMarkers", tabId = tab.Id, items = resp.Items });
                }
            }
            catch
            {
                // Cancelled or worker restarting
            }
        }

        private async Task RefreshVariablesAsync(bool includeAutomatic)
        {
            var tab = _activeTab;
            if (tab?.Worker == null || !tab.Worker.IsReady)
            {
                VariableExplorer.Clear();
                return;
            }

            var resp = await tab.Worker.GetVariablesAsync(includeAutomatic);
            if (resp != null && tab == _activeTab)
            {
                VariableExplorer.SetVariables(resp.Variables);
            }
        }

        private async Task RefreshCommandsAsync(bool forceRefresh)
        {
            var tab = _activeTab;
            if (tab?.Worker == null || !tab.Worker.IsReady)
            {
                CommandExplorer.Clear();
                return;
            }

            var resp = await tab.Worker.GetCommandsAsync(forceRefresh: forceRefresh);
            if (resp != null && tab == _activeTab)
            {
                CommandExplorer.SetCommands(resp);
            }
        }

        private void ScheduleWorkspaceSave()
        {
            _workspaceSaveTimer.Stop();
            _workspaceSaveTimer.Start();
        }

        private void SaveWorkspaceNow()
        {
            try
            {
                var state = new WorkspaceState
                {
                    ActiveTabId = _activeTab?.Id,
                    NextScratchNumber = _nextScratchNumber,
                    Tabs = Tabs.Select(t => new SavedTabState
                    {
                        Id = t.Id,
                        Title = t.Title,
                        FilePath = t.FilePath,
                        Content = t.Content,
                        Runtime = t.Runtime
                    }).ToList()
                };
                _workspaceService.Save(state);
            }
            catch
            {
                // Ignore transient save errors
            }
        }

        private void ClearConsole()
        {
            ConsolePaneControl.ClearActive();
        }

        private void ApplyLayoutMode(LayoutMode mode)
        {
            _settings.Layout = mode;

            switch (mode)
            {
                case LayoutMode.TopBottom:
                    RowEditor.Height = new GridLength(1, GridUnitType.Star);
                    RowSplitter.Height = new GridLength(5);
                    RowConsole.Height = new GridLength(280);
                    RowConsole.MinHeight = 100;
                    ColEditor.Width = new GridLength(1, GridUnitType.Star);
                    ColSplitter.Width = new GridLength(0);
                    ColConsole.Width = new GridLength(0);

                    Grid.SetRow(MonacoWebView, 0);
                    Grid.SetColumn(MonacoWebView, 0);
                    Grid.SetRow(WorkspaceSplitter, 1);
                    Grid.SetColumn(WorkspaceSplitter, 0);
                    WorkspaceSplitter.Visibility = Visibility.Visible;
                    WorkspaceSplitter.HorizontalAlignment = HorizontalAlignment.Stretch;
                    WorkspaceSplitter.VerticalAlignment = VerticalAlignment.Stretch;
                    Grid.SetRow(ConsolePaneControl, 2);
                    Grid.SetColumn(ConsolePaneControl, 0);
                    ConsolePaneControl.Visibility = Visibility.Visible;
                    MonacoWebView.Visibility = Visibility.Visible;
                    break;

                case LayoutMode.SideBySide:
                    RowEditor.Height = new GridLength(1, GridUnitType.Star);
                    RowSplitter.Height = new GridLength(0);
                    RowConsole.Height = new GridLength(0);
                    RowConsole.MinHeight = 0;
                    ColEditor.Width = new GridLength(1, GridUnitType.Star);
                    ColSplitter.Width = new GridLength(5);
                    ColConsole.Width = new GridLength(1, GridUnitType.Star);

                    Grid.SetRow(MonacoWebView, 0);
                    Grid.SetColumn(MonacoWebView, 0);
                    Grid.SetRow(WorkspaceSplitter, 0);
                    Grid.SetColumn(WorkspaceSplitter, 1);
                    WorkspaceSplitter.Visibility = Visibility.Visible;
                    WorkspaceSplitter.HorizontalAlignment = HorizontalAlignment.Stretch;
                    WorkspaceSplitter.VerticalAlignment = VerticalAlignment.Stretch;
                    Grid.SetRow(ConsolePaneControl, 0);
                    Grid.SetColumn(ConsolePaneControl, 2);
                    ConsolePaneControl.Visibility = Visibility.Visible;
                    MonacoWebView.Visibility = Visibility.Visible;
                    break;

                case LayoutMode.EditorOnly:
                    RowEditor.Height = new GridLength(1, GridUnitType.Star);
                    RowSplitter.Height = new GridLength(0);
                    RowConsole.Height = new GridLength(0);
                    RowConsole.MinHeight = 0;
                    ColEditor.Width = new GridLength(1, GridUnitType.Star);
                    ColSplitter.Width = new GridLength(0);
                    ColConsole.Width = new GridLength(0);

                    Grid.SetRow(MonacoWebView, 0);
                    Grid.SetColumn(MonacoWebView, 0);
                    MonacoWebView.Visibility = Visibility.Visible;
                    WorkspaceSplitter.Visibility = Visibility.Collapsed;
                    ConsolePaneControl.Visibility = Visibility.Collapsed;
                    break;

                case LayoutMode.ConsoleOnly:
                    RowEditor.Height = new GridLength(0);
                    RowEditor.MinHeight = 0;
                    RowSplitter.Height = new GridLength(0);
                    RowConsole.Height = new GridLength(1, GridUnitType.Star);
                    ColEditor.Width = new GridLength(1, GridUnitType.Star);
                    ColSplitter.Width = new GridLength(0);
                    ColConsole.Width = new GridLength(0);

                    MonacoWebView.Visibility = Visibility.Collapsed;
                    WorkspaceSplitter.Visibility = Visibility.Collapsed;
                    Grid.SetRow(ConsolePaneControl, 2);
                    Grid.SetColumn(ConsolePaneControl, 0);
                    ConsolePaneControl.Visibility = Visibility.Visible;
                    break;
            }
        }

        private void ApplyExplorerVisibility()
        {
            bool showVars = VariablesToggle.IsChecked == true;
            bool showCmds = CommandsToggle.IsChecked == true;
            _settings.ShowVariableExplorer = showVars;
            _settings.ShowCommandExplorer = showCmds;

            bool any = showVars || showCmds;
            ExplorerSidebar.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            SidebarSplitter.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
            SidebarSplitterColumn.Width = any ? new GridLength(5) : new GridLength(0);
            SidebarColumn.Width = any ? new GridLength(320) : new GridLength(0);

            VariablesTabItem.Visibility = showVars ? Visibility.Visible : Visibility.Collapsed;
            CommandsTabItem.Visibility = showCmds ? Visibility.Visible : Visibility.Collapsed;

            if (showVars && !showCmds) ExplorerTabs.SelectedItem = VariablesTabItem;
            else if (showCmds && !showVars) ExplorerTabs.SelectedItem = CommandsTabItem;
        }

        // --- UI Event Handlers ---

        private void NewTab_Click(object sender, RoutedEventArgs e)
        {
            var tab = CreateScratchTab();
            SelectTab(tab);
        }

        private void OpenFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Filter = "PowerShell Scripts (*.ps1;*.psm1;*.psd1)|*.ps1;*.psm1;*.psd1|All Files (*.*)|*.*",
                Title = "Open PowerShell Script"
            };
            if (dlg.ShowDialog(this) == true)
            {
                var tab = OpenFileInTab(dlg.FileName);
                SelectTab(tab);
            }
        }

        private async void SaveFile_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            var content = await GetEditorTextAsync("window.pspadApi.getTabContent()");
            _activeTab.Content = content;

            if (string.IsNullOrEmpty(_activeTab.FilePath))
            {
                SaveAsFile_Click(sender, e);
                return;
            }

            File.WriteAllText(_activeTab.FilePath, content);
            SaveWorkspaceNow();
        }

        private async void SaveAsFile_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            var content = await GetEditorTextAsync("window.pspadApi.getTabContent()");
            _activeTab.Content = content;

            var dlg = new SaveFileDialog
            {
                Filter = "PowerShell Script (*.ps1)|*.ps1|All Files (*.*)|*.*",
                FileName = string.IsNullOrEmpty(_activeTab.FilePath) ? _activeTab.Title + ".ps1" : Path.GetFileName(_activeTab.FilePath)
            };
            if (dlg.ShowDialog(this) == true)
            {
                _activeTab.FilePath = dlg.FileName;
                File.WriteAllText(dlg.FileName, content);
                SaveWorkspaceNow();
            }
        }

        private async void RunScript_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            var script = await GetEditorTextAsync("window.pspadApi.getTabContent()");
            _activeTab.Content = script;
            await ExecuteInTabAsync(_activeTab, script, isConsoleCommand: false);
        }

        private async void RunSelection_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            var snippet = await GetEditorTextAsync("window.pspadApi.getSelectionOrCurrentLine()");
            await ExecuteInTabAsync(_activeTab, snippet, isConsoleCommand: false);
        }

        private async void StopExecution_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab?.Worker != null)
            {
                await _activeTab.Worker.StopAsync();
            }
        }

        private void ResetSession_Click(object sender, RoutedEventArgs e)
        {
            if (_activeTab == null) return;
            ConsolePaneControl.AppendChunk(_activeTab, new ConsoleChunk
            {
                Stream = "information",
                Text = "--- Session Reset ---",
                AppendNewLine = true
            });
            _ = StartWorkerForTabAsync(_activeTab);
        }

        private void RuntimeSelectorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingSelectors || _activeTab == null) return;
            if (RuntimeSelectorCombo.SelectedItem is RuntimeDescriptor desc && desc.Kind != _activeTab.Runtime)
            {
                if (!desc.IsAvailable)
                {
                    MessageBox.Show(this, $"{desc.DisplayName} was not found on this machine.", "Runtime Unavailable", MessageBoxButton.OK, MessageBoxImage.Warning);
                    UpdateToolbarAndStatus(_activeTab);
                    return;
                }

                _activeTab.Runtime = desc.Kind;
                ConsolePaneControl.AppendChunk(_activeTab, new ConsoleChunk
                {
                    Stream = "information",
                    Text = $"--- Switched runtime to {desc.DisplayName} ---",
                    AppendNewLine = true
                });
                ScheduleWorkspaceSave();
                _ = StartWorkerForTabAsync(_activeTab);
            }
        }

        private void FormatDocument_Click(object sender, RoutedEventArgs e)
        {
            PostToMonaco(new { type = "formatDocument" });
        }

        private void Snippets_Click(object sender, RoutedEventArgs e)
        {
            OpenSnippetsDialog();
        }

        private void PushSnippetsToMonaco()
        {
            PostToMonaco(new { type = "setSnippets", snippets = _snippetService.GetAllSnippets() });
        }

        private void OpenSnippetsDialog()
        {
            var dlg = new SnippetPickerDialog(_snippetService) { Owner = this };
            var accepted = dlg.ShowDialog() == true;
            if (dlg.SnippetsModified)
            {
                PushSnippetsToMonaco();
            }
            if (accepted && dlg.SelectedSnippet != null)
            {
                PostToMonaco(new { type = "insertSnippet", body = dlg.SelectedSnippet.Body });
            }
        }

        private void LayoutCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingSelectors) return;
            if (LayoutCombo.SelectedValue is LayoutMode mode)
            {
                ApplyLayoutMode(mode);
                _settingsService.Save(_settings);
            }
        }

        private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingSelectors) return;
            if (ThemeCombo.SelectedValue is AppThemeKind theme)
            {
                _settings.Theme = theme;
                ThemeManager.ApplyTheme(theme);
                PostToMonaco(new { type = "setTheme", theme = ThemeManager.GetMonacoThemeName(theme) });
                _settingsService.Save(_settings);
            }
        }

        private async void SidebarToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_updatingSelectors) return;
            ApplyExplorerVisibility();
            _settingsService.Save(_settings);

            if (sender == VariablesToggle && VariablesToggle.IsChecked == true)
            {
                ExplorerTabs.SelectedItem = VariablesTabItem;
                await RefreshVariablesAsync(VariableExplorer.IncludeAutomatic);
            }
            else if (sender == CommandsToggle && CommandsToggle.IsChecked == true)
            {
                ExplorerTabs.SelectedItem = CommandsTabItem;
                await RefreshCommandsAsync(forceRefresh: false);
            }
        }

        private void RestartAsAdmin_Click(object sender, RoutedEventArgs e)
        {
            SaveWorkspaceNow();
            _settingsService.Save(_settings);
            if (ElevationService.TryRestartAsAdministrator())
            {
                Application.Current.Shutdown();
            }
        }

        private void Settings_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SettingsDialog(_settings) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                _settings = dlg.UpdatedSettings;
                _settingsService.Save(_settings);

                _updatingSelectors = true;
                try
                {
                    ThemeCombo.SelectedValue = _settings.Theme;
                }
                finally
                {
                    _updatingSelectors = false;
                }

                ThemeManager.ApplyTheme(_settings.Theme);
                PostToMonaco(new { type = "setTheme", theme = ThemeManager.GetMonacoThemeName(_settings.Theme) });
                PostToMonaco(new { type = "setFontSize", fontSize = _settings.EditorFontSize });
                ConsolePaneControl.SetFontSize(_settings.ConsoleFontSize);
                if (_activeTab != null)
                {
                    UpdateToolbarAndStatus(_activeTab);
                    ScheduleDiagnostics();
                }
            }
        }

        private void TabPill_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is TabSessionViewModel tab)
            {
                SelectTab(tab);
            }
        }

        private void CloseTabButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is TabSessionViewModel tab)
            {
                CloseTab(tab);
            }
        }

        private async void StatusCwdText_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_activeTab?.Worker == null || !_activeTab.Worker.IsReady) return;
            var dlg = new OpenFolderDialog
            {
                Title = "Select Working Directory",
                InitialDirectory = Directory.Exists(_activeTab.CurrentDirectory) ? _activeTab.CurrentDirectory : _settings.StartupDirectory
            };
            if (dlg.ShowDialog(this) == true)
            {
                var escaped = dlg.FolderName.Replace("'", "''");
                await ExecuteInTabAsync(_activeTab, $"Set-Location -LiteralPath '{escaped}'", isConsoleCommand: true);
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
            {
                TabSessionViewModel? last = null;
                foreach (var file in files)
                {
                    if (File.Exists(file))
                    {
                        last = OpenFileInTab(file);
                    }
                }
                if (last != null)
                {
                    SelectTab(last);
                }
            }
        }

        private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            _workspaceSaveTimer.Stop();
            SaveWorkspaceNow();
            _settingsService.Save(_settings);

            foreach (var tab in Tabs.ToList())
            {
                tab.Dispose();
            }
        }
    }
}
