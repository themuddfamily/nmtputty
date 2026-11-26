using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NmTputty.App.Services;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Services;
using NmTputty.Core.Terminal;

namespace NmTputty.App.Views;

/// <summary>
/// The categories of the unified Settings window, in display order.
/// </summary>
public enum SettingsCategory
{
    General,
    Appearance,
    Sessions,
    Hotkeys,
    Toolbar,
    Terminal,
}

/// <summary>
/// The single application Settings window. Every category is edited in
/// one place and committed together by one Save, so callers apply
/// <see cref="Settings"/> and <see cref="ShellPreferences"/> as a single
/// workspace transaction.
/// </summary>
public partial class SettingsWindow : Window
{
    private const string DialogTitle = "Settings";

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

    private readonly TerminalBackendAdapterCatalog _terminalBackends;
    private readonly IReadOnlyList<TerminalExecutableOption>
        _terminalExecutableOptions;
    private readonly ShellPreferences _shellSource;

    public SettingsWindow(
        WorkspaceSettings source,
        ShellPreferences? shellPreferences,
        CredentialProviderDescriptor credentialProvider,
        IReadOnlyList<ShellCommandDescriptor> toolbarCommands,
        SettingsCategory? initialCategory = null,
        string? requiredBackendId = null,
        TerminalBackendAdapterCatalog? terminalBackends = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(credentialProvider);
        ArgumentNullException.ThrowIfNull(toolbarCommands);
        InitializeComponent();
        _terminalBackends = terminalBackends ??
            BuiltInTerminalBackends.Adapters;
        Settings = source.Copy();
        _shellSource = ShellPreferencesNormalizer.Normalize(shellPreferences);
        ShellPreferences = _shellSource;

        LoadGeneral(credentialProvider);
        LoadAppearance();
        LoadSessions();
        HotkeysEditorControl.Load(Settings.Hotkeys);
        ToolbarActionsEditorControl.Load(
            toolbarCommands,
            _shellSource.ToolbarCommandIds);

        var requiredId = string.IsNullOrWhiteSpace(requiredBackendId)
            ? _terminalBackends.Descriptors.Default.Id
            : requiredBackendId.Trim();
        _terminalExecutableOptions = _terminalBackends.All
            .Where(registration =>
                registration.Descriptor.Supports(
                    TerminalBackendCapability.Launch))
            .Select(registration =>
                new TerminalExecutableOption(
                    registration,
                    FindConfiguredPath(
                        Settings,
                        registration.Descriptor),
                    string.Equals(
                        registration.Descriptor.Id,
                        requiredId,
                        StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        TerminalExecutableItems.ItemsSource = _terminalExecutableOptions;

        SelectCategory(initialCategory ?? LastSelectedCategory);
        Loaded += (_, _) => FocusSelectedCategory();
    }

    /// <summary>
    /// The category most recently shown in any Settings window during this
    /// application session. Opening Settings without a specific category
    /// returns to it.
    /// </summary>
    public static SettingsCategory LastSelectedCategory { get; private set; } =
        SettingsCategory.General;

    /// <summary>Workspace settings, updated when Save succeeds.</summary>
    public WorkspaceSettings Settings { get; }

    /// <summary>Shell preferences, updated when Save succeeds.</summary>
    public ShellPreferences ShellPreferences { get; private set; }

    public SettingsCategory SelectedCategory { get; private set; }

    /// <summary>
    /// Shows the page for <paramref name="category"/> and selects it in the
    /// category list.
    /// </summary>
    public void SelectCategory(SettingsCategory category)
    {
        if (!Enum.IsDefined(category))
        {
            category = SettingsCategory.General;
        }

        var item = CategoryItems().Single(
            candidate => candidate.Tag is SettingsCategory tag &&
                tag == category);
        if (!ReferenceEquals(CategoryList.SelectedItem, item))
        {
            CategoryList.SelectedItem = item;
        }

        ShowPage(category);
    }

    /// <summary>The page element hosting <paramref name="category"/>.</summary>
    public FrameworkElement GetCategoryPage(SettingsCategory category)
    {
        return category switch
        {
            SettingsCategory.General => GeneralPage,
            SettingsCategory.Appearance => AppearancePage,
            SettingsCategory.Sessions => SessionsPage,
            SettingsCategory.Hotkeys => HotkeysPage,
            SettingsCategory.Toolbar => ToolbarPage,
            SettingsCategory.Terminal => TerminalPage,
            _ => throw new ArgumentOutOfRangeException(nameof(category)),
        };
    }

    /// <summary>
    /// Validates every category and, when all are valid, writes the edits
    /// into <see cref="Settings"/> and <see cref="ShellPreferences"/>.
    /// Nothing is written unless every category validates.
    /// </summary>
    internal bool TryCommit()
    {
        if (!TryParseInteger(
                ReconnectAttemptsText,
                1,
                20,
                "Reconnect attempts must be between 1 and 20.",
                out var reconnectAttempts) ||
            !TryParseNumber(
                ReconnectDelayText,
                0.25,
                60,
                "The initial reconnect delay must be between 0.25 and 60 seconds.",
                out var reconnectDelay) ||
            !TryParseNumber(
                GlobalReconnectIntervalText,
                0.25,
                3600,
                "The fixed reconnect interval must be between 0.25 and 3600 seconds.",
                out var fixedInterval))
        {
            return false;
        }

        if (!double.TryParse(
                SidebarWidthTextBox.Text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out var sidebarWidth) ||
            !double.IsFinite(sidebarWidth))
        {
            ReportInvalid(
                SettingsCategory.Appearance,
                SidebarWidthTextBox,
                "Enter a valid numeric sidebar width.");
            SidebarWidthTextBox.SelectAll();
            return false;
        }

        var validatedPaths =
            new Dictionary<TerminalExecutableOption, string?>();
        foreach (var option in _terminalExecutableOptions)
        {
            var path = option.ExecutablePath.Trim();
            var validPath =
                TerminalExecutablePathValidator.GetExistingExecutable(path);
            if ((option.IsRequired && path.Length == 0) ||
                (path.Length > 0 && validPath is null))
            {
                ReportInvalid(
                    SettingsCategory.Terminal,
                    null,
                    option.IsRequired
                        ? $"Choose an existing " +
                            $"{option.Registration.SuggestedExecutableFileName}."
                        : $"Choose an existing " +
                            $"{option.Registration.SuggestedExecutableFileName} " +
                            "or leave the path empty.");
                return false;
            }

            validatedPaths.Add(option, validPath);
        }

        var hotkeys = HotkeysEditorControl.TryGetHotkeys(
            this,
            () => SelectCategory(SettingsCategory.Hotkeys));
        if (hotkeys is null)
        {
            return false;
        }

        foreach (var pair in validatedPaths)
        {
            var backend = pair.Key.Registration.Descriptor;
            if (pair.Value is null)
            {
                RemoveBackendPath(Settings, backend.Id);
                if (backend.Id.Equals(
                        BuiltInTerminalBackends.PuttyBackendId,
                        StringComparison.OrdinalIgnoreCase))
                {
                    Settings.PuttyPath = string.Empty;
                }

                continue;
            }

            TerminalExecutableResolver.Remember(
                Settings,
                backend,
                pair.Value);
        }

        var preferences = ShellPreferencesNormalizer.Normalize(
            _shellSource with
            {
                ShowStartPage = ShowStartPageCheckBox.IsChecked == true,
                TabPlacement =
                    TabPlacementComboBox.SelectedItem is
                        SessionTabPlacement tabs
                        ? tabs
                        : SessionTabPlacement.Top,
                ShowToolbar = ShowToolbarCheckBox.IsChecked == true,
                ShowSendBar = ShowSendBarCheckBox.IsChecked == true,
                ToolbarCommandIds =
                    ToolbarActionsEditorControl.ToolbarCommandIds,
                ShowMainMenu = ShowMainMenuCheckBox.IsChecked == true,
                ShowSessionNavigator =
                    ShowSessionNavigatorCheckBox.IsChecked == true,
                ShowSidebar = ShowSidebarCheckBox.IsChecked == true,
                SidebarPlacement =
                    SidebarPlacementComboBox.SelectedItem is
                        LabeledOption<SidebarPlacement> placement
                        ? placement.Value
                        : SidebarPlacement.Left,
                SidebarWidth = sidebarWidth,
                ShowTabCloseButtons =
                    ShowTabCloseButtonsCheckBox.IsChecked == true,
                ConfirmQuitWithOpenSessions =
                    ConfirmQuitCheckBox.IsChecked == true,
                TreeSort =
                    TreeSortComboBox.SelectedItem is
                        LabeledOption<SessionTreeSortPreference> sort
                        ? sort.Value
                        : SessionTreeSortPreference.Manual,
                SortFoldersFirst =
                    SortFoldersFirstCheckBox.IsChecked == true,
            });

        Settings.Theme = ThemeListBox.SelectedItem is
            ListBoxItem { Tag: string theme }
                ? NormalizeTheme(theme)
                : "System";
        Settings.ConfirmBeforeClosingSessions =
            ConfirmCloseCheck.IsChecked == true;
        Settings.RestoreOpenSessions = RestoreSessionsCheck.IsChecked == true;
        Settings.SaveProgramLayout = SaveProgramLayoutCheck.IsChecked == true;
        Settings.CloseTabsOnNormalExit = CloseTabsCheck.IsChecked == true;
        Settings.CloseTabsOnUnexpectedExit =
            CloseUnexpectedTabsCheck.IsChecked == true;
        Settings.ReconnectMaxAttempts = reconnectAttempts;
        Settings.ReconnectInitialDelaySeconds = reconnectDelay;
        Settings.GlobalAutoReconnect = GlobalReconnectCheck.IsChecked == true;
        Settings.GlobalReconnectIntervalSeconds = fixedInterval;
        Settings.Hotkeys = hotkeys;
        Settings.ShowServerTree = preferences.ShowSidebar;
        Settings.ServerTreeWidth = preferences.SidebarWidth;
        ShellPreferences = preferences;
        return true;
    }

    private void LoadGeneral(CredentialProviderDescriptor credentialProvider)
    {
        RestoreSessionsCheck.IsChecked = Settings.RestoreOpenSessions;
        SaveProgramLayoutCheck.IsChecked = Settings.SaveProgramLayout;
        CredentialProviderDescriptionText.Text =
            CredentialProviderPresentation.CreateSettingsDescription(
                credentialProvider);
    }

    private void LoadAppearance()
    {
        SelectTheme(NormalizeTheme(Settings.Theme));
        ShowStartPageCheckBox.IsChecked = _shellSource.ShowStartPage;
        ShowToolbarCheckBox.IsChecked = _shellSource.ShowToolbar;
        ShowSendBarCheckBox.IsChecked = _shellSource.ShowSendBar;
        ShowMainMenuCheckBox.IsChecked = _shellSource.ShowMainMenu;
        ShowSessionNavigatorCheckBox.IsChecked =
            _shellSource.ShowSessionNavigator;
        ShowTabCloseButtonsCheckBox.IsChecked =
            _shellSource.ShowTabCloseButtons;
        TabPlacementComboBox.ItemsSource =
            Enum.GetValues<SessionTabPlacement>();
        TabPlacementComboBox.SelectedItem = _shellSource.TabPlacement;
        ShowSidebarCheckBox.IsChecked = _shellSource.ShowSidebar;
        SidebarPlacementComboBox.ItemsSource = SidebarPlacementOptions;
        SidebarPlacementComboBox.SelectedItem =
            SidebarPlacementOptions.Single(
                option => option.Value == _shellSource.SidebarPlacement);
        SidebarWidthTextBox.Text = _shellSource.SidebarWidth.ToString(
            "0.##",
            CultureInfo.CurrentCulture);
        TreeSortComboBox.ItemsSource = TreeSortOptions;
        TreeSortComboBox.SelectedItem =
            TreeSortOptions.Single(
                option => option.Value == _shellSource.TreeSort);
        SortFoldersFirstCheckBox.IsChecked = _shellSource.SortFoldersFirst;
    }

    private void LoadSessions()
    {
        ConfirmCloseCheck.IsChecked = Settings.ConfirmBeforeClosingSessions;
        ConfirmQuitCheckBox.IsChecked =
            _shellSource.ConfirmQuitWithOpenSessions;
        CloseTabsCheck.IsChecked = Settings.CloseTabsOnNormalExit;
        CloseUnexpectedTabsCheck.IsChecked =
            Settings.CloseTabsOnUnexpectedExit;
        GlobalReconnectCheck.IsChecked = Settings.GlobalAutoReconnect;
        GlobalReconnectIntervalText.Text =
            Settings.GlobalReconnectIntervalSeconds.ToString(
                CultureInfo.CurrentCulture);
        ReconnectAttemptsText.Text = Settings.ReconnectMaxAttempts.ToString(
            CultureInfo.CurrentCulture);
        ReconnectDelayText.Text =
            Settings.ReconnectInitialDelaySeconds.ToString(
                CultureInfo.CurrentCulture);
    }

    private IEnumerable<ListBoxItem> CategoryItems()
    {
        return CategoryList.Items.OfType<ListBoxItem>();
    }

    private void ShowPage(SettingsCategory category)
    {
        foreach (var candidate in Enum.GetValues<SettingsCategory>())
        {
            GetCategoryPage(candidate).Visibility =
                candidate == category
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        SelectedCategory = category;
        LastSelectedCategory = category;
    }

    private void FocusSelectedCategory()
    {
        if (CategoryList.SelectedItem is ListBoxItem item)
        {
            item.Focus();
        }
    }

    private void CategoryList_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (CategoryList.SelectedItem is ListBoxItem
            {
                Tag: SettingsCategory category
            })
        {
            ShowPage(category);
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        _ = sender;
        var modifiers = Keyboard.Modifiers;
        int offset;
        if ((e.Key == Key.Tab && modifiers == ModifierKeys.Control) ||
            (e.Key == Key.PageDown && modifiers == ModifierKeys.Control))
        {
            offset = 1;
        }
        else if (
            (e.Key == Key.Tab &&
                modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) ||
            (e.Key == Key.PageUp && modifiers == ModifierKeys.Control))
        {
            offset = -1;
        }
        else
        {
            return;
        }

        var categories = Enum.GetValues<SettingsCategory>();
        var index = Array.IndexOf(categories, SelectedCategory);
        var next = categories[
            (index + offset + categories.Length) % categories.Length];
        SelectCategory(next);
        FocusSelectedCategory();
        e.Handled = true;
    }

    private void SelectTheme(string theme)
    {
        ThemeListBox.SelectedItem = ThemeListBox.Items
            .OfType<ListBoxItem>()
            .Single(item => string.Equals(
                item.Tag as string,
                theme,
                StringComparison.Ordinal));
    }

    private void BrowseBackend_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement
            {
                Tag: TerminalExecutableOption option
            })
        {
            return;
        }

        var registration = option.Registration;
        var dialog = new OpenFileDialog
        {
            Title = $"Choose {registration.Descriptor.DisplayName}",
            Filter =
                $"{registration.Descriptor.DisplayName} executable " +
                $"({registration.SuggestedExecutableFileName})|" +
                $"{registration.SuggestedExecutableFileName}|" +
                "Executables (*.exe)|*.exe",
            CheckFileExists = true,
            FileName = option.ExecutablePath,
        };
        if (dialog.ShowDialog(this) == true)
        {
            option.ExecutablePath = dialog.FileName;
        }
    }

    private void CustomizeTheme_Click(object sender, RoutedEventArgs e)
    {
        var editor = new ThemeEditorWindow(Settings.CustomTheme)
        {
            Owner = this
        };
        if (editor.ShowDialog() == true)
        {
            Settings.CustomTheme = editor.Palette;
            SelectTheme("Custom");
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (TryCommit())
        {
            DialogResult = true;
        }
    }

    private bool TryParseInteger(
        TextBox input,
        int minimum,
        int maximum,
        string message,
        out int value)
    {
        if (int.TryParse(
                input.Text,
                NumberStyles.Integer,
                CultureInfo.CurrentCulture,
                out value) &&
            value >= minimum &&
            value <= maximum)
        {
            return true;
        }

        ReportInvalid(SettingsCategory.Sessions, input, message);
        return false;
    }

    private bool TryParseNumber(
        TextBox input,
        double minimum,
        double maximum,
        string message,
        out double value)
    {
        if (double.TryParse(
                input.Text,
                NumberStyles.Float,
                CultureInfo.CurrentCulture,
                out value) &&
            double.IsFinite(value) &&
            value >= minimum &&
            value <= maximum)
        {
            return true;
        }

        ReportInvalid(SettingsCategory.Sessions, input, message);
        return false;
    }

    private void ReportInvalid(
        SettingsCategory category,
        IInputElement? input,
        string message)
    {
        SelectCategory(category);
        AppMessageBox.Show(
            this,
            message,
            DialogTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        input?.Focus();
    }

    private static string NormalizeTheme(string? value)
    {
        return value is "System" or "Light" or "Dark" or "Custom"
            ? value
            : "System";
    }

    private static string FindConfiguredPath(
        WorkspaceSettings settings,
        TerminalBackendDescriptor backend)
    {
        var configured = settings.TerminalBackendPaths
            .FirstOrDefault(pair => pair.Key.Equals(
                backend.Id,
                StringComparison.OrdinalIgnoreCase))
            .Value;
        if (backend.Id.Equals(
                BuiltInTerminalBackends.PuttyBackendId,
                StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(configured))
        {
            configured = settings.PuttyPath;
        }

        return configured ?? string.Empty;
    }

    private static void RemoveBackendPath(
        WorkspaceSettings settings,
        string backendId)
    {
        foreach (var key in settings.TerminalBackendPaths.Keys
            .Where(key => key.Equals(
                backendId,
                StringComparison.OrdinalIgnoreCase))
            .ToArray())
        {
            settings.TerminalBackendPaths.Remove(key);
        }
    }

    private sealed record LabeledOption<T>(T Value, string Label)
    {
        public override string ToString()
        {
            return Label;
        }
    }

    private sealed class TerminalExecutableOption(
        TerminalBackendAdapterRegistration registration,
        string executablePath,
        bool isRequired)
        : INotifyPropertyChanged
    {
        private string _executablePath = executablePath;

        public TerminalBackendAdapterRegistration Registration { get; } =
            registration;

        public bool IsRequired { get; } = isRequired;

        public string Label =>
            $"{Registration.Descriptor.DisplayName} executable" +
            (IsRequired ? string.Empty : " (optional)");

        public string PathAutomationId =>
            Registration.Descriptor.Id.Equals(
                BuiltInTerminalBackends.PuttyBackendId,
                StringComparison.OrdinalIgnoreCase)
                ? "SettingsPuttyPathTextBox"
                : $"SettingsTerminalPath-{Registration.Descriptor.Id}";

        public string BrowseAutomationId =>
            Registration.Descriptor.Id.Equals(
                BuiltInTerminalBackends.PuttyBackendId,
                StringComparison.OrdinalIgnoreCase)
                ? "SettingsBrowsePuttyButton"
                : $"SettingsBrowseTerminal-{Registration.Descriptor.Id}";

        public string ExecutablePath
        {
            get => _executablePath;
            set
            {
                if (string.Equals(
                        _executablePath,
                        value,
                        StringComparison.Ordinal))
                {
                    return;
                }

                _executablePath = value;
                OnPropertyChanged();
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void OnPropertyChanged(
            [CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(
                this,
                new PropertyChangedEventArgs(propertyName));
        }
    }
}
