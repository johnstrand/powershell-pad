using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PsPad.App.Services;

namespace PsPad.App.Dialogs
{
    public partial class SnippetPickerDialog : Window
    {
        private readonly SnippetService _snippetService;
        private List<CodeSnippet> _filtered = new List<CodeSnippet>();
        private string? _editingSnippetId;
        private bool _updatingCategories;

        public CodeSnippet? SelectedSnippet { get; private set; }
        public bool SnippetsModified { get; private set; }

        public SnippetPickerDialog(SnippetService snippetService)
        {
            InitializeComponent();
            _snippetService = snippetService ?? throw new ArgumentNullException(nameof(snippetService));

            RefreshCategoriesAndList();
            Loaded += (_, _) => SearchBox.Focus();
        }

        private void RefreshCategoriesAndList(string? selectId = null)
        {
            _updatingCategories = true;
            try
            {
                var prevCat = CategoryCombo.SelectedItem as string;
                var cats = new List<string> { "All" };
                cats.AddRange(_snippetService.GetCategories());
                CategoryCombo.ItemsSource = cats;
                CategoryCombo.SelectedItem = prevCat != null && cats.Contains(prevCat) ? prevCat : "All";
            }
            finally
            {
                _updatingCategories = false;
            }

            ApplyFilter(selectId);
        }

        private void ApplyFilter(string? selectId = null)
        {
            IEnumerable<CodeSnippet> query = _snippetService.GetAllSnippets();

            var category = CategoryCombo.SelectedItem as string;
            if (!string.IsNullOrEmpty(category) && !string.Equals(category, "All", StringComparison.OrdinalIgnoreCase))
            {
                query = query.Where(s => string.Equals(s.Category, category, StringComparison.OrdinalIgnoreCase));
            }

            var filter = SearchBox.Text?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(filter))
            {
                query = query.Where(s =>
                    s.Title.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.Prefix.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.Description.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.Category.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            _filtered = query.ToList();
            SnippetsList.ItemsSource = _filtered;

            if (_filtered.Count > 0)
            {
                var match = !string.IsNullOrEmpty(selectId)
                    ? _filtered.FirstOrDefault(s => string.Equals(s.Id, selectId, StringComparison.OrdinalIgnoreCase))
                    : null;
                SnippetsList.SelectedItem = match ?? _filtered[0];
            }
            else
            {
                UpdatePreview(null);
            }
        }

        private void UpdatePreview(CodeSnippet? snippet)
        {
            if (snippet == null)
            {
                PreviewTitle.Text = "No matching snippet";
                PreviewDescription.Text = string.Empty;
                PreviewBodyBox.Text = string.Empty;
                EditCustomButton.IsEnabled = false;
                DeleteCustomButton.IsEnabled = false;
                InsertButton.IsEnabled = false;
                return;
            }

            var badge = snippet.IsBuiltIn ? "Built-in" : "Custom";
            PreviewTitle.Text = $"{snippet.Title}  ({snippet.Prefix} • {badge})";
            PreviewDescription.Text = snippet.Description;
            PreviewBodyBox.Text = snippet.Body;
            EditCustomButton.IsEnabled = !snippet.IsBuiltIn;
            DeleteCustomButton.IsEnabled = !snippet.IsBuiltIn;
            InsertButton.IsEnabled = true;
        }

        private void SetEditMode(bool editing)
        {
            PreviewPanel.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
            EditorPanel.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
            InsertButton.IsDefault = !editing;
        }

        private void CommitSelection()
        {
            if (SnippetsList.SelectedItem is CodeSnippet snippet)
            {
                SelectedSnippet = snippet;
                DialogResult = true;
                Close();
            }
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
            => ApplyFilter();

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_filtered.Count == 0) return;

            if (e.Key == Key.Down)
            {
                e.Handled = true;
                var next = Math.Min(_filtered.Count - 1, SnippetsList.SelectedIndex + 1);
                SnippetsList.SelectedIndex = next;
                SnippetsList.ScrollIntoView(SnippetsList.SelectedItem);
            }
            else if (e.Key == Key.Up)
            {
                e.Handled = true;
                var prev = Math.Max(0, SnippetsList.SelectedIndex - 1);
                SnippetsList.SelectedIndex = prev;
                SnippetsList.ScrollIntoView(SnippetsList.SelectedItem);
            }
        }

        private void CategoryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_updatingCategories)
            {
                ApplyFilter();
            }
        }

        private void SnippetsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdatePreview(SnippetsList.SelectedItem as CodeSnippet);
        }

        private void SnippetsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            CommitSelection();
        }

        private void InsertButton_Click(object sender, RoutedEventArgs e)
        {
            CommitSelection();
        }

        private void NewCustomButton_Click(object sender, RoutedEventArgs e)
        {
            _editingSnippetId = null;
            EditPrefixBox.Text = string.Empty;
            EditTitleBox.Text = string.Empty;
            EditCategoryBox.Text = "Custom";
            EditDescriptionBox.Text = string.Empty;
            EditBodyBox.Text = "function ${1:Verb-Noun} {\r\n    $0\r\n}";
            SetEditMode(true);
            EditPrefixBox.Focus();
        }

        private void EditCustomButton_Click(object sender, RoutedEventArgs e)
        {
            if (SnippetsList.SelectedItem is not CodeSnippet snippet || snippet.IsBuiltIn)
            {
                return;
            }

            _editingSnippetId = snippet.Id;
            EditPrefixBox.Text = snippet.Prefix;
            EditTitleBox.Text = snippet.Title;
            EditCategoryBox.Text = snippet.Category;
            EditDescriptionBox.Text = snippet.Description;
            EditBodyBox.Text = snippet.Body;
            SetEditMode(true);
            EditPrefixBox.Focus();
        }

        private void DeleteCustomButton_Click(object sender, RoutedEventArgs e)
        {
            if (SnippetsList.SelectedItem is not CodeSnippet snippet || snippet.IsBuiltIn)
            {
                return;
            }

            if (_snippetService.DeleteCustomSnippet(snippet.Id))
            {
                SnippetsModified = true;
                RefreshCategoriesAndList();
            }
        }

        private void SaveCustomButton_Click(object sender, RoutedEventArgs e)
        {
            var prefix = EditPrefixBox.Text?.Trim() ?? string.Empty;
            var body = EditBodyBox.Text ?? string.Empty;
            if (string.IsNullOrWhiteSpace(prefix) || string.IsNullOrWhiteSpace(body))
            {
                MessageBox.Show(this, "Prefix and Body are required.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var saved = _snippetService.SaveCustomSnippet(new CodeSnippet
            {
                Id = _editingSnippetId ?? string.Empty,
                Prefix = prefix,
                Title = EditTitleBox.Text ?? string.Empty,
                Category = EditCategoryBox.Text ?? "Custom",
                Description = EditDescriptionBox.Text ?? string.Empty,
                Body = body,
                IsBuiltIn = false
            });

            SnippetsModified = true;
            SetEditMode(false);
            RefreshCategoriesAndList(saved.Id);
        }

        private void CancelEditButton_Click(object sender, RoutedEventArgs e)
        {
            SetEditMode(false);
        }
    }
}
