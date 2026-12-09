using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PsPad.App.Models;
using PsPad.App.Services;
using PsPad.App.ViewModels;
using PsPad.Protocol;

namespace PsPad.App.Controls
{
    public partial class ConsolePane : UserControl
    {
        private const int MaxParagraphs = 4000;

        private readonly ConcurrentQueue<ConsoleChunk> _pendingChunks = new ConcurrentQueue<ConsoleChunk>();
        private readonly DispatcherTimer _flushTimer;

        private TabSessionViewModel? _activeTab;
        private Paragraph? _currentParagraph;
        private bool _startNewParagraphNext = true;
        private int _historyIndex = -1;
        private string _historyDraft = string.Empty;

        // Tab-completion state for prompt
        private CompleteResponse? _activeCompletion;
        private int _completionIndex = -1;
        private string _completionOriginalText = string.Empty;

        public event Action<string>? CommandSubmitted;
        public event Action? ClearRequested;
        public Func<string, int, Task<CompleteResponse?>>? CompletePromptAsync;

        public ConsolePane()
        {
            InitializeComponent();
            _flushTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(30)
            };
            _flushTimer.Tick += (_, _) => FlushPendingChunks();
            _flushTimer.Start();
        }

        public void SetFontSize(int size)
        {
            var clamped = Math.Max(9, Math.Min(32, size));
            ConsoleOutputBox.FontSize = clamped;
            PromptLabel.FontSize = clamped;
            CommandInputBox.FontSize = clamped;
        }

        public int EstimateColumns()
        {
            var width = ConsoleOutputBox.ActualWidth;
            if (width <= 20)
            {
                return 120;
            }
            var charWidth = Math.Max(6.0, ConsoleOutputBox.FontSize * 0.62);
            return Math.Max(60, Math.Min(300, (int)((width - 24) / charWidth)));
        }

        public void LoadTab(TabSessionViewModel? tab)
        {
            _activeTab = tab;
            while (_pendingChunks.TryDequeue(out _)) { }
            ConsoleOutputBox.Document.Blocks.Clear();
            _currentParagraph = null;
            _startNewParagraphNext = true;
            _historyIndex = -1;
            _historyDraft = string.Empty;
            _activeCompletion = null;

            if (tab == null)
            {
                PromptLabel.Text = "PS >";
                RuntimeHeaderText.Text = string.Empty;
                return;
            }

            UpdatePromptInfo(tab);
            if (tab.ConsoleBuffer.Count > 0)
            {
                AppendChunksImmediate(tab.ConsoleBuffer);
            }
        }

        public void UpdatePromptInfo(TabSessionViewModel tab)
        {
            if (_activeTab != tab)
            {
                return;
            }

            var cwd = string.IsNullOrEmpty(tab.CurrentDirectory) ? "~" : tab.CurrentDirectory;
            PromptLabel.Text = $"PS {cwd}>";
            PromptLabel.ToolTip = cwd;
            RuntimeHeaderText.Text = string.IsNullOrEmpty(tab.PSVersion)
                ? $"[{tab.RuntimeBadge}]"
                : $"[{tab.RuntimeBadge} • v{tab.PSVersion}]";
        }

        public void AppendChunk(TabSessionViewModel tab, ConsoleChunk chunk)
        {
            tab.AppendConsoleChunk(chunk);
            if (_activeTab == tab)
            {
                _pendingChunks.Enqueue(chunk);
            }
        }

        public void UpdateProgress(TabSessionViewModel tab, ProgressEvent progress)
        {
            if (_activeTab != tab)
            {
                return;
            }

            if (progress.Completed)
            {
                ProgressPanel.Visibility = Visibility.Collapsed;
                return;
            }

            ProgressPanel.Visibility = Visibility.Visible;
            ProgressActivityText.Text = progress.Activity;
            ProgressStatusText.Text = string.IsNullOrEmpty(progress.CurrentOperation)
                ? progress.StatusDescription
                : $"{progress.StatusDescription} — {progress.CurrentOperation}";

            if (progress.PercentComplete < 0)
            {
                ProgressBarControl.IsIndeterminate = true;
            }
            else
            {
                ProgressBarControl.IsIndeterminate = false;
                ProgressBarControl.Value = Math.Min(100, Math.Max(0, progress.PercentComplete));
            }
        }

