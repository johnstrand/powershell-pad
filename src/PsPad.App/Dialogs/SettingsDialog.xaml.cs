using System.Windows;
using PsPad.App.Models;
using PsPad.App.Services;

namespace PsPad.App.Dialogs
{
    public partial class SettingsDialog : Window
    {
        public AppSettings UpdatedSettings { get; private set; }

        public SettingsDialog(AppSettings current)
        {
            InitializeComponent();
            UpdatedSettings = new AppSettings
            {
                Theme = current.Theme,
                DefaultRuntime = current.DefaultRuntime,
                LoadProfile = current.LoadProfile,
                EnableScriptAnalyzer = current.EnableScriptAnalyzer,
                EditorFontSize = current.EditorFontSize,
                ConsoleFontSize = current.ConsoleFontSize,
                Layout = current.Layout,
                ShowVariableExplorer = current.ShowVariableExplorer,
                ShowCommandExplorer = current.ShowCommandExplorer,
                StartupDirectory = current.StartupDirectory
            };

            DefaultRuntimeCombo.ItemsSource = new[]
            {
                PowerShellRuntimeKind.PowerShell7,
                PowerShellRuntimeKind.WindowsPowerShell51
            };
            DefaultRuntimeCombo.SelectedItem = current.DefaultRuntime;

            ThemeCombo.ItemsSource = new[]
            {
                AppThemeKind.Dark,
                AppThemeKind.Light,
                AppThemeKind.ClassicIse
            };
            ThemeCombo.SelectedItem = current.Theme;

            StartupDirBox.Text = current.StartupDirectory;
            EditorFontSizeBox.Text = current.EditorFontSize.ToString();
            ConsoleFontSizeBox.Text = current.ConsoleFontSize.ToString();
            LoadProfileCheck.IsChecked = current.LoadProfile;
            ScriptAnalyzerCheck.IsChecked = current.EnableScriptAnalyzer;
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (DefaultRuntimeCombo.SelectedItem is PowerShellRuntimeKind rt)
            {
                UpdatedSettings.DefaultRuntime = rt;
            }
            if (ThemeCombo.SelectedItem is AppThemeKind theme)
            {
                UpdatedSettings.Theme = theme;
            }
            if (!string.IsNullOrWhiteSpace(StartupDirBox.Text))
            {
                UpdatedSettings.StartupDirectory = StartupDirBox.Text.Trim();
            }
            if (int.TryParse(EditorFontSizeBox.Text, out int edSize) && edSize >= 9 && edSize <= 32)
            {
                UpdatedSettings.EditorFontSize = edSize;
            }
            if (int.TryParse(ConsoleFontSizeBox.Text, out int conSize) && conSize >= 9 && conSize <= 32)
            {
                UpdatedSettings.ConsoleFontSize = conSize;
            }
            UpdatedSettings.LoadProfile = LoadProfileCheck.IsChecked == true;
            UpdatedSettings.EnableScriptAnalyzer = ScriptAnalyzerCheck.IsChecked == true;

            DialogResult = true;
            Close();
        }
    }
}
