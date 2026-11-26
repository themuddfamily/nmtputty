using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;

namespace NmTputty.App;

// Command surfaces: the command palette, configured toolbar actions,
// keyboard shortcuts and application hotkeys. Every surface resolves the
// command it runs from the shell command registry.
public partial class MainWindow
{
    private void ShowCommandPalette()
    {
        if (Shell.IsClosing)
        {
            return;
        }

        var descriptors = Shell.Commands.DescribeListed();
        var palette = new CommandPaletteWindow(descriptors)
        {
            Owner = this,
        };
        if (palette.ShowDialog() != true ||
            string.IsNullOrWhiteSpace(palette.SelectedCommandId))
        {
            return;
        }

        // The palette acts on the availability it displayed.
        var selected = descriptors.Single(
            descriptor => descriptor.Id == palette.SelectedCommandId);
        if (!selected.IsAvailable)
        {
            return;
        }

        Shell.Commands.Invoke(selected.Id);
    }

    /// <summary>
    /// Re-queries availability on every surface bound to a shell command
    /// (menus, buttons, toolbar actions) and refreshes toolbar explanations.
    /// </summary>
    private void RefreshCommandAvailability()
    {
        Shell.Commands.RefreshAvailability();
        foreach (var (commandId, button) in _toolbarCommandButtons)
        {
            if (!Shell.Commands.TryGet(commandId, out var command) || !command.IsListed)
            {
                const string unavailable =
                    "This saved command is not installed. " +
                    "Open Toolbar actions to remove it.";
                button.IsEnabled = false;
                button.ToolTip = unavailable;
                AutomationProperties.SetHelpText(button, unavailable);
                continue;
            }

            var descriptor = command.Describe();
            button.ToolTip = ToolbarCommandPresentation.ToolTipFor(descriptor);
            AutomationProperties.SetHelpText(
                button,
                ToolbarCommandPresentation.HelpTextFor(descriptor));
        }
    }

    private void RebuildToolbarActions()
    {
        ToolbarActionsPanel.Children.Clear();
        _toolbarCommandButtons.Clear();
        foreach (var commandId in
                 _document.ShellPreferences.ToolbarCommandIds)
        {
            var command = Shell.Commands.TryGet(commandId, out var found) && found.IsListed
                ? found
                : null;
            var button = new Button
            {
                Margin = new Thickness(0, 0, 4, 0),
                Content = CreateToolbarCommandContent(commandId, command),
                Tag = commandId,
                Command = command,
            };
            if (commandId != ShellCommandIds.ServerConnect)
            {
                button.SetResourceReference(StyleProperty, "IconButtonStyle");
            }

            AutomationProperties.SetAutomationId(
                button,
                ToolbarCommandPresentation.AutomationIdFor(commandId));
            AutomationProperties.SetName(
                button,
                command?.DisplayName ??
                    $"Unavailable toolbar command {commandId}");
            ToolbarActionsPanel.Children.Add(button);
            _toolbarCommandButtons.Add(commandId, button);
        }

        RefreshCommandAvailability();
    }