        public void ClearActive()
        {
            while (_pendingChunks.TryDequeue(out _)) { }
            _activeTab?.ConsoleBuffer.Clear();
            ConsoleOutputBox.Document.Blocks.Clear();
            _currentParagraph = null;
            _startNewParagraphNext = true;
        }

        public void FocusPrompt()
        {
            CommandInputBox.Focus();
        }

        private void FlushPendingChunks()
        {
            if (_pendingChunks.IsEmpty)
            {
                return;
            }

            var batch = new List<ConsoleChunk>(128);
            while (batch.Count < 250 && _pendingChunks.TryDequeue(out var chunk))
            {
                batch.Add(chunk);
            }

            if (batch.Count > 0)
            {
                AppendChunksImmediate(batch);
            }
        }

        private void AppendChunksImmediate(IEnumerable<ConsoleChunk> chunks)
        {
            var doc = ConsoleOutputBox.Document;
            foreach (var chunk in chunks)
            {
                var baseFg = ResolveStreamBrush(chunk.Stream, chunk.ForegroundColor);
                var baseBg = ResolveConsoleColorBrush(chunk.BackgroundColor);

                // Normalize CRLF -> LF and split lines so each line gets a paragraph
                var normalized = (chunk.Text ?? string.Empty).Replace("\r\n", "\n").Replace("\r", "\n");
                var lines = normalized.Split('\n');

                for (int i = 0; i < lines.Length; i++)
                {
                    if (_startNewParagraphNext || _currentParagraph == null)
                    {
                        _currentParagraph = new Paragraph { Margin = new Thickness(0) };
                        doc.Blocks.Add(_currentParagraph);
                        _startNewParagraphNext = false;
                    }

                    var lineText = lines[i];
                    if (lineText.Length > 0)
                    {
                        foreach (var seg in AnsiParser.Parse(lineText))
                        {
                            if (string.IsNullOrEmpty(seg.Text))
                            {
                                continue;
                            }

                            var run = new Run(seg.Text)
                            {
                                Foreground = seg.Foreground.HasValue ? new SolidColorBrush(seg.Foreground.Value) : baseFg
                            };
                            if (seg.Background.HasValue)
                            {
                                run.Background = new SolidColorBrush(seg.Background.Value);
                            }
                            else if (baseBg != null)
                            {
                                run.Background = baseBg;
                            }
                            if (seg.IsBold)
                            {
                                run.FontWeight = FontWeights.Bold;
                            }

                            _currentParagraph.Inlines.Add(run);
                        }
                    }

                    if (i < lines.Length - 1)
                    {
                        _startNewParagraphNext = true;
                    }
                }

                if (chunk.AppendNewLine)
                {
                    _startNewParagraphNext = true;
                }
            }

            while (doc.Blocks.Count > MaxParagraphs)
            {
                doc.Blocks.Remove(doc.Blocks.FirstBlock);
            }

            ConsoleOutputBox.ScrollToEnd();
        }

        private Brush ResolveStreamBrush(string stream, string? consoleColorName)
        {
            var explicitBrush = ResolveConsoleColorBrush(consoleColorName);
            if (explicitBrush != null)
            {
                return explicitBrush;
            }

            var resourceKey = stream switch
            {
                "error" => "StreamErrorBrush",
                "warning" => "StreamWarningBrush",
                "verbose" => "StreamVerboseBrush",
                "debug" => "StreamDebugBrush",
                "information" => "StreamInfoBrush",
                "prompt" => "StreamInfoBrush",
                _ => "StreamOutputBrush"
            };

            return TryFindResource(resourceKey) as Brush ?? Brushes.LightGray;
        }

        private static Brush? ResolveConsoleColorBrush(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return null;
            }

