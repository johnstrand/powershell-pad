using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PsPad.Protocol;

namespace PsPad.App.Dialogs
{
    public partial class InteractivePromptDialog : Window
    {
        private readonly PromptRequestEvent _request;
        private readonly List<(string Name, Control Input)> _fieldInputs = new List<(string, Control)>();
        private TextBox? _usernameBox;
        private PasswordBox? _passwordBox;
        private int _selectedChoice = -1;

        public PromptResponseMessage ResultMessage { get; private set; }

        public InteractivePromptDialog(PromptRequestEvent request)
        {
            InitializeComponent();
            _request = request;
            ResultMessage = new PromptResponseMessage
            {
                PromptId = request.PromptId,
                Cancelled = true
            };

            Title = string.IsNullOrWhiteSpace(request.Caption) ? "PowerShell Prompt" : request.Caption;
            MessageTextBlock.Text = string.IsNullOrWhiteSpace(request.Message)
                ? (request.TargetName ?? string.Empty)
                : request.Message;
            if (string.IsNullOrWhiteSpace(MessageTextBlock.Text))
            {
                MessageTextBlock.Visibility = Visibility.Collapsed;
            }

            BuildBody();
        }

        private void BuildBody()
        {
            switch (_request.Kind)
            {
                case "readLine":
                case "readLineSecure":
                {
                    Control input = _request.Kind == "readLineSecure"
                        ? CreatePasswordBox()
                        : CreateTextBox(string.Empty);
                    _fieldInputs.Add(("value", input));
                    FieldsHost.Children.Add(input);
                    AddOkCancelButtons();
                    Loaded += (_, _) => input.Focus();
                    break;
                }
                case "credential":
                {
                    FieldsHost.Children.Add(CreateLabel("Username:"));
                    _usernameBox = CreateTextBox(_request.UserName ?? string.Empty);
                    _usernameBox.Margin = new Thickness(0, 2, 0, 10);
                    FieldsHost.Children.Add(_usernameBox);

                    FieldsHost.Children.Add(CreateLabel("Password:"));
                    _passwordBox = CreatePasswordBox();
                    FieldsHost.Children.Add(_passwordBox);

                    AddOkCancelButtons();
                    Loaded += (_, _) =>
                    {
                        if (string.IsNullOrEmpty(_usernameBox.Text))
                            _usernameBox.Focus();
                        else
                            _passwordBox.Focus();
                    };
                    break;
                }
                case "prompt":
                {
                    if (_request.Fields != null)
                    {
                        foreach (var field in _request.Fields)
                        {
                            var labelText = string.IsNullOrEmpty(field.Label) ? field.Name : field.Label.Replace("&", string.Empty);
                            FieldsHost.Children.Add(CreateLabel(labelText));
                            Control ctrl = field.IsSecure
                                ? CreatePasswordBox()
                                : CreateTextBox(field.DefaultValue ?? string.Empty);
                            ctrl.Margin = new Thickness(0, 2, 0, 10);
                            if (!string.IsNullOrEmpty(field.HelpMessage))
                            {
                                ctrl.ToolTip = field.HelpMessage;
                            }
                            _fieldInputs.Add((field.Name, ctrl));
                            FieldsHost.Children.Add(ctrl);
                        }
                    }
                    AddOkCancelButtons();
                    Loaded += (_, _) =>
                    {
                        if (_fieldInputs.Count > 0) _fieldInputs[0].Input.Focus();
                    };
                    break;
                }
                case "choice":
                {
                    if (_request.Choices != null)
                    {
                        for (int i = 0; i < _request.Choices.Count; i++)
                        {
                            int idx = i;
                            var choice = _request.Choices[i];
                            var btn = new Button
                            {
                                Content = choice.Label.Replace("&", "_"),
                                Padding = new Thickness(12, 5, 12, 5),
                                Margin = new Thickness(6, 0, 0, 0),
                                ToolTip = string.IsNullOrEmpty(choice.HelpMessage) ? null : choice.HelpMessage,
                                IsDefault = i == _request.DefaultChoice,
                                Cursor = System.Windows.Input.Cursors.Hand
                            };
                            if (i == _request.DefaultChoice)
                            {
                                btn.Background = TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue;
                                btn.Foreground = Brushes.White;
                            }
                            btn.Click += (_, _) =>
                            {
                                _selectedChoice = idx;
                                CommitAndClose();
                            };
                            ButtonBar.Children.Add(btn);
                        }
                    }

                    var cancelBtn = new Button
                    {
                        Content = "Cancel",
                        Padding = new Thickness(12, 5, 12, 5),
                        Margin = new Thickness(8, 0, 0, 0),
                        IsCancel = true
                    };
                    cancelBtn.Click += (_, _) => { DialogResult = false; Close(); };
                    ButtonBar.Children.Add(cancelBtn);
                    break;
                }
            }
        }