    private static object CreateToolbarCommandContent(
        string commandId,
        ShellCommand? command)
    {
        var glyph = new TextBlock
        {
            Text = command?.Glyph ?? ToolbarCommandPresentation.UnknownCommandGlyph,
        };
        glyph.SetResourceReference(StyleProperty, "IconGlyph");
        if (commandId != ShellCommandIds.ServerConnect)
        {
            return glyph;
        }

        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
        };
        glyph.Margin = new Thickness(0, 0, 6, 0);
        panel.Children.Add(glyph);
        panel.Children.Add(new TextBlock { Text = "Connect" });
        return panel;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        _ = sender;
        var tree = Shell.ServerTree;
        if (ServerTree.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A)
        {
            tree.SetHighlights(tree.VisibleNodes().Select(ServerTreeViewModel.ItemId).ToArray());
            e.Handled = true;
        }
        else if (ServerTree.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Space && tree.SelectedItem is { } highlighted)
        {
            tree.Highlight(highlighted, control: true, shift: false);
            e.Handled = true;
        }
        else if (ServerTree.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Enter)
        {
            Shell.Commands.Invoke(ShellCommandIds.ServerConnect);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
            && e.Key == Key.OemComma)
        {
            Shell.Commands.Invoke(ShellCommandIds.ToolsAppearance);
            e.Handled = true;
        }
        else if (ServerTree.IsKeyboardFocusWithin &&
            Keyboard.Modifiers == ModifierKeys.Control &&
            e.Key == Key.C)
        {
            Shell.Commands.Invoke(ShellAuxiliaryCommandIds.ServerCopy);
            e.Handled = true;
        }
        else if (ServerTree.IsKeyboardFocusWithin &&
                 Keyboard.Modifiers == ModifierKeys.Control &&
                 e.Key == Key.V)
        {
            Shell.Commands.Invoke(ShellAuxiliaryCommandIds.ServerPaste);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && ServerTree.IsKeyboardFocusWithin)
        {
            Shell.Commands.Invoke(ShellCommandIds.ServerDelete);
            e.Handled = true;
        }
    }

    private void InstallHotkeys()
    {
        if (_hotkeyService is not null)
        {
            return;
        }

        try
        {
            _hotkeyService = new ApplicationHotkeyService(
                Dispatcher,
                OwnsHotkeyForegroundProcess,
                ExecuteHotkey,
                action => action != HotkeyAction.TerminalMenu || IsTerminalFocused());
            _hotkeyService.UpdateBindings(_document.Settings.Hotkeys);
            _hotkeyService.Install();
        }
        catch (Win32Exception exception)
        {
            _hotkeyService?.Dispose();
            _hotkeyService = null;
            StatusText.Text = $"Hotkeys unavailable: {exception.Message}";
        }
    }

    private bool OwnsHotkeyForegroundProcess(uint processId)
    {
        if (HotkeyForegroundScope.IsApplicationProcess(
                processId,
                unchecked((uint)Environment.ProcessId),
                IsActive || _serverToolPane.IsFloatingWindowActive || _sessionsToolPane.IsFloatingWindowActive))
        {
            return true;
        }

        return Sessions.Any(
            session => HotkeyForegroundScope.IsTerminalProcess(
                processId,
                session.Host.ProcessId,
                session.Host.IsAttached,
                session.LifecycleSnapshot.Phase ==
                    TerminalLifecyclePhase.Running));
    }

    /// <summary>
    /// Runs the shell command bound to a hotkey. Like menu items, hotkeys
    /// run the action directly; each action checks its own preconditions.
    /// </summary>
    private void ExecuteHotkey(HotkeyAction action)
    {
        if (Shell.IsClosing)
        {
            return;
        }

        Shell.Commands.Invoke(HotkeyCommandRouting.CommandIdFor(action));
    }

    private void UpdateHotkeyLabels()
    {
        ConnectHighlightedMenu.InputGestureText = string.IsNullOrEmpty(HotkeyLabel(HotkeyAction.ConnectSelected)) ? "Enter" : HotkeyLabel(HotkeyAction.ConnectSelected);
        DeleteServersMenu.InputGestureText = string.IsNullOrEmpty(HotkeyLabel(HotkeyAction.DeleteServers)) ? "Delete" : HotkeyLabel(HotkeyAction.DeleteServers);
        ExportServersMenu.InputGestureText = HotkeyLabel(HotkeyAction.ExportTree);
        SetCheckedCredentialsMenu.InputGestureText = HotkeyLabel(HotkeyAction.UpdateCheckedServers);
        ToggleSessionsPaneMenu.InputGestureText = HotkeyLabel(HotkeyAction.ToggleSessionsPane);
        BuildImportMenu();
        NewServerMenu.InputGestureText = HotkeyLabel(HotkeyAction.NewServer);
        NewFolderMenu.InputGestureText = HotkeyLabel(HotkeyAction.NewFolder);
        EditTreeItemMenu.InputGestureText = HotkeyLabel(HotkeyAction.ServerProperties);
        DuplicateTreeItemMenu.InputGestureText = HotkeyLabel(HotkeyAction.DuplicateServer);
        RenameSessionMenu.InputGestureText = HotkeyLabel(HotkeyAction.RenameSession);
        TerminalSettingsMenu.InputGestureText = HotkeyLabel(HotkeyAction.TerminalSettings);
        DetachSessionMenu.InputGestureText = HotkeyLabel(HotkeyAction.DetachSession);
        CommandPaletteMenu.InputGestureText =
            HotkeyLabel(HotkeyAction.CommandPalette);
        NextSessionMenu.InputGestureText = HotkeyLabel(HotkeyAction.NextSession);
        PreviousSessionMenu.InputGestureText = HotkeyLabel(HotkeyAction.PreviousSession);
        QuickConnectMenu.InputGestureText = HotkeyLabel(HotkeyAction.FocusQuickConnect);
        FocusServerTreeMenu.InputGestureText = HotkeyLabel(HotkeyAction.FocusServerTree);
        FocusTerminalMenu.InputGestureText = HotkeyLabel(HotkeyAction.FocusTerminal);
        CloseSessionMenu.InputGestureText = HotkeyLabel(HotkeyAction.CloseSession);
        ReconnectSessionMenu.InputGestureText = HotkeyLabel(HotkeyAction.ReconnectSession);
        ShowServerTreeMenu.InputGestureText = HotkeyLabel(HotkeyAction.ToggleServerTree);
        SendScriptMenu.InputGestureText = HotkeyLabel(HotkeyAction.SendScript);
        DuplicateSessionMenu.InputGestureText = HotkeyLabel(HotkeyAction.DuplicateSession);
        ConnectCheckedMenu.InputGestureText = HotkeyLabel(HotkeyAction.ConnectChecked);
    }

    private string HotkeyLabel(HotkeyAction action)
    {
        return _document.Settings.Hotkeys.GetValueOrDefault(action, string.Empty);
    }
}