            return name switch
            {
                "Black" => new SolidColorBrush(Color.FromRgb(12, 12, 12)),
                "DarkBlue" => new SolidColorBrush(Color.FromRgb(0, 55, 218)),
                "DarkGreen" => new SolidColorBrush(Color.FromRgb(19, 161, 14)),
                "DarkCyan" => new SolidColorBrush(Color.FromRgb(58, 150, 221)),
                "DarkRed" => new SolidColorBrush(Color.FromRgb(197, 15, 31)),
                "DarkMagenta" => new SolidColorBrush(Color.FromRgb(136, 23, 152)),
                "DarkYellow" => new SolidColorBrush(Color.FromRgb(193, 156, 0)),
                "Gray" => new SolidColorBrush(Color.FromRgb(204, 204, 204)),
                "DarkGray" => new SolidColorBrush(Color.FromRgb(118, 118, 118)),
                "Blue" => new SolidColorBrush(Color.FromRgb(59, 120, 255)),
                "Green" => new SolidColorBrush(Color.FromRgb(22, 198, 12)),
                "Cyan" => new SolidColorBrush(Color.FromRgb(97, 214, 214)),
                "Red" => new SolidColorBrush(Color.FromRgb(231, 72, 86)),
                "Magenta" => new SolidColorBrush(Color.FromRgb(180, 0, 158)),
                "Yellow" => new SolidColorBrush(Color.FromRgb(249, 241, 165)),
                "White" => new SolidColorBrush(Color.FromRgb(242, 242, 242)),
                _ => null
            };
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            ClearRequested?.Invoke();
        }

        private async void CommandInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Tab)
            {
                _activeCompletion = null;
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var cmd = CommandInputBox.Text;
                if (string.IsNullOrWhiteSpace(cmd))
                {
                    return;
                }

                if (_activeTab != null)
                {
                    if (_activeTab.CommandHistory.Count == 0 ||
                        !string.Equals(_activeTab.CommandHistory[^1], cmd, StringComparison.Ordinal))
                    {
                        _activeTab.CommandHistory.Add(cmd);
                    }
                }

                _historyIndex = -1;
                _historyDraft = string.Empty;
                CommandInputBox.Clear();
                CommandSubmitted?.Invoke(cmd);
                return;
            }

            if (e.Key == Key.Up && _activeTab != null && _activeTab.CommandHistory.Count > 0)
            {
                e.Handled = true;
                if (_historyIndex == -1)
                {
                    _historyDraft = CommandInputBox.Text;
                    _historyIndex = _activeTab.CommandHistory.Count - 1;
                }
                else if (_historyIndex > 0)
                {
                    _historyIndex--;
                }

                CommandInputBox.Text = _activeTab.CommandHistory[_historyIndex];
                CommandInputBox.CaretIndex = CommandInputBox.Text.Length;
                return;
            }

            if (e.Key == Key.Down && _activeTab != null)
            {
                if (_historyIndex == -1)
                {
                    return;
                }

                e.Handled = true;
                if (_historyIndex < _activeTab.CommandHistory.Count - 1)
                {
                    _historyIndex++;
                    CommandInputBox.Text = _activeTab.CommandHistory[_historyIndex];
                }
                else
                {
                    _historyIndex = -1;
                    CommandInputBox.Text = _historyDraft;
                }

                CommandInputBox.CaretIndex = CommandInputBox.Text.Length;
                return;
            }

            if (e.Key == Key.Tab && CompletePromptAsync != null)
            {
                e.Handled = true;
                bool reverse = (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift;

                if (_activeCompletion == null)
                {
                    _completionOriginalText = CommandInputBox.Text;
                    var caret = CommandInputBox.CaretIndex;
                    _activeCompletion = await CompletePromptAsync(_completionOriginalText, caret);
                    _completionIndex = -1;
                }

                if (_activeCompletion == null || _activeCompletion.Items.Count == 0)
                {
                    return;
                }

                if (reverse)
                {
                    _completionIndex = _completionIndex <= 0 ? _activeCompletion.Items.Count - 1 : _completionIndex - 1;
                }
                else
                {
                    _completionIndex = (_completionIndex + 1) % _activeCompletion.Items.Count;
                }

                var item = _activeCompletion.Items[_completionIndex];
                var repIdx = Math.Max(0, Math.Min(_activeCompletion.ReplacementIndex, _completionOriginalText.Length));
                var repLen = Math.Max(0, Math.Min(_activeCompletion.ReplacementLength, _completionOriginalText.Length - repIdx));

                var prefix = _completionOriginalText.Substring(0, repIdx);
                var suffix = _completionOriginalText.Substring(repIdx + repLen);
                CommandInputBox.Text = prefix + item.CompletionText + suffix;
                CommandInputBox.CaretIndex = prefix.Length + item.CompletionText.Length;
            }
        }
    }
}
