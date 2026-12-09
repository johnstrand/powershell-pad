using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PsPad.Protocol;

namespace PsPad.App.Controls
{
    public partial class VariableExplorerControl : UserControl
    {
        private List<VariableDto> _allVariables = new List<VariableDto>();

        public event Action<bool>? RefreshRequested;
        public event Action<string>? InsertTextRequested;
        public event Action<string>? InspectCommandRequested;

        public VariableExplorerControl()
        {
            InitializeComponent();
        }

        public bool IncludeAutomatic => IncludeAutomaticCheckBox.IsChecked == true;

        public void SetVariables(IEnumerable<VariableDto> variables)
        {
            _allVariables = variables?.ToList() ?? new List<VariableDto>();
            ApplyFilter();
        }

        public void Clear()
        {
            _allVariables.Clear();
            VariablesGrid.ItemsSource = null;
        }

        private void ApplyFilter()
        {
            var filter = FilterBox.Text?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(filter))
            {
                VariablesGrid.ItemsSource = _allVariables;
            }
            else
            {
                VariablesGrid.ItemsSource = _allVariables
                    .Where(v => v.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                v.ValuePreview.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
            }
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
            => RefreshRequested?.Invoke(IncludeAutomatic);

        private void FilterChanged(object sender, RoutedEventArgs e)
            => RefreshRequested?.Invoke(IncludeAutomatic);

        private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
            => ApplyFilter();

        private void VariablesGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (VariablesGrid.SelectedItem is VariableDto v)
            {
                InsertTextRequested?.Invoke("$" + v.Name);
            }
        }

        private void InsertMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (VariablesGrid.SelectedItem is VariableDto v)
            {
                InsertTextRequested?.Invoke("$" + v.Name);
            }
        }

        private void InspectMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (VariablesGrid.SelectedItem is VariableDto v)
            {
                InspectCommandRequested?.Invoke($"${v.Name} | Format-List *");
            }
        }
    }
}
