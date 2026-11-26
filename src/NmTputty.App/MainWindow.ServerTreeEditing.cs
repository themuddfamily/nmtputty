using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.Views;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;

namespace NmTputty.App;

// Server tree editing: add, edit, duplicate, copy/paste and delete saved
// servers and folders.
public partial class MainWindow
{
    private async void AddFolder()
    {
        var parentId = Shell.ServerTree.SelectedItem?.Folder?.Id;
        var prompt = new PromptWindow("Add folder", "Folder name:")
        {
            Owner = this
        };
        if (prompt.ShowDialog() != true)
        {
            return;
        }

        var folder = new ConnectionFolder
        {
            Name = prompt.Value,
            ParentId = parentId
        };
        if (!await AppendTreeAsync([folder], []))
        {
            return;
        }

        RebuildTree();
    }

    private async void AddServer()
    {
        var profile = new ConnectionProfile
        {
            FolderId = Shell.ServerTree.SelectedItem?.Folder?.Id,
            TerminalBackendId = _terminalBackends.Descriptors.Default.Id,
            Port = 22
        };
        var editor = new ProfileEditorWindow(
            profile,
            _document.Folders,
            _scriptCompiler,
            _terminalBackends,
            ReadSavedSessionChoicesAsync)
        {
            Owner = this,
            Title = "Add server"
        };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        using var credential = editor.Credential;
        if (!await CommitProfileCredentialAsync(editor, () => AppendTreeAsync([], [editor.Profile])))
        {
            return;
        }

        RebuildTree();
    }

    private async Task<IReadOnlyList<ConnectionSourceItem>> ReadSavedSessionChoicesAsync(CancellationToken cancellationToken)
    {
        var choices = new List<ConnectionSourceItem>();
        foreach (var source in new IConnectionSource[] { new PuttySessionImporter(), PuttySessionImporter.CreateKitty() })
        {
            choices.Add(new ConnectionSourceItem("Default Settings", "Default Settings",
                source.Descriptor.Id == BuiltInConnectionSourceIds.KittyRegistry ? BuiltInTerminalBackends.KittyBackendId : null,
                "Default Settings", string.Empty, string.Empty, ConnectionProtocol.Ssh, null));
            var result = await source.ReadAsync(cancellationToken);
            choices.AddRange(result.Items);
        }

        return choices;
    }

