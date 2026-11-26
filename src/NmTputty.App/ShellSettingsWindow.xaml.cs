using System.Globalization;
using System.Windows;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App;

public partial class ShellSettingsWindow : Window
{
    private static readonly IReadOnlyList<LabeledOption<SidebarPlacement>>
        SidebarPlacementOptions =
        [
            new(SidebarPlacement.Left, "Left"),
            new(SidebarPlacement.Right, "Right"),
        ];

    private static readonly IReadOnlyList<
        LabeledOption<SessionTreeSortPreference>> TreeSortOptions =
        [
            new(SessionTreeSortPreference.Manual, "Manual"),
            new(SessionTreeSortPreference.NameAscending, "Name (A to Z)"),
            new(SessionTreeSortPreference.NameDescending, "Name (Z to A)"),
        ];

    private readonly ShellPreferences _source;

    public ShellSettingsWindow(
        ShellPreferences? preferences,
        string? theme)
    {
        InitializeComponent();

        _source = ShellPreferencesNormalizer.Normalize(preferences);
        Theme = NormalizeTheme(theme);
        SidebarPlacementComboBox.ItemsSource = SidebarPlacementOptions;
        TreeSortComboBox.ItemsSource = TreeSortOptions;
        ThemeListBox.SelectedItem = ThemeListBox.Items
            .OfType<System.Windows.Controls.ListBoxItem>()
            .Single(item => string.Equals(
                item.Tag as string,
                Theme,
                StringComparison.Ordinal));

        ShowStartPageCheckBox.IsChecked = _source.ShowStartPage;
        ShowToolbarCheckBox.IsChecked = _source.ShowToolbar;
        ShowMainMenuCheckBox.IsChecked = _source.ShowMainMenu;
        ShowSessionNavigatorCheckBox.IsChecked =
            _source.ShowSessionNavigator;
        ShowSidebarCheckBox.IsChecked = _source.ShowSidebar;
        SidebarPlacementComboBox.SelectedItem =
            SidebarPlacementOptions.Single(
                option => option.Value == _source.SidebarPlacement);
        SidebarWidthTextBox.Text = _source.SidebarWidth.ToString(
            "0.##",
            CultureInfo.CurrentCulture);
        ShowTabCloseButtonsCheckBox.IsChecked = _source.ShowTabCloseButtons;
        TabPlacementComboBox.ItemsSource = Enum.GetValues<SessionTabPlacement>();
        TabPlacementComboBox.SelectedItem = _source.TabPlacement;
        ConfirmQuitCheckBox.IsChecked =
            _source.ConfirmQuitWithOpenSessions;
        TreeSortComboBox.SelectedItem =
            TreeSortOptions.Single(
                option => option.Value == _source.TreeSort);
        SortFoldersFirstCheckBox.IsChecked = _source.SortFoldersFirst;
    }

    public ShellPreferences? Result { get; private set; }

    public string Theme { get; private set; }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(
                SidebarWidthTextBox.Text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out var sidebarWidth) ||
            !double.IsFinite(sidebarWidth))
        {
            AppMessageBox.Show(
                this,
                "Enter a valid numeric sidebar width.",
                "Application appearance",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            SidebarWidthTextBox.Focus();
            SidebarWidthTextBox.SelectAll();
            return;
        }

        var sidebarPlacement =
            SidebarPlacementComboBox.SelectedItem is
                LabeledOption<SidebarPlacement> placement
                ? placement.Value
                : SidebarPlacement.Left;
        var treeSort =
            TreeSortComboBox.SelectedItem is
                LabeledOption<SessionTreeSortPreference> sort
                ? sort.Value
                : SessionTreeSortPreference.Manual;
        Theme = ThemeListBox.SelectedItem is
            System.Windows.Controls.ListBoxItem { Tag: string theme }
                ? NormalizeTheme(theme)
                : Theme;

        Result = ShellPreferencesNormalizer.Normalize(
            _source with
            {
                ShowStartPage = ShowStartPageCheckBox.IsChecked == true,
                TabPlacement = TabPlacementComboBox.SelectedItem is SessionTabPlacement tabs ? tabs : SessionTabPlacement.Top,
                ShowToolbar = ShowToolbarCheckBox.IsChecked == true,
                ShowMainMenu = ShowMainMenuCheckBox.IsChecked == true,
                ShowSessionNavigator =
                    ShowSessionNavigatorCheckBox.IsChecked == true,
                ShowSidebar = ShowSidebarCheckBox.IsChecked == true,
                SidebarPlacement = sidebarPlacement,
                SidebarWidth = sidebarWidth,
                ShowTabCloseButtons =
                    ShowTabCloseButtonsCheckBox.IsChecked == true,
                ConfirmQuitWithOpenSessions =
                    ConfirmQuitCheckBox.IsChecked == true,
                TreeSort = treeSort,
                SortFoldersFirst =
                    SortFoldersFirstCheckBox.IsChecked == true,
            });

        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private static string NormalizeTheme(string? value)
    {
        return value is "System" or "Light" or "Dark" or "Custom"
            ? value
            : "System";
    }

    private sealed record LabeledOption<T>(T Value, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }
}
