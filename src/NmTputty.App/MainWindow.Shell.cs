using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Shell chrome: help, tool panes, settings, theme and layout menus, the Start
// page, sidebar visibility and shell preferences.
public partial class MainWindow
{
    private void ShowScriptReference() =>
        new ScriptReferenceWindow { Owner = this }.ShowDialog();

    private void CheckForUpdates() =>
        new UpdateCheckWindow { Owner = this }.ShowDialog();

    private async void FindOpenSession()
    {
        if (!_document.ShellPreferences.SessionsToolPane.IsVisible)
            await SaveToolPanePreferencesAsync(_document.ShellPreferences with
            { SessionsToolPane = _document.ShellPreferences.SessionsToolPane with { IsVisible = true } });
        _sessionsToolPane.FocusPane();
        _sessionsPane.FocusSearch();
    }

    private async void ToggleSessionsPane()
    {
        var state = _document.ShellPreferences.SessionsToolPane;
        await SaveToolPanePreferencesAsync(_document.ShellPreferences with { SessionsToolPane = state with { IsVisible = !state.IsVisible } });
        if (!state.IsVisible) { _sessionsToolPane.FocusPane(); _sessionsPane.FocusSearch(); }
    }

    private async void ServerToolPane_Changed(ToolPanePreferences state) => await SaveToolPanePreferencesAsync(
        _document.ShellPreferences with
        {
            ServerToolPane = state,
            ShowSidebar = state.IsVisible,
            SidebarWidth = state.Width,
            SidebarPlacement = state.Dock == ToolPaneDock.Right ? SidebarPlacement.Right : SidebarPlacement.Left
        });

    private async void SessionsToolPane_Changed(ToolPanePreferences state) => await SaveToolPanePreferencesAsync(
        _document.ShellPreferences with { SessionsToolPane = state });

