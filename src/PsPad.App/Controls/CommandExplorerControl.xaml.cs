using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PsPad.Protocol;

namespace PsPad.App.Controls
{
    public partial class CommandExplorerControl : UserControl
    {
        private List<CommandDto> _allCommands = new List<CommandDto>();
        private bool _updatingModules;

        public event Action<bool>? RefreshRequested;
        public event Action<string>? InsertTextRequested;
        public event Action<string>? RunHelpRequested;
        public Func<string, Task<GetCommandDetailResponse?>>? FetchDetailAsync;

        public CommandExplorerControl()
        {
            InitializeComponent();
        }

        public void SetCommands(GetCommandsResponse response)
        {
            _allCommands = response.Commands ?? new List<CommandDto>();

            _updatingModules = true;
            try
            {
                var prev = ModuleComboBox.SelectedItem as string;
                var mods = new List<string> { "(All)" };
                if (response.Modules != null)
                {
                    mods.AddRange(response.Modules);
                }
                ModuleComboBox.ItemsSource = mods;
                ModuleComboBox.SelectedItem = prev != null && mods.Contains(prev) ? prev : "(All)";
            }
            finally
            {
                _updatingModules = false;
            }

            ApplyFilter();
        }

        public void Clear()
        {
            _allCommands.Clear();
            CommandsList.ItemsSource = null;
            DetailHeader.Text = "Select a command";
            DetailBody.Text = string.Empty;
            InsertButton.IsEnabled = false;
            GetHelpButton.IsEnabled = false;
        }

        private void ApplyFilter()
        {
            IEnumerable<CommandDto> q = _allCommands;
            var mod = ModuleComboBox.SelectedItem as string;
            if (!string.IsNullOrEmpty(mod) && mod != "(All)")
            {
                q = q.Where(c => string.Equals(c.ModuleName, mod, StringComparison.OrdinalIgnoreCase));
            }

            var filter = FilterBox.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(filter))
            {
                q = q.Where(c => c.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            CommandsList.ItemsSource = q.Take(600).ToList();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
            => RefreshRequested?.Invoke(true);

        private void ModuleComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_updatingModules)
            {
                ApplyFilter();
            }
        }

        private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
            => ApplyFilter();

        private async void CommandsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CommandsList.SelectedItem is not CommandDto cmd)
            {
                DetailHeader.Text = "Select a command";
                DetailBody.Text = string.Empty;
                InsertButton.IsEnabled = false;
                GetHelpButton.IsEnabled = false;
                return;
            }

            DetailHeader.Text = string.IsNullOrEmpty(cmd.ModuleName)
                ? cmd.Name
                : $"{cmd.Name} ({cmd.ModuleName})";
            DetailBody.Text = "Loading details...";
            InsertButton.IsEnabled = true;
            GetHelpButton.IsEnabled = true;

            if (FetchDetailAsync != null)
            {
                var detail = await FetchDetailAsync(cmd.Name);
                if (detail != null && CommandsList.SelectedItem is CommandDto current && current.Name == cmd.Name)
                {
                    var sb = new StringBuilder();
                    if (!string.IsNullOrWhiteSpace(detail.Synopsis))
                    {
                        sb.AppendLine(detail.Synopsis);
                        sb.AppendLine();
                    }
                    if (!string.IsNullOrWhiteSpace(detail.Syntax))
                    {
                        sb.AppendLine(detail.Syntax);
                    }
                    else if (detail.Parameters.Count > 0)
                    {
                        sb.AppendLine("Parameters: " + string.Join(", ", detail.Parameters.Select(p => "-" + p.Name)));
                    }
                    DetailBody.Text = sb.ToString().Trim();
                }
            }
        }

        private void CommandsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (CommandsList.SelectedItem is CommandDto cmd)
            {
                InsertTextRequested?.Invoke(cmd.Name + " ");
            }
        }

        private void InsertButton_Click(object sender, RoutedEventArgs e)
        {
            if (CommandsList.SelectedItem is CommandDto cmd)
            {
                InsertTextRequested?.Invoke(cmd.Name + " ");
            }
        }

        private void GetHelpButton_Click(object sender, RoutedEventArgs e)
        {
            if (CommandsList.SelectedItem is CommandDto cmd)
            {
                RunHelpRequested?.Invoke($"Get-Help {cmd.Name} -Examples");
            }
        }
    }
}