        private void AddOkCancelButtons()
        {
            var okBtn = new Button
            {
                Content = "OK",
                Width = 84,
                Padding = new Thickness(10, 5, 10, 5),
                IsDefault = true,
                Background = TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue,
                Foreground = Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            okBtn.Click += (_, _) => CommitAndClose();

            var cancelBtn = new Button
            {
                Content = "Cancel",
                Width = 84,
                Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(8, 0, 0, 0),
                IsCancel = true,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            cancelBtn.Click += (_, _) => { DialogResult = false; Close(); };

            ButtonBar.Children.Add(okBtn);
            ButtonBar.Children.Add(cancelBtn);
        }

        private void CommitAndClose()
        {
            var msg = new PromptResponseMessage
            {
                PromptId = _request.PromptId,
                Cancelled = false
            };

            switch (_request.Kind)
            {
                case "readLine":
                case "readLineSecure":
                {
                    if (_fieldInputs.Count > 0)
                    {
                        msg.Value = ReadControlText(_fieldInputs[0].Input);
                    }
                    break;
                }
                case "credential":
                {
                    msg.Username = _usernameBox?.Text ?? string.Empty;
                    msg.Password = _passwordBox?.Password ?? string.Empty;
                    break;
                }
                case "prompt":
                {
                    msg.Values = new List<PromptFieldValue>();
                    foreach (var (name, ctrl) in _fieldInputs)
                    {
                        msg.Values.Add(new PromptFieldValue
                        {
                            Name = name,
                            Value = ReadControlText(ctrl)
                        });
                    }
                    break;
                }
                case "choice":
                {
                    msg.ChoiceIndex = _selectedChoice;
                    break;
                }
            }

            ResultMessage = msg;
            DialogResult = true;
            Close();
        }

        private static string ReadControlText(Control ctrl) => ctrl switch
        {
            TextBox tb => tb.Text,
            PasswordBox pb => pb.Password,
            _ => string.Empty
        };

        private TextBlock CreateLabel(string text) => new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Gray
        };

        private TextBox CreateTextBox(string initial) => new TextBox
        {
            Text = initial,
            Padding = new Thickness(6, 5, 6, 5),
            FontSize = 13,
            Background = TryFindResource("InputBackgroundBrush") as Brush ?? Brushes.White,
            Foreground = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Black,
            BorderBrush = TryFindResource("AppBorderBrush") as Brush ?? Brushes.Gray
        };

        private PasswordBox CreatePasswordBox() => new PasswordBox
        {
            Padding = new Thickness(6, 5, 6, 5),
            FontSize = 13,
            Background = TryFindResource("InputBackgroundBrush") as Brush ?? Brushes.White,
            Foreground = TryFindResource("TextPrimaryBrush") as Brush ?? Brushes.Black,
            BorderBrush = TryFindResource("AppBorderBrush") as Brush ?? Brushes.Gray
        };
    }
}
