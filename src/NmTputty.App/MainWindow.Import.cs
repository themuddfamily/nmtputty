using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.App.Services;
using NmTputty.App.Views;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;

namespace NmTputty.App;

// Import and export: connection-source synchronization, server-tree files and
// MTPuTTY XML.
public partial class MainWindow
{
    private async void ImportPuttySessions()
    {
        await SynchronizeConnectionSourceByIdAsync(
            BuiltInConnectionSourceIds.PuttyRegistry);
    }

    private async void ImportConnectionSource_Click(
        object sender,
        RoutedEventArgs e)
    {
        _ = e;
        if (sender is not FrameworkElement { Tag: string sourceId })
        {
            return;
        }

        await SynchronizeConnectionSourceByIdAsync(sourceId);
    }

    private async void ImportKittySessionsCommand()
    {
        await SynchronizeConnectionSourceByIdAsync(
            BuiltInConnectionSourceIds.KittyRegistry);
    }

    private async Task SynchronizeConnectionSourceByIdAsync(string sourceId)
    {
        if (!_connectionSources.TryGet(sourceId, out var source))
        {
            AppMessageBox.Show(
                this,
                "The selected connection source is no longer registered.",
                "Import saved sessions",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        await SynchronizeConnectionSourceAsync(source);
    }

    private async Task SynchronizeConnectionSourceAsync(
        IConnectionSource source)
    {
        var descriptor = source.Descriptor;
        var dialogTitle =
            $"Import {descriptor.DisplayName} saved sessions";
        ConnectionSourceSynchronizationResult synchronization;
        try
        {
            synchronization = await _connectionSourceSynchronization
                .SynchronizeAsync(_document, source);
        }
        catch (ConnectionSourceReadException exception)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                dialogTitle,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                dialogTitle,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return;
        }

        var sourceImport = synchronization.SourceImport;
        var skippedEntries = ConnectionSourceDiagnosticCount(
            sourceImport,
            PuttySessionImporter.SkippedEntryDiagnostic);
        var defaultedProtocols = ConnectionSourceDiagnosticCount(
            sourceImport,
            PuttySessionImporter.DefaultedProtocolDiagnostic);
        var clearedInvalidPorts = ConnectionSourceDiagnosticCount(
            sourceImport,
            PuttySessionImporter.ClearedInvalidPortDiagnostic);
        if (synchronization.WorkspaceRefresh is null)
        {
            AppMessageBox.Show(
                this,
                $"No usable saved {descriptor.DisplayName} sessions were found " +
                "in that source." +
                (skippedEntries > 0
                    ? $" {skippedEntries} invalid or " +
                      "inaccessible entry or entries were skipped."
                    : string.Empty),
                dialogTitle,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var refreshResult = synchronization.WorkspaceRefresh;

        StatusText.Text = "Saved";
        RebuildTree();
        AppMessageBox.Show(
            this,
            $"Added {refreshResult.AddedProfiles} new " +
            $"{descriptor.DisplayName} session(s) and " +
            $"reloaded {refreshResult.RefreshedProfiles} existing profile(s)." +
            (refreshResult.UnchangedProfiles > 0
                ? $" {refreshResult.UnchangedProfiles} already matched."
                : string.Empty) +
            (refreshResult.SkippedImportedProfiles > 0
                ? $" {refreshResult.SkippedImportedProfiles} invalid session(s) were skipped."
                : string.Empty) +
            (skippedEntries > 0
                ? $" {skippedEntries} malformed or inaccessible " +
                  "source entry or entries were skipped."
                : string.Empty) +
            (defaultedProtocols > 0
                ? $" {defaultedProtocols} session(s) used SSH " +
                  "because their protocol was missing or invalid."
                : string.Empty) +
            (clearedInvalidPorts > 0
                ? $" {clearedInvalidPorts} invalid port value(s) " +
                  "were cleared."
                : string.Empty),
            dialogTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private static int ConnectionSourceDiagnosticCount(
        ConnectionSourceImport sourceImport,
        string code)
    {
        return sourceImport.Diagnostics
            .SingleOrDefault(diagnostic =>
                diagnostic.Code == code)
            ?.Count ?? 0;
    }

    private void BuildImportMenu()
    {
        ImportMenu.Items.Clear();
        foreach (var source in _connectionSources.Sources)
        {
            var descriptor = source.Descriptor;
            var menuItem = new MenuItem
            {
                Header = $"{descriptor.DisplayName} saved sessions…",
                Tag = descriptor.Id,
            };
            AutomationProperties.SetAutomationId(
                menuItem,
                $"ImportMenu.ConnectionSource.{descriptor.Id}");
            AutomationProperties.SetName(
                menuItem,
                $"Import {descriptor.DisplayName} saved sessions");
            AutomationProperties.SetHelpText(
                menuItem,
                $"Read {descriptor.DisplayName} saved sessions and " +
                "atomically add or refresh their profiles.");
            menuItem.Click += ImportConnectionSource_Click;
            ImportMenu.Items.Add(menuItem);
        }

        ImportMenu.Items.Add(new Separator());
        var mtputtyMenuItem = new MenuItem
        {
            Header = "MTPuTTY saved sessions…",
        };
        AutomationProperties.SetAutomationId(
            mtputtyMenuItem,
            "ImportMenu.Mtputty");
        AutomationProperties.SetName(
            mtputtyMenuItem,
            "Import MTPuTTY saved sessions");
        AutomationProperties.SetHelpText(
            mtputtyMenuItem,
            "Import folders and saved sessions from an MTPuTTY XML " +
            "configuration or exported tree.");
        mtputtyMenuItem.Click += ImportMtputty_Click;
        ImportMenu.Items.Add(mtputtyMenuItem);

        var nmtTreeMenuItem = new MenuItem
        {
            Header = "NMT PuTTY server tree…",
            InputGestureText = HotkeyLabel(HotkeyAction.ImportTree),
        };
        AutomationProperties.SetAutomationId(
            nmtTreeMenuItem,
            "ImportMenu.NmtputtyTree");
        AutomationProperties.SetName(
            nmtTreeMenuItem,
            "Import NMT PuTTY server tree");
        AutomationProperties.SetHelpText(
            nmtTreeMenuItem,
            "Import a server-tree file previously exported by NMT PuTTY.");
        nmtTreeMenuItem.Command = Shell.Commands[
            ShellAuxiliaryCommandIds.ServerImportTree].MenuCommand;
        ImportMenu.Items.Add(nmtTreeMenuItem);

        // Export lives beside the imports in Server > Import / Export.
        ImportMenu.Items.Add(new Separator());
        ImportMenu.Items.Add(ExportServersMenu);
    }

    private async void ImportTree()
    {
        await ImportTreeFileAsync(importMtputty: false);
    }

    private async void ImportMtputty_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await ImportTreeFileAsync(importMtputty: true);
    }

    private async Task ImportTreeFileAsync(bool importMtputty)
    {
        var dialog = new OpenFileDialog
        {
            Title = importMtputty
                ? "Import MTPuTTY saved sessions"
                : "Import NMT PuTTY server tree",
            DefaultExt = importMtputty
                ? ".xml"
                : ServerTreeFileService.DefaultExtension,
            Filter = importMtputty
                ? "MTPuTTY XML configuration or tree (*.xml)|*.xml|" +
                  "All files (*.*)|*.*"
                : "NMT PuTTY server tree (*.nmtptree.json)|*.nmtptree.json|" +
                  "JSON files (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (importMtputty)
        {
            ApplyMtputtyDialogDefault(dialog);
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            WorkspaceDocument imported;
            string? importNotice = null;
            if (importMtputty)
            {
                var legacy = await _mtputtyXmlImport.ImportFileAsync(
                    dialog.FileName);
                imported = legacy.Workspace;
                importNotice = BuildMtputtyImportNotice(legacy);
            }
            else
            {
                imported = await _treeFiles.ImportAsync(dialog.FileName);
            }

            const string autoLoginNotice =
                "Automatic login is disabled for every imported server. " +
                "Review the destination and re-enable it explicitly if needed.";
            importNotice = string.IsNullOrWhiteSpace(importNotice)
                ? autoLoginNotice
                : importNotice + " " + autoLoginNotice;
            var decision = new ServerTreeImportDecisionWindow(
                _document,
                imported,
                importNotice)
            {
                Owner = this
            };
            if (decision.ShowDialog() != true ||
                decision.Result is not { } result)
            {
                return;
            }

            if (!await CommitImportedTreeAsync(result.Workspace))
            {
                RebuildTree();
                return;
            }

            RebuildTree();
            var summary = result.Summary;
            StatusText.Text =
                $"Imported {summary.AddedFolders} folder(s) and " +
                $"{summary.AddedProfiles} server(s); " +
                $"replaced {summary.ReplacedFolders + summary.ReplacedProfiles}, " +
                $"skipped {summary.SkippedFolders + summary.SkippedProfiles}.";
        }
        catch (Exception exception)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                importMtputty
                    ? "MTPuTTY import failed"
                    : "Server-tree import failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private static void ApplyMtputtyDialogDefault(OpenFileDialog dialog)
    {
        var roamingApplicationData = Environment.GetFolderPath(
            Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(roamingApplicationData))
        {
            dialog.FileName =
                MtputtyConfigurationLocationPolicy.ConfigurationFileName;
            return;
        }

        var defaults =
            MtputtyConfigurationLocationPolicy.ResolveDialogDefaults(
                roamingApplicationData);
        dialog.InitialDirectory = defaults.InitialDirectory;
        dialog.FileName = defaults.FileName;
    }

    private static string BuildMtputtyImportNotice(
        MtputtyXmlImportResult result)
    {
        var text =
            $"MTPuTTY compatibility import read " +
            $"{result.Workspace.Folders.Count} folder(s) and " +
            $"{result.Workspace.Profiles.Count} server(s). " +
            "Legacy credentials, free-form command lines, scripts, " +
            "application settings, and layouts are never imported.";
        var ignored =
            result.IgnoredCredentialFields +
            result.IgnoredCommandLineFields +
            result.IgnoredAutomationFields;
        if (ignored > 0)
        {
            text +=
                $" Ignored {result.IgnoredCredentialFields} credential, " +
                $"{result.IgnoredCommandLineFields} command-line, and " +
                $"{result.IgnoredAutomationFields} automation field(s).";
        }

        if (result.SkippedUnsupportedNodes > 0 ||
            result.SkippedInvalidProfiles > 0)
        {
            text +=
                $" Skipped {result.SkippedUnsupportedNodes} unsupported " +
                $"node(s) and {result.SkippedInvalidProfiles} invalid " +
                "server(s).";
        }

        if (result.DefaultedProtocolProfiles > 0)
        {
            text +=
                $" {result.DefaultedProtocolProfiles} server(s) without an " +
                "explicit MTPuTTY connection type defaulted to SSH; review " +
                "them before connecting.";
        }

        return text;
    }

    private async void ExportTree()
    {
        var dialog = new SaveFileDialog
        {
            Title = "Export NMT PuTTY server tree",
            Filter =
                "NMT PuTTY server tree (*.nmtptree.json)|*.nmtptree.json|" +
                "JSON files (*.json)|*.json",
            DefaultExt = ServerTreeFileService.DefaultExtension,
            AddExtension = true,
            FileName = $"servers{ServerTreeFileService.DefaultExtension}",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            await _treeFiles.ExportAsync(dialog.FileName, _document);
            StatusText.Text =
                $"Exported {_document.Folders.Count} folder(s) and " +
                $"{_document.Profiles.Count} server(s). Automatic login is " +
                "disabled in the transfer file.";
        }
        catch (Exception exception)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Export failed",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