    private async Task SaveToolPanePreferencesAsync(ShellPreferences preferences)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var previous = _document.ShellPreferences;
        _document.ShellPreferences = preferences;
        if (!await SaveWorkspaceAsync()) _document.ShellPreferences = previous;
        ApplyShellPreferences();
    }

    private void ApplyToolPanePreferences()
    {
        var preferences = _document.ShellPreferences;
        _serverToolPane.Apply((preferences.ServerToolPane ?? new ToolPanePreferences()) with
        {
            IsVisible = preferences.ShowSidebar,
            Dock = preferences.SidebarPlacement == SidebarPlacement.Right ? ToolPaneDock.Right : ToolPaneDock.Left,
            Width = preferences.SidebarWidth
        });
        _sessionsToolPane.Apply(preferences.SessionsToolPane);
        ApplySessionsToolPaneSize();
    }

    private void ApplySessionsToolPaneSize()
    {
        var state = _sessionsToolPane.State;
        var bottom = state.Dock == ToolPaneDock.Bottom;
        DockPanel.SetDock(_sessionsToolPane.View, bottom ? Dock.Bottom : state.Dock == ToolPaneDock.Left ? Dock.Left : Dock.Right);
        _sessionsToolPane.View.Width = bottom ? double.NaN : _sessionsToolPane.IsAutoHideCollapsed ? 32 : state.Width;
        _sessionsToolPane.View.Height = bottom ? _sessionsToolPane.IsAutoHideCollapsed ? 28 : state.Height : double.NaN;
    }

    private void ShowGettingStarted() =>
        ShowHelp("Getting started", "Create a server from Server → Add server, or use Quick connect for an unsaved connection. " +
            "Import saved PuTTY sessions from Server → Import / Export. Double-click a server to connect.\n\n" +
            "Drag tabs to reorder or dock them at a pane edge. Session actions include reconnect, rename, duplicate and detach. " +
            "Use Quick Send for one command/key, or Send Script for a sequence and chosen recipients.\n\n" +
            "Open Tools → Settings to customize the workspace (Appearance, Ctrl+Shift+,), hotkeys, the toolbar, and session restoration and reconnect. " +
            "Stored credentials are managed through Windows Credential Manager.");

    private void ShowFrequentlyAskedQuestions() =>
        ShowHelp("Frequently asked questions", "Do I need PuTTY?\nYes. Install PuTTY or KiTTY and set its executable in Settings.\n\n" +
            "Where are my settings?\nThe workspace path is shown in the status bar. Portable mode stores the workspace beside NMT PuTTY. " +
            "Stored credentials stay in Windows Credential Manager.\n\n" +
            "How do I broadcast?\nIn the Send bar, send to All sessions or Choose… targets (a warning banner and outlines show every target), or select recipients in Send Script. " +
            "Choose Help → Script commands and keys for supported directives.\n\n" +
            "How do I use MTPuTTY data?\nImport → MTPuTTY saved sessions imports endpoints and folders. " +
            "Review credentials, arguments and scripts separately after migration.\n\n" +
            "How do I restore sessions?\nEnable session restoration in Settings before quitting.");

    private void ShowHelp(string title, string text) => new HelpWindow(title, text) { Owner = this }.ShowDialog();

    private async void OpenSettings()
    {
        await ShowSettingsAsync(initialCategory: null);
    }

    private async void OpenAppearanceSettings()
    {
        await ShowSettingsAsync(SettingsCategory.Appearance);
    }

    private async void OpenToolbarSettings()
    {
        await ShowSettingsAsync(SettingsCategory.Toolbar);
    }

    private async void OpenHotkeySettings()
    {
        await ShowSettingsAsync(SettingsCategory.Hotkeys);
    }

    /// <summary>
    /// Opens the unified Settings window and applies every category as one
    /// workspace transaction, rolling all of them back if saving fails.
    /// Returns the accepted settings, or <see langword="null"/> when the
    /// window was cancelled.
    /// </summary>
    private async Task<WorkspaceSettings?> ShowSettingsAsync(
        SettingsCategory? initialCategory,
        TerminalBackendDescriptor? requiredBackend = null)
    {
        var settings = new SettingsWindow(
            _document.Settings,
            _document.ShellPreferences,
            _credentialProviderDescriptor,
            Shell.Commands.DescribeListed(),
            initialCategory,
            requiredBackend?.Id,
            _terminalBackends)
        {
            Owner = this
        };
        if (settings.ShowDialog() != true)
        {
            return null;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        var previousSettings = _document.Settings;
        var previousShellPreferences = _document.ShellPreferences;
        _document.Settings = settings.Settings;
        _document.ShellPreferences = settings.ShellPreferences;
        if (requiredBackend is not null &&
            TerminalExecutableResolver.Find(
                _document.Settings,
                requiredBackend) is { } located)
        {
            TerminalExecutableResolver.Remember(
                _document.Settings,
                requiredBackend,
                located);
        }

        ApplySettingsWindowResult();
        if (!await SaveWorkspaceAsync())
        {
            _document.Settings = previousSettings;
            _document.ShellPreferences = previousShellPreferences;
            ApplySettingsWindowResult();
        }

        foreach (var session in Sessions)
        {
            var policy = TerminalReconnectSettings.ForProfile(_document.Settings, session.Profile, session.CanRelaunch);
            if (!policy.Enabled && session.LifecycleSnapshot.Phase == TerminalLifecyclePhase.Reconnecting)
            {
                session.Coordinator.CancelCurrentOperation();
            }

            session.Coordinator.Machine.UpdatePolicies(policy,
                TerminalReconnectSettings.ExitPolicy(_document.Settings, session.Profile, session.CanRelaunch));
        }

        return settings.Settings;
    }

    private void ApplySettingsWindowResult()
    {
        ThemeService.Apply(
            _document.Settings.Theme,
            _document.Settings.CustomTheme);
        UpdateThemeMenuChecks();
        UpdateLayoutMenuChecks();
        UpdateSessionVisibility();
        ApplyShellPreferences();
        RebuildTree(SearchText.Text);
        _hotkeyService?.UpdateBindings(_document.Settings.Hotkeys);
        UpdateHotkeyLabels();
    }

    private async void Theme_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string theme })
        {
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        var previousTheme = _document.Settings.Theme;
        _document.Settings.Theme = theme;
        ThemeService.Apply(theme, _document.Settings.CustomTheme);
        UpdateThemeMenuChecks();
        if (!await SaveWorkspaceAsync())
        {
            _document.Settings.Theme = previousTheme;
            ThemeService.Apply(
                previousTheme,
                _document.Settings.CustomTheme);
            UpdateThemeMenuChecks();
        }
    }

    private async void ResetDockedLayout()
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var previousSettings = _document.Settings.Copy();
        var previousDockLayout = _document.DockLayout?.Copy();
        _document.DockLayout = _dockOperations.CreateBalanced(
            Sessions.Select(session => session.Id).ToArray());
        _document.Settings.TerminalLayout = TerminalLayoutMode.Docked;
        UpdateLayoutMenuChecks();
        UpdateSessionVisibility();
        if (!await SaveWorkspaceAsync())
        {
            _document.Settings = previousSettings;
            _document.DockLayout = previousDockLayout;
            UpdateLayoutMenuChecks();
            UpdateSessionVisibility();
            return;
        }

        StatusText.Text = "Docked layout reset.";
    }

    private void UpdateLayoutMenuChecks()
    {
        var layout = _document.Settings.TerminalLayout;
        SingleLayoutMenu.IsChecked = layout == TerminalLayoutMode.Single;
        GridLayoutMenu.IsChecked = layout == TerminalLayoutMode.Grid;
        ColumnsLayoutMenu.IsChecked = layout == TerminalLayoutMode.Columns;
        RowsLayoutMenu.IsChecked = layout == TerminalLayoutMode.Rows;
        DockedLayoutMenu.IsChecked = layout == TerminalLayoutMode.Docked;
    }

    private void UpdateThemeMenuChecks()
    {
        var theme = _document.Settings.Theme;
        LightThemeMenu.IsChecked = string.Equals(
            theme,
            "Light",
            StringComparison.OrdinalIgnoreCase);
        DarkThemeMenu.IsChecked = string.Equals(
            theme,
            "Dark",
            StringComparison.OrdinalIgnoreCase);
        SystemThemeMenu.IsChecked = string.Equals(
            theme,
            "System",
            StringComparison.OrdinalIgnoreCase);
        CustomThemeMenu.IsChecked = string.Equals(
            theme,
            "Custom",
            StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateEmptyState()
    {
        if (EmptyState is not null)
        {
            EmptyState.Visibility =
                (Shell.IsStartPageRequested || Sessions.Count == 0 && _document.ShellPreferences.ShowStartPage)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }
    }

    private void RefreshStartPage()
    {
        if (RecentConnectionsList is null) return;
        RecentConnectionsList.ItemsSource = _document.RecentConnections.ToArray();
        StartSessionCount.Text = $"{Sessions.Count} open session(s) · {_document.Profiles.Count} saved server(s)";
        ResumeSessionsButton.Visibility = Sessions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshStartPageLayout();
    }

    private void ShowStartPage()
    {
        ++_terminalFocusRequestGeneration;
        Shell.IsStartPageRequested = true;
        UpdateSessionVisibility();
        RecentConnectionsList.Focus();
    }

    private void ResumeSessions()
    {
        Shell.IsStartPageRequested = false;
        UpdateSessionVisibility();
        if (SessionStrip.SelectedItem is TerminalSessionViewModel session) QueueTerminalFocus(session);
    }

    private async void RecentConnection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RecentConnection recent }) return;
        var profile = _document.Profiles.FirstOrDefault(item => item.Id == recent.ProfileId) ?? recent.CreateProfile();
        await OpenSessionAsync(profile);
    }

    private async void ClearRecentConnections()
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var previous = _document.RecentConnections;
        _document.RecentConnections = [];
        if (!await SaveWorkspaceAsync()) _document.RecentConnections = previous;
        RefreshStartPage();
    }

    private async void ToggleToolbar()
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var previous = _document.ShellPreferences;
        _document.ShellPreferences = previous with { ShowToolbar = !previous.ShowToolbar };
        if (!await SaveWorkspaceAsync()) _document.ShellPreferences = previous;
        ApplyShellPreferences();
    }

    private void QuickHost_KeyDown(object sender, KeyEventArgs e)
    {
        _ = sender;
        if (e.Key == Key.Enter)
        {
            Shell.QuickConnect.OpenCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void FocusServerTree()
    {
        if (!_serverTreeVisible)
        {
            SetServerTreeVisible(true);
        }

        _serverToolPane.FocusPane();
        ServerTree.Focus();
    }

    private void ToggleServerTree()
    {
        SetServerTreeVisible(!_serverTreeVisible);
    }

    private void SetServerTreeVisible(bool visible, bool updatePane = true)
    {
        if (_serverToolPane is not null && updatePane && _serverToolPane.State.IsVisible != visible)
            _serverToolPane.Apply(_serverToolPane.State with { IsVisible = visible });
        var docked = visible && (_serverToolPane is null || _serverToolPane.State.Mode != ToolPaneMode.Floating);
        var autoHidden = _serverToolPane?.IsAutoHideCollapsed == true;
        var sidebarOnRight =
            _document.ShellPreferences.SidebarPlacement == SidebarPlacement.Right;
        var sidebarColumn = sidebarOnRight ? TerminalColumn : ServerColumn;
        var contentColumn = sidebarOnRight ? ServerColumn : TerminalColumn;
        if (_serverTreeVisible &&
            sidebarColumn.ActualWidth >=
                ShellPreferencesNormalizer.MinimumSidebarWidth &&
            double.IsFinite(sidebarColumn.ActualWidth))
        {
            _lastServerTreeWidth = sidebarColumn.ActualWidth;
        }

        _serverTreeVisible = visible;
        ServerColumn.MinWidth = 0;
        TerminalColumn.MinWidth = 0;
        sidebarColumn.MinWidth = docked
            ? autoHidden ? 32 : ShellPreferencesNormalizer.MinimumSidebarWidth
            : 0;
        sidebarColumn.Width = docked
            ? new GridLength(autoHidden ? 32 : Math.Max(
                ShellPreferencesNormalizer.MinimumSidebarWidth,
                _lastServerTreeWidth))
            : new GridLength(0);
        contentColumn.Width = new GridLength(1, GridUnitType.Star);
        ServerSplitterColumn.Width = docked && !autoHidden ? new GridLength(5) : new GridLength(0);
        ServerSplitter.Visibility = docked && !autoHidden ? Visibility.Visible : Visibility.Collapsed;
        ShowServerTreeMenu.IsChecked = visible;
    }

    private void ApplyShellPreferences()
    {
        var bottomTabs = _document.ShellPreferences.TabPlacement == SessionTabPlacement.Bottom;
        Grid.SetRow(SessionHeader, bottomTabs ? 1 : 0);
        Grid.SetRow(TerminalSurface, bottomTabs ? 0 : 1);
        TerminalPane.RowDefinitions[0].Height = bottomTabs ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        TerminalPane.RowDefinitions[1].Height = bottomTabs ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        _document.ShellPreferences = ShellPreferencesNormalizer.Normalize(
            _document.ShellPreferences);
        var preferences = _document.ShellPreferences;
        MainMenu.Visibility = preferences.ShowMainMenu
            ? Visibility.Visible
            : Visibility.Collapsed;
        Toolbar.Visibility = preferences.ShowToolbar
            ? Visibility.Visible
            : Visibility.Collapsed;
        RebuildToolbarActions();
        SessionNavigatorPanel.Visibility =
            preferences.ShowSessionNavigator
                ? Visibility.Visible
                : Visibility.Collapsed;
        Resources["TabCloseButtonVisibility"] = preferences.ShowTabCloseButtons
            ? Visibility.Visible
            : Visibility.Collapsed;
        ApplySendBarPreference(preferences);

        var sidebarOnRight =
            preferences.SidebarPlacement == SidebarPlacement.Right;
        Grid.SetColumn(_serverToolPane.View, sidebarOnRight ? 2 : 0);
        Grid.SetColumn(ServerSplitter, 1);
        Grid.SetColumn(TerminalPane, sidebarOnRight ? 0 : 2);
        ServerPane.Margin = sidebarOnRight
            ? new Thickness(3, 8, 8, 8)
            : new Thickness(8, 8, 3, 8);

        _lastServerTreeWidth = Math.Clamp(
            preferences.SidebarWidth,
            ShellPreferencesNormalizer.MinimumSidebarWidth,
            ShellPreferencesNormalizer.MaximumSidebarWidth);
        _serverTreeVisible = false;
        SetServerTreeVisible(preferences.ShowSidebar);
        ApplyToolPanePreferences();
        UpdateEmptyState();
        RefreshStartPage();
    }

    private void ShowAbout()
    {
        AppMessageBox.Show(
            this,
            "NMT PuTTY\n\nA modern, independent multi-tabbed PuTTY manager.\n" +
            "Built with .NET 8. PuTTY is not bundled and remains a separate project.\n\n" +
            $"Storage mode: {(_portable ? "Portable" : "Per-user")}",
            "About NMT PuTTY",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void ExitApplication()
    {
        Close();
    }

    private async void SetTerminalLayout(TerminalLayoutMode layout)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var previousSettings = _document.Settings.Copy();
        var previousDockLayout = _document.DockLayout?.Copy();
        CaptureTerminalPaneWeights();
        _document.Settings.TerminalLayout = layout;
        if (layout == TerminalLayoutMode.Docked)
        {
            _document.DockLayout = _dockOperations.Normalize(
                _document.DockLayout,
                Sessions.Select(session => session.Id).ToArray());
        }

        UpdateLayoutMenuChecks();
        UpdateSessionVisibility();
        if (!await SaveWorkspaceAsync())
        {
            _document.Settings = previousSettings;
            _document.DockLayout = previousDockLayout;
            UpdateLayoutMenuChecks();
            UpdateSessionVisibility();
        }
    }
}