    private async Task<bool> CommitProfileCredentialAsync(ProfileEditorWindow editor, Func<Task<bool>> save)
    {
        var result = await new ProfileCredentialCommitService(_credentialProvider)
            .CommitAsync(editor.Profile.Id, editor.CredentialChange, editor.Credential, save);
        if (result == ProfileCredentialCommitOutcome.Completed) return true;
        if (result != ProfileCredentialCommitOutcome.SaveFailed)
        {
            AppMessageBox.Show(this,
                result == ProfileCredentialCommitOutcome.RollbackFailed
                    ? "The change failed and the previous stored credential could not be restored. Review the stored credential before reconnecting."
                    : "The stored credential could not be changed. The profile was not saved.",
                "Server properties", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        return false;
    }

    private async void EditSelectedTreeItem()
    {
        if (Shell.ServerTree.SelectedItem?.Profile is ConnectionProfile profile)
        {
            await EditSavedProfileAsync(profile, "Edit server");
            return;
        }

        if (Shell.ServerTree.SelectedItem?.Folder is ConnectionFolder folder)
        {
            var properties = new FolderPropertiesWindow(folder.Name, folder.Color)
            {
                Owner = this
            };
            if (properties.ShowDialog() != true)
            {
                return;
            }

            if (!await UpdateSavedFolderAsync(
                folder.Id,
                properties.FolderName,
                properties.ColorTag))
            {
                RebuildTree();
                return;
            }

            RebuildTree();
        }
    }

    private async void ShowServerProperties()
    {
        if (Shell.ServerTree.SelectedItem?.Profile is not ConnectionProfile profile)
        {
            return;
        }

        await EditSavedProfileAsync(profile, "Server properties");
    }

    private async Task EditSavedProfileAsync(
        ConnectionProfile profile,
        string title)
    {
        var editor = new ProfileEditorWindow(
            profile,
            _document.Folders,
            _scriptCompiler,
            _terminalBackends,
            ReadSavedSessionChoicesAsync)
        {
            Owner = this,
            Title = title,
        };
        if (editor.ShowDialog() != true)
        {
            return;
        }

        CancelPostConnectAutomationForProfiles([profile.Id]);
        using var credential = editor.Credential;
        if (!await CommitProfileCredentialAsync(editor,
                () => UpdateSavedProfileAsync(profile.Id, editor.Profile)))
        {
            RebuildTree();
            return;
        }

        RebuildTree();
    }

    private async void DuplicateSelectedTreeItem()
    {
        var ids = Shell.ServerTree.HighlightedRoots();
        if (ids.Count == 0) return;
        try
        {
            var copies = await _treeCommit.DuplicateAsync(_document, ids, null, keepParents: true);
            RebuildTree(SearchText.Text, copies[0]);
            Shell.ServerTree.SetHighlights(copies);
            StatusText.Text = $"Duplicated {copies.Count} selected item(s).";
        }
        catch (Exception exception) { ShowWorkspaceSaveFailure(exception); }
    }

    private void CopyTreeItem()
    {
        if (Shell.ServerTree.SelectedItem is null)
        {
            StatusText.Text = "Select a server or folder to copy.";
            return;
        }

        try
        {
            var folders = new List<ConnectionFolder>();
            var profiles = new List<ConnectionProfile>();
            foreach (var id in Shell.ServerTree.HighlightedRoots())
            {
                if (_document.Profiles.SingleOrDefault(profile => profile.Id == id) is { } profile)
                {
                    var copiedProfile = profile.Copy();
                    copiedProfile.Id = Guid.NewGuid();
                    copiedProfile.FolderId = null;
                    profiles.Add(copiedProfile);
                }
                else if (_document.Folders.SingleOrDefault(folder => folder.Id == id) is { } folder)
                {
                    var copied = _treeOperations.DuplicateFolderTree(
                        folder.Id,
                        _document.Folders,
                        _document.Profiles);
                    var copiedRoot = copied.Folders.Single(item => item.ParentId == folder.ParentId);
                    copiedRoot.ParentId = null;
                    folders.AddRange(copied.Folders);
                    profiles.AddRange(copied.Profiles);
                }
            }

            var json = _treeExchange.ExportToJson(folders, profiles);
            var data = new DataObject();
            data.SetData(TreeClipboardFormat, json);
            Clipboard.SetDataObject(data, true);
            StatusText.Text = $"Copied {folders.Count} folder(s) and {profiles.Count} server(s).";
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or InvalidDataException or ExternalException)
        {
            StatusText.Text = $"Copy failed: {exception.Message}";
        }
    }

    private async void PasteTreeItem()
    {
        string? json;
        try
        {
            json = Clipboard.ContainsData(TreeClipboardFormat)
                ? Clipboard.GetData(TreeClipboardFormat) as string
                : null;
        }
        catch (ExternalException exception)
        {
            StatusText.Text = $"Clipboard unavailable: {exception.Message}";
            return;
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            StatusText.Text = "The clipboard does not contain an NMT PuTTY server or folder.";
            return;
        }

        var targetFolderId = Shell.ServerTree.SelectedItem?.Folder?.Id ??
            Shell.ServerTree.SelectedItem?.Profile?.FolderId;
        try
        {
            var imported = _treeExchange.ImportFromJson(json, targetFolderId);
            if (imported.Folders.Count > 0)
            {
                foreach (var importedRoot in imported.Folders.Where(folder => folder.ParentId == targetFolderId))
                    importedRoot.Name = WorkspaceNaming.UniqueFolderName(_document.Folders, importedRoot.Name + " copy", targetFolderId);
            }
            else
            {
                foreach (var profile in imported.Profiles)
                {
                    profile.Name = WorkspaceNaming.UniqueProfileName(_document.Profiles, profile.Name + " copy");
                }
            }

            if (!await AppendTreeAsync(
                imported.Folders,
                imported.Profiles))
            {
                return;
            }

            RebuildTree(SearchText.Text);
            StatusText.Text = $"Pasted {imported.Folders.Count} folder(s) and " +
                $"{imported.Profiles.Count} server(s).";
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or InvalidDataException)
        {
            StatusText.Text = $"Paste failed: {exception.Message}";
        }
    }

    private async void DeleteSelectedTreeItems()
    {
        var roots = Shell.ServerTree.HighlightedRoots().ToHashSet();
        if (roots.Count == 0)
        {
            return;
        }

        var rootProfile = _document.Profiles.FirstOrDefault(profile => roots.Contains(profile.Id));
        var rootFolder = _document.Folders.FirstOrDefault(folder => roots.Contains(folder.Id));
        var name = rootProfile?.Name ?? rootFolder?.Name ?? string.Empty;
        var description = rootFolder is null
            ? $"Delete server '{name}'?"
            : $"Delete folder '{name}' and every server and subfolder inside it?";
        if (Shell.ServerTree.HighlightedIds.Count > 1) description = $"Delete {Shell.ServerTree.HighlightedIds.Count} highlighted items and all servers and subfolders inside selected folders?";
        if (AppMessageBox.Show(
                this,
                description,
                "Delete",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            return;
        }

        var folderIdsToDelete = _document.Folders.Where(folder => roots.Contains(folder.Id))
            .SelectMany(folder => Shell.ServerTree.GetDescendantFolderIds(folder.Id)).ToHashSet();
        var profilesToDelete = _document.Profiles.Where(profile => roots.Contains(profile.Id) ||
            profile.FolderId is Guid parent && folderIdsToDelete.Contains(parent)).ToArray();
        var forgetCredentials = false;
        if (profilesToDelete.Length > 0)
        {
            var credentialDecision = AppMessageBox.Show(
                this,
                $"Also forget any {CredentialProviderName} entries for " +
                $"{profilesToDelete.Length} deleted server(s)?",
                "Delete stored credentials",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);
            if (credentialDecision == MessageBoxResult.Cancel)
            {
                return;
            }

            forgetCredentials = credentialDecision == MessageBoxResult.Yes;
        }

        CancelPostConnectAutomationForProfiles(
            profilesToDelete.Select(profile => profile.Id));
        if (!await RemoveTreeAsync(
            folderIdsToDelete,
            profilesToDelete.Select(profile => profile.Id),
            forgetCredentials
                ? profilesToDelete.Select(profile => profile.Id)
                : []))
        {
            return;
        }

        Shell.ServerTree.SelectedItem = null;
        RebuildTree();
        if (forgetCredentials)
        {
            var pendingCount = await RetryPendingCredentialDeletionsAsync();
            if (pendingCount > 0)
            {
                AppMessageBox.Show(
                    this,
                    $"{pendingCount} credential entry or entries could not " +
                    "be forgotten yet. NMT PuTTY saved the cleanup request " +
                    "and will retry it automatically.",
                    "Delete stored credentials",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }
}
