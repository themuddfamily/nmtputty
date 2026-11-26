using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.App.Views;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Services;
using NmTputty.Core.Sessions;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

public partial class MainWindow : Window
{
    private const string TreeClipboardFormat = "NMT PuTTY Server Tree v1";
    private readonly IWorkspaceStore _store;
    private readonly WorkspaceDocument _document;
    private readonly bool _portable;
    private readonly bool _firstRun;
    private bool _initialImportStarted;
    private readonly TerminalScriptCompiler _scriptCompiler;
    private readonly TerminalBackendAdapterCatalog _terminalBackends;
    private readonly OpenSessionOperations _openSessionOperations = new();
    private readonly SessionOrderOperations _sessionOrderOperations = new();
    private readonly BroadcastSelectionPersistence
        _broadcastSelectionPersistence = new();
    private readonly ConnectionTreeExchangeService _treeExchange = new();
    private readonly ServerTreeFileService _treeFiles = new();
    private readonly MtputtyXmlImportService _mtputtyXmlImport = new();
    private readonly WorkspaceTransactionGate _workspaceTransactions = new();
    private readonly WorkspaceTreeCommitService _treeCommit;
    private readonly ConnectionSourceSynchronizationService
        _connectionSourceSynchronization;
    private readonly ConnectionSourceCatalog _connectionSources;
    private readonly ConnectionTreeOperations _treeOperations = new();
    private readonly TerminalDockLayoutOperations _dockOperations = new();
    private readonly CredentialProviderCatalog _credentialProviders;
    private readonly ICredentialProvider _credentialProvider;
    private readonly CredentialProviderDescriptor _credentialProviderDescriptor;
    private readonly TerminalAutomationSink _automationSink;
    private readonly HashSet<Guid> _batchProfileIds = [];
    private readonly HashSet<Guid> _sessionsBeingRemoved = [];
    private readonly Dictionary<Guid, int> _treeOrderById = [];
    private readonly Dictionary<string, Button> _toolbarCommandButtons =
        new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, PostConnectAutomationRun>
        _postConnectAutomationRuns = [];
    private readonly Dictionary<Guid, long>
        _lastPostConnectLifecycleGenerationBySession = [];
    private readonly List<GridSplitter> _terminalSplitters = [];
    private readonly List<DockSplitterBinding> _dockSplitterBindings = [];
    private readonly List<FrameworkElement> _terminalStatePresenters = [];
    private readonly Dictionary<Guid, FrameworkElement> _terminalPaneTargets = [];
    private IReadOnlyList<TerminalDockPaneBounds> _dockDragPaneBounds = [];
    private ApplicationHotkeyService? _hotkeyService;
    private TreeItemViewModel? _selectedTreeItem;
    private IInputElement? _lastApplicationFocus;
    private readonly HashSet<Guid> _highlightedTreeIds = [];
    private Guid? _highlightAnchorId;
    private bool _changingTreeHighlight;
    private bool _rebuildingTree;
    private bool _showStartPage;
    private TreeItemViewModel? _treeDragCandidate;
    private TreeItemViewModel? _treeDropIndicatorTarget;
    private Point _treeDragStart;
    private TerminalSessionViewModel? _sessionDragCandidate;
    private TerminalSessionViewModel? _dockFallbackTarget;
    private TerminalSessionViewModel? _dockTargetSession;
    private TerminalDockEdge? _dockTargetEdge;
    private SendScriptWindow? _sendScriptWindow;
    private DockableToolPane _serverToolPane = null!;
    private DockableToolPane _sessionsToolPane = null!;
    private SessionsPane _sessionsPane = null!;
    private CancellationTokenSource? _quickSendCancellation;
    private FrameworkElement? _dockedLayoutRoot;
    private Point _sessionDragStart;
    private bool _closing;
    private bool _shutdownCommitted;
    private bool _restoringOpenSessions;
    private bool _serverTreeVisible = true;
    private bool _connectingBatch;
    private bool _updatingBatchSelection;
    private bool _updatingSessionSelection;
    private bool _applyingAccessibleTerminalPaneWeights;
    private bool _focusSessionAfterNavigatorCloses;
    private double _lastServerTreeWidth = 320;
    private int _activeTerminalSplitterDrags;
    private int _terminalColumnCount = 1;
    private int _terminalRowCount = 1;
    private long _terminalSplitterMeasureGeneration;
    private long _terminalSplitterSaveGeneration;
    private long _terminalFocusRequestGeneration;
    private Dictionary<TerminalLayoutMode, TerminalPaneLayout>?
        _pendingAccessibleTerminalPaneLayouts;
    private WindowState _lastNonMinimizedState = WindowState.Normal;

    private sealed record RegisteredShellCommand(
        ShellCommandDescriptor Descriptor,
        Action Execute);

    private enum TreeDropPlacement
    {
        Before,
        After,
        Inside,
    }

    private sealed record TreeDropAction(
        TreeItemViewModel? Target,
        TreeDropPlacement Placement,
        Guid? DestinationFolderId,
        Guid? RelativeItemId);

    private string CredentialProviderName =>
        _credentialProviderDescriptor.DisplayName;

    public MainWindow(
        IWorkspaceStore store,
        WorkspaceDocument document,
        bool portable,
        CredentialProviderCatalog? credentialProviders = null,
        AutomationDirectiveCatalog? automationDirectives = null,
        TerminalBackendAdapterCatalog? terminalBackends = null)
        : this(store, document, portable, false, credentialProviders, automationDirectives, terminalBackends)
    {
    }

    public MainWindow(
        IWorkspaceStore store,
        WorkspaceDocument document,
        bool portable,
        bool firstRun,
        CredentialProviderCatalog? credentialProviders = null,
        AutomationDirectiveCatalog? automationDirectives = null,
        TerminalBackendAdapterCatalog? terminalBackends = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _credentialProviders = credentialProviders ??
            new CredentialProviderCatalog(
                BuiltInCredentialProviderIds.WindowsCredentialManager,
                [new WindowsCredentialManagerProvider()]);
        _credentialProvider = _credentialProviders.DefaultProvider;
        _credentialProviderDescriptor =
            _credentialProviders.DefaultProviderDescriptor;
        _scriptCompiler = new TerminalScriptCompiler(
            automationDirectives);
        _terminalBackends = terminalBackends ??
            BuiltInTerminalBackends.Adapters;
        _treeCommit = new WorkspaceTreeCommitService(
            _store,
            _workspaceTransactions);
        _connectionSourceSynchronization =
            new ConnectionSourceSynchronizationService(_treeCommit);
        _connectionSources = new ConnectionSourceCatalog(
        [
            new PuttySessionImporter(),
            PuttySessionImporter.CreateKitty(),
        ]);
        _portable = portable;
        _firstRun = firstRun;
        InitializeComponent();
        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is not UIElement element || element is HwndHost || SessionStrip.IsKeyboardFocusWithin || SessionNavigator.IsKeyboardFocusWithin) return;
            if (!Sessions.Any(session => session.Host.View.IsKeyboardFocusWithin)) _lastApplicationFocus = element;
        }));
        WorkspaceGrid.Children.Remove(ServerPane);
        _serverToolPane = new DockableToolPane(this, "Servers", ServerPane, ServerToolPane_Changed, bottomAllowed: false);
        WorkspaceGrid.Children.Add(_serverToolPane.View);
        _serverToolPane.LayoutChanged += () => SetServerTreeVisible(_serverTreeVisible, updatePane: false);
        _sessionsPane = new SessionsPane(Sessions, session =>
        {
            _showStartPage = false;
            SessionStrip.SelectedItem = session;
            UpdateSessionVisibility();
            QueueTerminalFocus(session);
        });
        _sessionsToolPane = new DockableToolPane(this, "Open sessions", _sessionsPane, SessionsToolPane_Changed);
        ToolPaneLayout.Children.Insert(0, _sessionsToolPane.View);
        _sessionsToolPane.LayoutChanged += ApplySessionsToolPaneSize;
        _sessionsToolPane.ApplicationFocusChanged += element => _lastApplicationFocus = element;
        _serverToolPane.ApplicationFocusChanged += element => _lastApplicationFocus = element;
        Closed += (_, _) => _sessionsPane.Dispose();
        QuickSendText.ItemsSource = Enum.GetValues<TerminalAutomationKey>()
            .Select(TerminalAutomationKeys.DisplayName).ToArray();
        foreach (var key in Enum.GetValues<TerminalAutomationKey>().Where(key => key >= TerminalAutomationKey.CtrlA))
        {
            SendKeySelector.Items.Add(new ComboBoxItem
            {
                Content = TerminalAutomationKeys.DisplayName(key),
                Tag = key.ToString(),
            });
        }
        BuildImportMenu();
        DataContext = this;
        _automationSink = new TerminalAutomationSink(
            Dispatcher,
            ResolveAutomationEndpoint);
        var savedNativePlacement =
            ShellPreferencesNormalizer.NormalizeSavedPlacement(
                _document.ShellPreferences.WindowPlacement);
        if (savedNativePlacement is null)
        {
            ApplyWindowPlacement();
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            _lastNonMinimizedState = savedNativePlacement.IsMaximized
                ? WindowState.Maximized
                : WindowState.Normal;
        }

        ApplyShellPreferences();

        QuickProtocol.ItemsSource = ConnectionProtocolOption.All;
        QuickProtocol.SelectedItem = ConnectionProtocolOption.For(
            ConnectionProtocol.Ssh);
        var defaultBackend = _terminalBackends.Descriptors.Default;
        var detectedPutty = TerminalExecutableResolver.Find(
            _document.Settings,
            defaultBackend);
        if (detectedPutty is not null)
        {
            TerminalExecutableResolver.Remember(
                _document.Settings,
                defaultBackend,
                detectedPutty);
        }

        ThemeService.Apply(_document.Settings.Theme, _document.Settings.CustomTheme);
        UpdateThemeMenuChecks();
        UpdateLayoutMenuChecks();
        UpdateHotkeyLabels();
        WorkspaceText.Text = portable
            ? $"Portable · {_store.FilePath}"
            : _store.FilePath;
        RebuildTree();
        Sessions.CollectionChanged += (_, _) =>
        {
            RefreshTreeOpenIndicators();
            RefreshSessionColorTags();
        };
        Sessions.CollectionChanged += (_, _) =>
        {
            SessionNavigator.IsEnabled = Sessions.Count > 0;
            UpdateEmptyState();
            RefreshStartPage();
        };
        SessionNavigator.IsEnabled = false;
        UpdateEmptyState();
    }

    public ObservableCollection<TreeItemViewModel> TreeRoots { get; } = [];

    public ObservableCollection<TerminalSessionViewModel> Sessions { get; } = [];

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyToolPanePreferences();
        InstallHotkeys();
        if (_firstRun && !_initialImportStarted)
        {
            _initialImportStarted = true;
            try
            {
                var imported = await _connectionSourceSynchronization.SynchronizeAsync(_document, new PuttySessionImporter());
                RebuildTree();
                StatusText.Text = $"Imported {imported.SourceImport.Profiles.Count} saved PuTTY session(s).";
                if (imported.WorkspaceRefresh is null) await SaveWorkspaceAsync();
            }
            catch (Exception)
            {
                StatusText.Text = "Initial PuTTY import could not finish. Use Import → PuTTY saved sessions to try again.";
            }
        }
        var pendingCredentialDeletionCount =
            await RetryPendingCredentialDeletionsAsync();
        if (_document.ShellPreferences.WindowPlacement?.IsMaximized ??
            _document.Settings.IsWindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }

        if (pendingCredentialDeletionCount > 0)
        {
            StatusText.Text =
                $"{pendingCredentialDeletionCount} stored credential " +
                "deletion(s) remain pending and will be retried.";
        }
        else if (TerminalExecutableResolver.Find(
                _document.Settings,
                _terminalBackends.Descriptors.Default) is null)
        {
            StatusText.Text =
                $"Choose {_terminalBackends.Default.SuggestedExecutableFileName} " +
                "before connecting.";
        }

        if (_document.Settings.RestoreOpenSessions && _document.OpenSessions.Count > 0)
        {
            var activeSessionId = _document.ActiveSessionId;
            var restore = _document.OpenSessions
                .Select(state => new
                {
                    State = state,
                    Profile = _document.Profiles.FirstOrDefault(
                        profile => profile.Id == state.ProfileId)
                })
                .Where(item => item.Profile is not null)
                .ToArray();
            _restoringOpenSessions = true;
            try
            {
                foreach (var item in restore)
                {
                    await OpenSessionAsync(
                        item.Profile!,
                        item.State.Id,
                        item.State.Title,
                        item.State.IncludeInBroadcast);
                }
            }
            finally
            {
                _restoringOpenSessions = false;
                await Dispatcher.InvokeAsync(
                    UpdateSessionVisibility,
                    System.Windows.Threading.DispatcherPriority.Render);
            }

            var activeSession = Sessions.FirstOrDefault(session =>
                session.Id == activeSessionId);
            if (activeSession is not null)
            {
                SessionStrip.SelectedItem = activeSession;
                await Dispatcher.InvokeAsync(
                    UpdateSessionVisibility,
                    System.Windows.Threading.DispatcherPriority.Render);
            }
        }
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var parentId = _selectedTreeItem?.Folder?.Id;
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

    private async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        var profile = new ConnectionProfile
        {
            FolderId = _selectedTreeItem?.Folder?.Id,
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

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedTreeItem?.Profile is ConnectionProfile profile)
        {
            await EditSavedProfileAsync(profile, "Edit server");
            return;
        }

        if (_selectedTreeItem?.Folder is ConnectionFolder folder)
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

    private async void ServerProperties_Click(
        object sender,
        RoutedEventArgs e)
    {
        _ = sender;
        if (_selectedTreeItem?.Profile is not ConnectionProfile profile)
        {
            return;
        }

        await EditSavedProfileAsync(profile, "Server properties");
        e.Handled = true;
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

    private async void Duplicate_Click(object sender, RoutedEventArgs e)
    {
        var ids = HighlightedTreeRoots();
        if (ids.Count == 0) return;
        try
        {
            var copies = await _treeCommit.DuplicateAsync(_document, ids, null, keepParents: true);
            RebuildTree(SearchText.Text, copies[0]);
            SetTreeHighlights(copies);
            StatusText.Text = $"Duplicated {copies.Count} selected item(s).";
        }
        catch (Exception exception) { ShowWorkspaceSaveFailure(exception); }
    }

    private void CopyTreeItem_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedTreeItem is null)
        {
            StatusText.Text = "Select a server or folder to copy.";
            return;
        }

        try
        {
            var folders = new List<ConnectionFolder>();
            var profiles = new List<ConnectionProfile>();
            foreach (var id in HighlightedTreeRoots())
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

    private async void PasteTreeItem_Click(object sender, RoutedEventArgs e)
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

        var targetFolderId = _selectedTreeItem?.Folder?.Id ??
            _selectedTreeItem?.Profile?.FolderId;
        try
        {
            var imported = _treeExchange.ImportFromJson(json, targetFolderId);
            if (imported.Folders.Count > 0)
            {
                foreach (var importedRoot in imported.Folders.Where(folder => folder.ParentId == targetFolderId))
                    importedRoot.Name = MakeUniqueFolderName(importedRoot.Name + " copy", targetFolderId);
            }
            else
            {
                foreach (var profile in imported.Profiles)
                {
                    profile.Name = MakeUniqueProfileName(profile.Name + " copy");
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

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        var roots = HighlightedTreeRoots().ToHashSet();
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
        if (_highlightedTreeIds.Count > 1) description = $"Delete {_highlightedTreeIds.Count} highlighted items and all servers and subfolders inside selected folders?";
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
            .SelectMany(folder => GetDescendantFolderIds(folder.Id)).ToHashSet();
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

        _selectedTreeItem = null;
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

    private async void ImportPutty_Click(object sender, RoutedEventArgs e)
    {
        _ = e;
        var sourceId = sender is FrameworkElement { Tag: string taggedId }
            ? taggedId
            : BuiltInConnectionSourceIds.PuttyRegistry;
        await SynchronizeConnectionSourceByIdAsync(sourceId);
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
        nmtTreeMenuItem.Click += ImportTree_Click;
        ImportMenu.Items.Add(nmtTreeMenuItem);

        // Export lives beside the imports in Server > Import / Export.
        ImportMenu.Items.Add(new Separator());
        ImportMenu.Items.Add(ExportServersMenu);
    }

    private async void ImportTree_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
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

    private async void ExportTree_Click(object sender, RoutedEventArgs e)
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

    private async void Connect_Click(object sender, RoutedEventArgs e)
        => await ConnectHighlightedAsync();

    private async Task ConnectHighlightedAsync()
    {
        var roots = HighlightedTreeRoots().ToHashSet();
        if (roots.Count == 0) { StatusText.Text = "Highlight a server or folder to connect."; return; }
        if (roots.Count == 1 && _document.Profiles.SingleOrDefault(profile => roots.Contains(profile.Id)) is { } selected)
        {
            await OpenSessionAsync(selected);
            return;
        }
        await ConnectBatchAsync(_document.Profiles.Where(profile => _highlightedTreeIds.Contains(profile.Id)).Select(profile => profile.Id),
            _document.Folders.Where(folder => roots.Contains(folder.Id)).Select(folder => folder.Id), includeDisabledExplicitSelections: true);
    }

    private async void ConnectChecked_Click(object sender, RoutedEventArgs e)
    {
        var profiles = _document.Profiles
            .Where(profile => _batchProfileIds.Contains(profile.Id))
            .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        if (profiles.Length == 0)
        {
            StatusText.Text = "Check one or more servers in the tree first.";
            return;
        }

        await ConnectBatchAsync(
            profiles.Select(profile => profile.Id),
            []);
    }

    private async void SetCheckedCredentials_Click(
        object sender,
        RoutedEventArgs e)
    {
        var profiles = _document.Profiles
            .Where(profile => _batchProfileIds.Contains(profile.Id))
            .OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
        if (profiles.Length == 0)
        {
            StatusText.Text = "Check one or more servers in the tree first.";
            return;
        }

        if (profiles.Length > CredentialBulkUpdateService.MaximumTargets)
        {
            AppMessageBox.Show(
                this,
                $"Credential updates are limited to " +
                $"{CredentialBulkUpdateService.MaximumTargets} servers at a time.",
                "Set stored credentials",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var entry = new BulkCredentialUpdateWindow(
            profiles
                .Select(profile => string.IsNullOrWhiteSpace(profile.Host)
                    ? profile.Name
                    : $"{profile.Name} ({profile.Host})")
                .ToArray(),
            _credentialProviderDescriptor)
        {
            Owner = this
        };
        if (entry.ShowDialog() != true)
        {
            return;
        }

        CancelPostConnectAutomationForProfiles(
            profiles.Select(profile => profile.Id));
        using (entry.Credential)
        {
            using var transaction = await _workspaceTransactions.EnterAsync();
            var result = await new ProfileBulkUpdateService(_credentialProvider)
                .ApplyAsync(profiles, entry.Username, entry.Credential, SaveWorkspaceAsync);
            if (result.Outcome == ProfileBulkUpdateOutcome.Completed)
            {
                StatusText.Text = $"Updated {result.UsernameCount} username(s) and {result.Credentials?.UpdatedCount ?? 0} credential(s).";
            }
            else if (result.Outcome == ProfileBulkUpdateOutcome.RollbackFailed)
            {
                AppMessageBox.Show(this, "The update failed and recovery was incomplete. Review the selected usernames and stored credentials before reconnecting.",
                    "Update checked servers", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else if (result.Credentials is { } credentials)
            {
                PresentBulkCredentialUpdateResult(credentials);
            }

            RebuildTree();
        }
    }

    private async void QuickConnect_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(QuickHost.Text))
        {
            QuickHost.Focus();
            return;
        }

        int? port = null;
        if (!string.IsNullOrWhiteSpace(QuickPort.Text))
        {
            if (!int.TryParse(
                    QuickPort.Text,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsedPort) ||
                parsedPort is < 1 or > 65535)
            {
                AppMessageBox.Show(this, "Port must be between 1 and 65535.", "Quick connect");
                QuickPort.Focus();
                return;
            }

            port = parsedPort;
        }

        var profile = new ConnectionProfile
        {
            Name = QuickHost.Text.Trim(),
            Host = QuickHost.Text.Trim(),
            Protocol = QuickProtocol.SelectedItem is
                    ConnectionProtocolOption protocol
                ? protocol.Value
                : ConnectionProtocol.Ssh,
            Port = port,
            Username = QuickUsername.Text.Trim()
        };
        if (await OpenSessionAsync(profile))
        {
            QuickConnectPopup.IsOpen = false;
        }
        else
        {
            QuickHost.SelectAll();
        }
    }

    private async Task<bool> OpenSessionAsync(
        ConnectionProfile source,
        Guid? sessionId = null,
        string? restoredTitle = null,
        bool includeInBroadcast = true)
    {
        var backendSelection = source.ResolveTerminalBackend(
            _terminalBackends.Descriptors);
        if (!backendSelection.CanLaunch)
        {
            var requestedBackend = string.IsNullOrWhiteSpace(source.TerminalBackendId)
                ? _terminalBackends.Descriptors.Default.Id
                : source.TerminalBackendId;
            AppMessageBox.Show(
                this,
                $"Terminal backend '{requestedBackend}' is unavailable or cannot launch sessions.",
                "Cannot connect",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        var backend = backendSelection.Backend!;
        var registration = _terminalBackends.GetRequired(backend.Id);
        var terminalPath = await EnsureTerminalPathAsync(backend);
        if (terminalPath is null)
        {
            return false;
        }

        ILifecycleTerminalHost host;
        try
        {
            host = registration.CreateOwnedHost(
                terminalPath,
                source);
        }
        catch (Exception exception)
        {
            AppMessageBox.Show(this, exception.Message, "Cannot connect", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        var profile = source.Copy();
        var opened = await AddHostedSessionAsync(
            profile,
            host,
            true,
            sessionId,
            restoredTitle,
            includeInBroadcast);
        if (opened)
        {
            using var transaction = await _workspaceTransactions.EnterAsync();
            var previous = _document.RecentConnections;
            _document.RecentConnections = RecentConnectionHistory.Record(previous, source,
                _document.Profiles.Any(item => item.Id == source.Id), DateTimeOffset.UtcNow);
            if (!await SaveWorkspaceAsync()) _document.RecentConnections = previous;
            RefreshStartPage();
        }
        return opened;
    }

    private async Task ConnectBatchAsync(
        IEnumerable<Guid> selectedProfileIds,
        IEnumerable<Guid> selectedFolderIds,
        bool includeDisabledExplicitSelections = false)
    {
        if (_connectingBatch)
        {
            StatusText.Text = "A connection batch is already starting.";
            return;
        }

        ConnectionBatchPlan plan;
        try
        {
            var folders = _document.Folders
                .Select((folder, order) => new ConnectionFolderNode(
                    folder.Id,
                    folder.ParentId,
                    order,
                    folder.Name));
            var profileOrderOffset = _document.Folders.Count;
            var profiles = _document.Profiles
                .Select((profile, order) => new ConnectionProfileNode(
                    profile.Id,
                    profile.FolderId,
                    profileOrderOffset + order,
                    profile.IncludeInBatch,
                    profile.Name));
            plan = new ConnectionBatchPlanner().Plan(
                folders,
                profiles,
                selectedProfileIds,
                selectedFolderIds,
                includeDisabledExplicitSelections);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException
                or KeyNotFoundException
                or ArgumentException)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Cannot connect",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (plan.IsEmpty)
        {
            StatusText.Text = plan.SkippedDisabledProfileIds.Count > 0
                ? "Every selected profile is disabled."
                : "The selection contains no connection profiles.";
            return;
        }

        _connectingBatch = true;
        RefreshToolbarCommandAvailability();
        try
        {
            var profilesById = _document.Profiles.ToDictionary(
                profile => profile.Id);
            var result = await new ConnectionBatchExecutor().ExecuteAsync(
                plan,
                async (profileId, cancellationToken) =>
                {
                    var profile = profilesById[profileId];
                    var openTask = await Dispatcher.InvokeAsync(
                        () => OpenSessionAsync(profile),
                        System.Windows.Threading.DispatcherPriority.Normal,
                        cancellationToken);
                    if (!await openTask.ConfigureAwait(false))
                    {
                        throw new InvalidOperationException(
                            "The terminal session was not opened.");
                    }
                });

            StatusText.Text =
                $"Opened {result.ConnectedCount} session(s)" +
                (result.FailedCount > 0
                    ? $"; {result.FailedCount} failed"
                    : string.Empty) +
                (result.SkippedDisabledProfileIds.Count > 0
                    ? $"; {result.SkippedDisabledProfileIds.Count} disabled"
                    : string.Empty) +
                ".";
        }
        finally
        {
            _connectingBatch = false;
            RefreshToolbarCommandAvailability();
        }
    }

    private async Task<bool> AddHostedSessionAsync(
        ConnectionProfile profile,
        ILifecycleTerminalHost host,
        bool canRelaunch,
        Guid? sessionId = null,
        string? restoredTitle = null,
        bool includeInBroadcast = true)
    {
        var coordinator = CreateTerminalCoordinator(
            host,
            profile,
            canRelaunch);
        var session = new TerminalSessionViewModel(
            profile,
            MakeUniquePersistentSessionTitle(
                string.IsNullOrWhiteSpace(restoredTitle) ? profile.Name : restoredTitle),
            host,
            coordinator,
            canRelaunch,
            sessionId,
            includeInBroadcast)
        {
            Status = canRelaunch ? "Starting" : "Attaching"
        };
        ConfigureHost(session, host);
        ConfigureCoordinator(session, coordinator);
        Sessions.Add(session);
        TerminalSurface.Children.Add(host.View);
        Panel.SetZIndex(host.View, Sessions.Count);
        SessionStrip.SelectedItem = session;
        await Dispatcher.InvokeAsync(() => UpdateSessionVisibility(), System.Windows.Threading.DispatcherPriority.Render);
        StatusText.Text = canRelaunch
            ? $"Opening {profile.Name}…"
            : $"Attaching {profile.Name}…";

        var snapshot = canRelaunch
            ? await coordinator.StartOwnedAsync()
            : await coordinator.AttachAsync();
        ApplyLifecyclePresentation(session, coordinator, snapshot);
        StartPostConnectAutomation(session, coordinator, snapshot);

        return snapshot.Phase == TerminalLifecyclePhase.Running;
    }

    private TerminalLifecycleCoordinator CreateTerminalCoordinator(
        ILifecycleTerminalHost host,
        ConnectionProfile profile,
        bool canRelaunch)
    {
        var machine = new TerminalLifecycleMachine(
            TerminalReconnectSettings.ForProfile(_document.Settings, profile, canRelaunch),
            TerminalReconnectSettings.ExitPolicy(_document.Settings, profile, canRelaunch));
        return new TerminalLifecycleCoordinator(host, machine);
    }

    private void ConfigureCoordinator(
        TerminalSessionViewModel session,
        TerminalLifecycleCoordinator coordinator)
    {
        coordinator.Machine.Changed += snapshot =>
        {
            BackgroundTaskObserver.Dispatch(
                Dispatcher,
                () =>
                    ApplyLifecyclePresentation(
                        session,
                        coordinator,
                        snapshot),
                "Updating terminal state");
        };
        coordinator.FailureObserved += failure =>
        {
            BackgroundTaskObserver.Dispatch(
                Dispatcher,
                () =>
                {
                    if (!ReferenceEquals(session.Coordinator, coordinator) ||
                        !Sessions.Contains(session))
                    {
                        return;
                    }

                    StatusText.Text =
                        $"{session.Title}: {failure.Message} ({failure.Code})";
                },
                "Reporting a terminal failure");
        };
    }

    private void ApplyLifecyclePresentation(
        TerminalSessionViewModel session,
        TerminalLifecycleCoordinator coordinator,
        TerminalLifecycleSnapshot snapshot)
    {
        if (!ReferenceEquals(session.Coordinator, coordinator) ||
            !Sessions.Contains(session))
        {
            return;
        }

        var current = coordinator.Snapshot;
        if (current.OperationGeneration != snapshot.OperationGeneration ||
            current.Phase != snapshot.Phase)
        {
            return;
        }

        session.Status = snapshot.Phase switch
        {
            TerminalLifecyclePhase.Created => "Created",
            TerminalLifecyclePhase.Starting
                when snapshot.IsReconnectOperation =>
                $"Reconnect attempt {snapshot.ReconnectAttempt}",
            TerminalLifecyclePhase.Starting => "Launching terminal process",
            TerminalLifecyclePhase.DiscoveringWindow =>
                "Discovering terminal window",
            TerminalLifecyclePhase.Hosting => "Hosting terminal window",
            TerminalLifecyclePhase.Running => "Connected",
            TerminalLifecyclePhase.Reconnecting =>
                $"Waiting to reconnect (attempt {snapshot.ReconnectAttempt})",
            TerminalLifecyclePhase.Detached => "Detached",
            TerminalLifecyclePhase.Exited => "Disconnected",
            TerminalLifecyclePhase.Failed =>
                snapshot.Failure?.Message ?? "Terminal failed",
            TerminalLifecyclePhase.Disposing => "Closing",
            TerminalLifecyclePhase.Disposed => "Closed",
            _ => snapshot.Phase.ToString(),
        };
        StatusText.Text = $"{session.Title}: {session.Status}";
        UpdateSessionVisibility();
    }

    private void ConfigureHost(TerminalSessionViewModel session, ITerminalHost host)
    {
        host.StatusChanged += (source, status) =>
        {
            if (ReferenceEquals(session.Host, source))
            {
                session.Status = status;
                StatusText.Text = $"{session.Title}: {status}";
            }
        };
        host.Attached += source =>
        {
            if (!ReferenceEquals(session.Host, source) || !Sessions.Contains(session))
            {
                return;
            }

            UpdateSessionVisibility();
        };
        host.ProcessExited += source =>
        {
            if (_closing ||
                source.IsDetached ||
                !ReferenceEquals(session.Host, source) ||
                !Sessions.Contains(session))
            {
                return;
            }

            var coordinator = session.Coordinator;
            if (coordinator.Snapshot.Phase != TerminalLifecyclePhase.Running)
            {
                return;
            }

            BackgroundTaskObserver.Observe(
                HandleCoordinatedProcessExitAsync(
                    session,
                    source,
                    coordinator),
                Dispatcher,
                "Handling a terminal exit");
        };
        host.TerminalTitleChanged += (source, title) =>
        {
            if (!ReferenceEquals(session.Host, source) ||
                !Sessions.Contains(session))
            {
                return;
            }

            session.SetTerminalWindowTitle(title);
        };
        host.SetTitleTracking(true);
    }

    private async Task HandleCoordinatedProcessExitAsync(
        TerminalSessionViewModel session,
        ITerminalHost source,
        TerminalLifecycleCoordinator coordinator)
    {
        await Dispatcher.InvokeAsync(
            () => CancelPostConnectAutomation(session.Id));

        TerminalLifecycleSnapshot snapshot;
        try
        {
            snapshot = await coordinator.HandleProcessExitAsync(
                source.LastExitKind ?? TerminalExitKind.Unexpected);
        }
        catch (Exception exception) when (
            exception is InvalidTerminalLifecycleTransitionException or
                ObjectDisposedException or
                OperationCanceledException)
        {
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (_closing ||
                !ReferenceEquals(session.Host, source) ||
                !ReferenceEquals(session.Coordinator, coordinator) ||
                !Sessions.Contains(session))
            {
                return;
            }

            ApplyLifecyclePresentation(session, coordinator, snapshot);
            if (snapshot.Phase == TerminalLifecyclePhase.Running)
            {
                StartPostConnectAutomation(session, coordinator, snapshot);
                return;
            }

            if (snapshot.Phase == TerminalLifecyclePhase.Exited &&
                snapshot.PendingExitAction == TerminalExitAction.CloseTab)
            {
                BackgroundTaskObserver.Observe(
                    CloseSessionAsync(session, false),
                    Dispatcher,
                    "Closing an exited session");
            }
        });
    }

    private async Task ReplaceHostAsync(
        TerminalSessionViewModel session,
        bool allowExecutablePrompt)
    {
        var replacement = await TryPrepareReplacementHostAsync(
            session,
            allowExecutablePrompt);
        if (replacement is null)
        {
            return;
        }

        CancelPostConnectAutomation(session.Id);
        var previousCoordinator = session.Coordinator;
        try
        {
            await previousCoordinator.DisposeAsync();
        }
        catch (Exception exception)
        {
            replacement.Coordinator.CancelCurrentOperation();
            await replacement.Coordinator.DisposeAsync();
            replacement.Host.Dispose();
            session.Status =
                $"Failed to close the previous terminal: " +
                exception.Message;
            return;
        }

        session.ReplaceHost(
            replacement.Host,
            replacement.Coordinator,
            previous => RemoveElementFromParent(previous.View));
        TerminalSurface.Children.Add(replacement.Host.View);
        Panel.SetZIndex(replacement.Host.View, Sessions.Count + 1);
        UpdateSessionVisibility();
        await Dispatcher.InvokeAsync(
            () => UpdateSessionVisibility(),
            System.Windows.Threading.DispatcherPriority.Render);
        var snapshot = await replacement.Coordinator.StartOwnedAsync();
        ApplyLifecyclePresentation(
            session,
            replacement.Coordinator,
            snapshot);
        StartPostConnectAutomation(
            session,
            replacement.Coordinator,
            snapshot);
    }

    private async Task<PreparedTerminalHost?> TryPrepareReplacementHostAsync(
        TerminalSessionViewModel session,
        bool allowExecutablePrompt)
    {
        if (!session.CanRelaunch)
        {
            session.Status = "Attached sessions cannot be relaunched";
            return null;
        }

        var backendSelection = session.Profile.ResolveTerminalBackend(
            _terminalBackends.Descriptors);
        if (!backendSelection.CanLaunch)
        {
            session.Status = "Failed: terminal backend is unavailable";
            return null;
        }

        var terminalPath = allowExecutablePrompt
            ? await EnsureTerminalPathAsync(backendSelection.Backend!)
            : TerminalExecutableResolver.Find(
                _document.Settings,
                backendSelection.Backend!);
        if (terminalPath is null)
        {
            session.Status = "Failed: terminal executable is unavailable";
            return null;
        }

        ILifecycleTerminalHost host;
        try
        {
            var registration = _terminalBackends.GetRequired(
                backendSelection.Backend!.Id);
            host = registration.CreateOwnedHost(
                terminalPath,
                session.Profile);
        }
        catch (Exception exception)
        {
            session.Status = $"Failed: {exception.Message}";
            return null;
        }

        var coordinator = CreateTerminalCoordinator(
            host,
            session.Profile,
            canRelaunch: true);
        ConfigureHost(session, host);
        ConfigureCoordinator(session, coordinator);
        return new PreparedTerminalHost(host, coordinator);
    }

    private async Task RunScriptForTargetsAsync(
        IReadOnlyCollection<TerminalAutomationTarget> targets,
        string script,
        CancellationToken cancellationToken)
    {
        TerminalAutomationPlan plan;
        try
        {
            plan = _scriptCompiler.Compile(script);
        }
        catch (Exception exception) when (
            exception is FormatException or ArgumentOutOfRangeException)
        {
            StatusText.Text = $"Startup script: {exception.Message}";
            return;
        }

        try
        {
            var result = await new TerminalAutomationExecutor(
                    _automationSink,
                    new TerminalAutomationExecutorOptions
                    {
                        MaximumTargets =
                            TerminalAutomationExecutorOptions
                                .AbsoluteMaximumTargets,
                    })
                .ExecuteAsync(plan, targets, cancellationToken);
            if (result.FailedCount > 0)
            {
                StatusText.Text =
                    $"Startup script failed for {result.FailedCount} session(s).";
            }
        }
        catch (Exception exception) when (
            exception is Win32Exception or
                TimeoutException or
                InvalidOperationException or
                ArgumentException)
        {
            StatusText.Text = $"Startup script failed: {exception.Message}";
        }
    }

    private void StartPostConnectAutomation(
        TerminalSessionViewModel session,
        TerminalLifecycleCoordinator coordinator,
        TerminalLifecycleSnapshot snapshot)
    {
        if (snapshot.Phase != TerminalLifecyclePhase.Running ||
            !ReferenceEquals(session.Coordinator, coordinator) ||
            !Sessions.Contains(session))
        {
            return;
        }

        var current = coordinator.Snapshot;
        if (current.Phase != TerminalLifecyclePhase.Running ||
            current.OperationGeneration != snapshot.OperationGeneration)
        {
            return;
        }

        var autoLoginEnabled = session.Profile.AutoLoginEnabled;
        var startupScript = session.Profile.StartupScript;
        if (!autoLoginEnabled && string.IsNullOrEmpty(startupScript))
        {
            return;
        }

        if (_lastPostConnectLifecycleGenerationBySession.TryGetValue(
                session.Id,
                out var lastGeneration) &&
            lastGeneration >= snapshot.OperationGeneration)
        {
            return;
        }

        _lastPostConnectLifecycleGenerationBySession[session.Id] =
            snapshot.OperationGeneration;
        if (_postConnectAutomationRuns.TryGetValue(
                session.Id,
                out var previousRun))
        {
            if (previousRun.LifecycleGeneration ==
                snapshot.OperationGeneration)
            {
                return;
            }

            _postConnectAutomationRuns.Remove(session.Id);
            previousRun.Cancellation.Cancel();
        }

        var configuredDelay =
            ConnectionProfile.NormalizeAutoLoginDelaySeconds(
                session.Profile.AutoLoginDelaySeconds);
        var run = new PostConnectAutomationRun(
            snapshot.OperationGeneration,
            session.OperationGeneration,
            new CancellationTokenSource());
        _postConnectAutomationRuns[session.Id] = run;
        BackgroundTaskObserver.Observe(
            RunPostConnectAutomationAsync(
                session,
                autoLoginEnabled,
                configuredDelay,
                ConnectionProfile.NormalizeStartupScriptDelaySeconds(session.Profile.StartupScriptDelaySeconds),
                startupScript,
                run),
            Dispatcher,
            "Running post-connect automation");
    }

    private async Task RunPostConnectAutomationAsync(
        TerminalSessionViewModel session,
        bool autoLoginEnabled,
        double autoLoginDelaySeconds,
        double startupScriptDelaySeconds,
        string startupScript,
        PostConnectAutomationRun run)
    {
        try
        {
            if (autoLoginEnabled)
            {
                var result = await new CredentialAutomationService(
                        _credentialProvider,
                        _automationSink,
                        new CredentialAutomationOptions
                        {
                            PreSendDelay = TimeSpan.FromSeconds(
                                autoLoginDelaySeconds),
                            SendEnter = true,
                        })
                    .SendStoredCredentialAsync(
                        session.Profile.Id,
                        new TerminalAutomationTarget(
                            session.Id,
                            run.AutomationGeneration),
                        run.Cancellation.Token);
                if (result.Kind != CredentialAutomationOutcomeKind.Delivered)
                {
                    ReportAutoLoginOutcome(session, run, result.Kind);
                    return;
                }
            }

            if (!string.IsNullOrEmpty(startupScript))
            {
                await Task.Delay(TimeSpan.FromSeconds(startupScriptDelaySeconds), run.Cancellation.Token);
                await RunScriptForTargetsAsync(
                    [
                        new TerminalAutomationTarget(
                            session.Id,
                            run.AutomationGeneration),
                    ],
                    startupScript,
                    run.Cancellation.Token);
            }
        }
        catch (OperationCanceledException)
            when (run.Cancellation.IsCancellationRequested)
        {
            // A close, detach, process exit, or newer lifecycle generation
            // invalidated this one-shot automation run.
        }
        catch (Exception)
        {
            if (!_closing &&
                _postConnectAutomationRuns.TryGetValue(
                    session.Id,
                    out var current) &&
                ReferenceEquals(current, run))
            {
                StatusText.Text =
                    $"{session.Title}: post-connect automation failed.";
            }
        }
        finally
        {
            try
            {
                if (Dispatcher.CheckAccess())
                {
                    CompletePostConnectAutomation(session.Id, run);
                }
                else
                {
                    await Dispatcher.InvokeAsync(
                        () => CompletePostConnectAutomation(
                            session.Id,
                            run));
                }
            }
            catch (TaskCanceledException)
            {
                // The UI dispatcher is shutting down.
            }
            catch (InvalidOperationException)
                when (Dispatcher.HasShutdownStarted ||
                      Dispatcher.HasShutdownFinished)
            {
                // The UI dispatcher is shutting down.
            }
            finally
            {
                run.Cancellation.Dispose();
            }
        }
    }

    private void CompletePostConnectAutomation(
        Guid sessionId,
        PostConnectAutomationRun run)
    {
        if (_postConnectAutomationRuns.TryGetValue(
                sessionId,
                out var current) &&
            ReferenceEquals(current, run))
        {
            _postConnectAutomationRuns.Remove(sessionId);
        }
    }

    private void ReportAutoLoginOutcome(
        TerminalSessionViewModel session,
        PostConnectAutomationRun run,
        CredentialAutomationOutcomeKind outcome)
    {
        if (outcome is
                CredentialAutomationOutcomeKind.Cancelled or
                CredentialAutomationOutcomeKind.GenerationMismatch or
                CredentialAutomationOutcomeKind.TargetUnavailable ||
            !_postConnectAutomationRuns.TryGetValue(
                session.Id,
                out var current) ||
            !ReferenceEquals(current, run))
        {
            return;
        }

        StatusText.Text = outcome switch
        {
            CredentialAutomationOutcomeKind.NoStoredCredential =>
                $"{session.Title}: automatic login skipped; no stored credential.",
            CredentialAutomationOutcomeKind.VaultUnavailable =>
                $"{session.Title}: automatic login skipped; credential vault unavailable.",
            CredentialAutomationOutcomeKind.TextDeliveredButSubmitFailed =>
                $"{session.Title}: automatic login text was sent, but Enter could not be sent.",
            _ => $"{session.Title}: automatic login failed.",
        };
    }

    private void CancelPostConnectAutomation(Guid sessionId)
    {
        if (!_postConnectAutomationRuns.Remove(
                sessionId,
                out var run))
        {
            return;
        }

        run.Cancellation.Cancel();
    }

    private void CancelPostConnectAutomationForProfiles(
        IEnumerable<Guid> profileIds)
    {
        var included = profileIds.ToHashSet();
        foreach (var session in Sessions
                     .Where(candidate => included.Contains(candidate.Profile.Id))
                     .ToArray())
        {
            CancelPostConnectAutomation(session.Id);
        }
    }

    private void CancelAllPostConnectAutomation()
    {
        foreach (var run in _postConnectAutomationRuns.Values)
        {
            run.Cancellation.Cancel();
        }

        _postConnectAutomationRuns.Clear();
        _lastPostConnectLifecycleGenerationBySession.Clear();
    }

    private void ForgetPostConnectAutomation(Guid sessionId)
    {
        CancelPostConnectAutomation(sessionId);
        _lastPostConnectLifecycleGenerationBySession.Remove(sessionId);
    }

    private async void CloseTabButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: TerminalSessionViewModel session })
        {
            await CloseSessionAsync(session, true);
            e.Handled = true;
        }
    }

    private async void SessionStrip_PreviewMouseDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle ||
            e.OriginalSource is not DependencyObject source ||
            FindVisualAncestor<ListBoxItem>(source)?.DataContext is not
                TerminalSessionViewModel session)
        {
            return;
        }

        await CloseSessionAsync(session, true);
        e.Handled = true;
    }

    private async void CloseSession_Click(object sender, RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is TerminalSessionViewModel session)
        {
            await CloseSessionAsync(session, true);
        }
    }

    private async Task<bool> CloseSessionAsync(
        TerminalSessionViewModel session,
        bool confirm)
    {
        if (!_sessionsBeingRemoved.Add(session.Id))
        {
            return false;
        }

        try
        {
            var closeDescription = session.Host.OwnsProcess
                ? $"Close '{session.Title}' and end its terminal process?"
                : $"Close '{session.Title}' and detach its external terminal window?";
            if (confirm &&
                _document.Settings.ConfirmBeforeClosingSessions &&
                session.Host.IsAttached)
            {
                var confirmation = AppMessageBox.ShowWithCheckbox(
                    this,
                    closeDescription,
                    "Close session",
                    "Don't warn me again",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (confirmation.Result != MessageBoxResult.Yes)
                {
                    return false;
                }

                if (confirmation.IsChecked)
                {
                    using var transaction = await _workspaceTransactions
                        .EnterAsync();
                    var previousSetting =
                        _document.Settings.ConfirmBeforeClosingSessions;
                    _document.Settings.ConfirmBeforeClosingSessions = false;
                    if (!await SaveWorkspaceAsync())
                    {
                        _document.Settings.ConfirmBeforeClosingSessions =
                            previousSetting;
                    }
                }
            }

            var persistedState = await PersistSessionRemovalAsync(session);
            if (persistedState is null)
            {
                return false;
            }

            var coordinator = session.Coordinator;
            ForgetPostConnectAutomation(session.Id);
            coordinator.CancelCurrentOperation();
            try
            {
                await coordinator.DisposeAsync();
            }
            catch (Exception exception)
            {
                var rollbackFailure =
                    await RestoreSessionPersistenceAsync(persistedState);
                AppMessageBox.Show(
                    this,
                    $"The terminal could not be closed safely.\n\n" +
                    exception.Message + FormatPersistenceRollbackFailure(
                        rollbackFailure),
                    "Close session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }

            var releaseFailure = RemoveSessionFromShell(session);
            if (releaseFailure is not null)
            {
                AppMessageBox.Show(
                    this,
                    $"The session was closed, but its host reported an " +
                    $"error while being released.\n\n" +
                    releaseFailure.Message,
                    "Close session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            return true;
        }
        finally
        {
            _sessionsBeingRemoved.Remove(session.Id);
        }
    }

    private async void Detach_Click(object sender, RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session ||
            !session.Host.IsAttached ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.Detach))
        {
            return;
        }

        var coordinator = session.Coordinator;
        if (coordinator.Snapshot.Phase != TerminalLifecyclePhase.Running)
        {
            return;
        }

        if (!_sessionsBeingRemoved.Add(session.Id))
        {
            return;
        }

        try
        {
            var persistedState = await PersistSessionRemovalAsync(session);
            if (persistedState is null)
            {
                return;
            }

            ForgetPostConnectAutomation(session.Id);
            TerminalLifecycleSnapshot snapshot;
            try
            {
                snapshot = await coordinator.DetachAsync();
            }
            catch (Exception exception) when (
                exception is InvalidTerminalLifecycleTransitionException or
                    ObjectDisposedException or
                    OperationCanceledException)
            {
                var rollbackFailure =
                    await RestoreSessionPersistenceAsync(persistedState);
                AppMessageBox.Show(
                    this,
                    $"The external terminal could not be detached safely." +
                    $"\n\n{exception.Message}" +
                    FormatPersistenceRollbackFailure(rollbackFailure),
                    "Detach session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            if (snapshot.Phase != TerminalLifecyclePhase.Detached)
            {
                var rollbackFailure =
                    await RestoreSessionPersistenceAsync(persistedState);
                AppMessageBox.Show(
                    this,
                    "The external terminal could not be detached safely." +
                    FormatPersistenceRollbackFailure(rollbackFailure),
                    "Detach session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            Exception? releaseFailure = null;
            try
            {
                await coordinator.DisposeAsync();
            }
            catch (Exception exception)
            {
                releaseFailure = exception;
            }

            var hostReleaseFailure = RemoveSessionFromShell(session);
            if (releaseFailure is not null || hostReleaseFailure is not null)
            {
                AppMessageBox.Show(
                    this,
                    $"The terminal was detached, but its host reported an " +
                    $"error while being released.\n\n" +
                    (releaseFailure ?? hostReleaseFailure)!.Message,
                    "Detach session",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        finally
        {
            _sessionsBeingRemoved.Remove(session.Id);
        }
    }

    private Exception? RemoveSessionFromShell(
        TerminalSessionViewModel session)
    {
        var selectedIndex = Sessions.IndexOf(session);
        Exception? releaseFailure = null;
        try
        {
            session.DisposeHost(
                host => RemoveElementFromParent(host.View));
        }
        catch (Exception exception)
        {
            releaseFailure = exception;
        }

        Sessions.Remove(session);
        if (Sessions.Count > 0)
        {
            SessionStrip.SelectedIndex = Math.Min(
                Math.Max(0, selectedIndex - 1),
                Sessions.Count - 1);
        }

        UpdateSessionVisibility();
        return releaseFailure;
    }

    private async void Reconnect_Click(object sender, RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is
                TerminalSessionViewModel { CanRelaunch: true } session &&
            SupportsSessionAction(
                session,
                TerminalBackendAction.Reconnect))
        {
            await ReconnectSessionAsync(session);
        }
    }

    private async void RetrySessionState_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not Button
            {
                Tag: TerminalSessionViewModel session
            } ||
            !Sessions.Contains(session) ||
            !session.CanRelaunch ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.Reconnect))
        {
            return;
        }

        SessionStrip.SelectedItem = session;
        await ReconnectSessionAsync(session);
    }

    private async Task ReconnectSessionAsync(
        TerminalSessionViewModel session)
    {
        var coordinator = session.Coordinator;
        if (coordinator.Snapshot.Phase is
                TerminalLifecyclePhase.Failed or
                TerminalLifecyclePhase.Exited or
                TerminalLifecyclePhase.Reconnecting)
        {
            coordinator.CancelCurrentOperation();
            try
            {
                var snapshot = await coordinator.RetryAsync();
                ApplyLifecyclePresentation(
                    session,
                    coordinator,
                    snapshot);
                StartPostConnectAutomation(
                    session,
                    coordinator,
                    snapshot);
            }
            catch (Exception exception) when (
                exception is InvalidTerminalLifecycleTransitionException or
                    ObjectDisposedException or
                    OperationCanceledException)
            {
                session.Status =
                    $"Reconnect failed: {exception.Message}";
            }

            return;
        }

        await ReplaceHostAsync(
            session,
            allowExecutablePrompt: true);
    }

    private async void SendCredential_Click(object sender, RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session ||
            !session.Host.IsAttached ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.SendText))
        {
            return;
        }

        var isSavedProfile = _document.Profiles.Any(
            profile => profile.Id == session.Profile.Id);
        var entry = new CredentialEntryWindow(
            session.Profile.Name,
            _credentialProviderDescriptor,
            allowCredentialStorage: isSavedProfile)
        {
            Owner = this
        };
        if (entry.ShowDialog() != true || entry.Result is not { } request)
        {
            return;
        }

        CancelPostConnectAutomation(session.Id);
        using (request)
        {
            var storageFailed = false;
            if (request.StoreCredential)
            {
                try
                {
                    await _credentialProvider.StoreAsync(
                        new CredentialReference(session.Profile.Id),
                        request.Credential);
                }
                catch (Exception exception) when (
                    exception is Win32Exception or
                        CredentialVaultUnavailableException or
                        InvalidOperationException or
                        ArgumentException)
                {
                    storageFailed = true;
                }
            }

            var service = new CredentialAutomationService(
                _credentialProvider,
                _automationSink,
                new CredentialAutomationOptions
                {
                    PreSendDelay = request.PreSendDelay,
                    SendEnter = request.SendEnter,
                });
            var result = await service.SendCredentialAsync(
                request.Credential,
                CreateAutomationTarget(session));
            PresentCredentialResult(session, result, storageFailed);
        }
    }

    private async void SendKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string keyName })
        {
            await SendKeyToSelectedSessionAsync(keyName);
        }
    }

    private void QuickSend_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !QuickSendText.IsDropDownOpen)
        {
            e.Handled = true;
            QuickSend_Click(sender, e);
        }
    }

    private void CancelQuickSend_Click(object sender, RoutedEventArgs e) => _quickSendCancellation?.Cancel();

    private async void QuickSend_Click(object sender, RoutedEventArgs e)
    {
        if (_quickSendCancellation is not null || _closing || string.IsNullOrEmpty(QuickSendText.Text))
        {
            return;
        }

        var candidates = QuickSendAll.IsChecked == true
            ? Sessions.ToArray()
            : SessionStrip.SelectedItem is TerminalSessionViewModel selected ? [selected] : Array.Empty<TerminalSessionViewModel>();
        var targets = candidates.Where(session => session.Host.IsAttached && session.LifecycleSnapshot.Phase == TerminalLifecyclePhase.Running && SupportsSessionAction(session, TerminalBackendAction.SendText))
            .Select(CreateAutomationTarget).ToArray();
        if (targets.Length == 0)
        {
            StatusText.Text = "Open a connected session before using Quick Send.";
            return;
        }

        try
        {
            var plan = QuickSendPlan.Create(QuickSendText.Text, _scriptCompiler);
            using var cancellation = new CancellationTokenSource();
            _quickSendCancellation = cancellation;
            QuickSendButton.IsEnabled = false;
            CancelQuickSendButton.IsEnabled = true;
            StatusText.Text = $"Quick Send running for {targets.Length} session(s)…";
            var result = await new TerminalAutomationExecutor(_automationSink,
                new TerminalAutomationExecutorOptions { MaximumTargets = TerminalAutomationExecutorOptions.AbsoluteMaximumTargets })
                .ExecuteAsync(plan, targets, cancellation.Token);
            StatusText.Text = $"Quick Send completed for {result.CompletedCount} session(s); {result.FailedCount} failed; {result.CancelledCount} cancelled.";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Quick Send cancelled.";
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException)
        {
            AppMessageBox.Show(this, exception.Message, "Quick Send", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            _quickSendCancellation = null;
            QuickSendButton.IsEnabled = true;
            CancelQuickSendButton.IsEnabled = false;
        }
    }

    private void ScriptReference_Click(object sender, RoutedEventArgs e) =>
        new ScriptReferenceWindow { Owner = this }.ShowDialog();

    private void CheckUpdates_Click(object sender, RoutedEventArgs e) =>
        new UpdateCheckWindow { Owner = this }.ShowDialog();

    private async void OpenSessions_Click(object sender, RoutedEventArgs e)
    {
        if (!_document.ShellPreferences.SessionsToolPane.IsVisible)
            await SaveToolPanePreferencesAsync(_document.ShellPreferences with
            { SessionsToolPane = _document.ShellPreferences.SessionsToolPane with { IsVisible = true } });
        _sessionsToolPane.FocusPane();
        _sessionsPane.FocusSearch();
    }

    private async void ToggleSessionsPane_Click(object sender, RoutedEventArgs e)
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

    private void GettingStarted_Click(object sender, RoutedEventArgs e) =>
        ShowHelp("Getting started", "Create a server from Server → Add server, or use Quick connect for an unsaved connection. " +
            "Import saved PuTTY sessions from Server → Import / Export. Double-click a server to connect.\n\n" +
            "Drag tabs to reorder or dock them at a pane edge. Session actions include reconnect, rename, duplicate and detach. " +
            "Use Quick Send for one command/key, or Send Script for a sequence and chosen recipients.\n\n" +
            "Open Tools → Settings to customize the workspace (Appearance, Ctrl+Shift+,), hotkeys, the toolbar, and session restoration and reconnect. " +
            "Stored credentials are managed through Windows Credential Manager.");

    private void FrequentlyAskedQuestions_Click(object sender, RoutedEventArgs e) =>
        ShowHelp("Frequently asked questions", "Do I need PuTTY?\nYes. Install PuTTY or KiTTY and set its executable in Settings.\n\n" +
            "Where are my settings?\nThe workspace path is shown in the status bar. Portable mode stores the workspace beside NMT PuTTY. " +
            "Stored credentials stay in Windows Credential Manager.\n\n" +
            "How do I broadcast?\nUse Quick Send with Send to all, or select recipients in Send Script. " +
            "Choose Help → Script commands and keys for supported directives.\n\n" +
            "How do I use MTPuTTY data?\nImport → MTPuTTY saved sessions imports endpoints and folders. " +
            "Review credentials, arguments and scripts separately after migration.\n\n" +
            "How do I restore sessions?\nEnable session restoration in Settings before quitting.");

    private void ShowHelp(string title, string text) => new HelpWindow(title, text) { Owner = this }.ShowDialog();

    private async void SendSelectedKey_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (SendKeySelector.SelectedItem is
            ComboBoxItem { Tag: string keyName })
        {
            await SendKeyToSelectedSessionAsync(keyName);
        }
    }

    private async Task SendKeyToSelectedSessionAsync(string keyName)
    {
        if (!Enum.TryParse<TerminalAutomationKey>(
                keyName,
                ignoreCase: false,
                out var key) ||
            !Enum.IsDefined(key) ||
            SessionStrip.SelectedItem is not
                TerminalSessionViewModel session ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.SendSpecialKey))
        {
            return;
        }

        TerminalAutomationDeliveryStatus result;
        try
        {
            result = await _automationSink.SendKeyAsync(
                CreateAutomationTarget(session),
                key,
                CancellationToken.None);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
                Win32Exception or
                TimeoutException)
        {
            StatusText.Text =
                $"Could not send {keyName} to {session.Title}: " +
                exception.Message;
            return;
        }

        StatusText.Text = result switch
        {
            TerminalAutomationDeliveryStatus.Delivered =>
                $"Sent {TerminalAutomationKeys.DisplayName(key)} to {session.Title}.",
            TerminalAutomationDeliveryStatus.GenerationMismatch =>
                $"{session.Title} reconnected before {keyName} was sent.",
            _ => $"{session.Title} is not available for key delivery.",
        };
    }

    private async void SendStoredCredential_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session ||
            !session.Host.IsAttached ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.SendText))
        {
            return;
        }

        CancelPostConnectAutomation(session.Id);
        var result = await new CredentialAutomationService(
                _credentialProvider,
                _automationSink)
            .SendStoredCredentialAsync(
                session.Profile.Id,
                CreateAutomationTarget(session));
        PresentCredentialResult(session, result);
    }

    private async void ForgetStoredCredential_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session)
        {
            return;
        }

        if (AppMessageBox.Show(
                this,
                CredentialProviderPresentation.CreateForgetPrompt(
                    _credentialProviderDescriptor,
                    session.Profile.Name),
                "Forget stored credential",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        CancelPostConnectAutomation(session.Id);
        try
        {
            var removed = await _credentialProvider.DeleteAsync(
                new CredentialReference(session.Profile.Id));
            StatusText.Text = removed
                ? $"Forgot the stored credential for {session.Title}."
                : $"No stored credential exists for {session.Title}.";
        }
        catch (Exception exception) when (
            exception is Win32Exception or CredentialVaultUnavailableException)
        {
            AppMessageBox.Show(
                this,
                CredentialProviderPresentation.CreateUnavailableMessage(
                    _credentialProviderDescriptor),
                "Forget stored credential",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private TerminalAutomationTarget CreateAutomationTarget(
        TerminalSessionViewModel session)
    {
        return new TerminalAutomationTarget(
            session.Id,
            session.OperationGeneration);
    }

    private TerminalAutomationEndpoint? ResolveAutomationEndpoint(
        Guid sessionId)
    {
        var session = Sessions.FirstOrDefault(candidate =>
            candidate.Id == sessionId);
        var backend = session is null
            ? null
            : ResolveSessionBackend(session);
        return session is null || backend is null
            ? null
            : new TerminalAutomationEndpoint(session, backend);
    }

    private void PresentCredentialResult(
        TerminalSessionViewModel session,
        CredentialAutomationResult result,
        bool storageFailed = false)
    {
        var message = result.Kind switch
        {
            CredentialAutomationOutcomeKind.Delivered =>
                $"Credential sent to {session.Title}.",
            CredentialAutomationOutcomeKind.TextDeliveredButSubmitFailed =>
                $"Credential text reached {session.Title}, but Enter was not sent.",
            CredentialAutomationOutcomeKind.NoStoredCredential =>
                $"No credential is stored for {session.Title}.",
            CredentialAutomationOutcomeKind.TargetUnavailable =>
                $"{session.Title} is no longer available.",
            CredentialAutomationOutcomeKind.GenerationMismatch =>
                $"{session.Title} reconnected before the credential was sent.",
            CredentialAutomationOutcomeKind.VaultUnavailable =>
                CredentialProviderPresentation.CreateUnavailableMessage(
                    _credentialProviderDescriptor),
            CredentialAutomationOutcomeKind.Cancelled =>
                "Credential delivery was cancelled.",
            _ => result.MayHaveDeliveredText
                ? "Credential delivery failed after text delivery may have started."
                : "Credential delivery failed.",
        };
        if (storageFailed)
        {
            message += " The credential could not be stored.";
        }

        StatusText.Text = message;
        if (result.Kind is not (
                CredentialAutomationOutcomeKind.Delivered or
                CredentialAutomationOutcomeKind.Cancelled))
        {
            AppMessageBox.Show(
                this,
                message,
                "Credential delivery",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void PresentBulkCredentialUpdateResult(
        CredentialBulkUpdateResult result)
    {
        var message = result.Kind switch
        {
            CredentialBulkUpdateOutcomeKind.Completed =>
                $"Stored the credential for {result.UpdatedCount} server(s).",
            CredentialBulkUpdateOutcomeKind.FailedNoChanges =>
                "The existing credentials could not be read. No credential was changed.",
            CredentialBulkUpdateOutcomeKind.RolledBack =>
                "The update failed. Every attempted credential change was restored.",
            CredentialBulkUpdateOutcomeKind.Cancelled when result.RolledBackCount > 0 =>
                "The update was cancelled. Every attempted credential change was restored.",
            CredentialBulkUpdateOutcomeKind.Cancelled =>
                "The update was cancelled before any credential changed.",
            CredentialBulkUpdateOutcomeKind.RollbackFailed =>
                $"The update failed and {result.RollbackFailedCount} credential " +
                "entry or entries could not be confirmed as restored. Review the " +
                "selected servers individually.",
            _ => "The credential update failed.",
        };

        StatusText.Text = message;
        AppMessageBox.Show(
            this,
            message,
            "Set stored credentials",
            MessageBoxButton.OK,
            result.Kind == CredentialBulkUpdateOutcomeKind.Completed
                ? MessageBoxImage.Information
                : MessageBoxImage.Warning);
    }

    private async Task<int> RetryPendingCredentialDeletionsAsync()
    {
        var reconciledQueue = CredentialCleanupQueuePolicy.Reconcile(
                _document.PendingCredentialDeletionProfileIds,
                _document.Profiles.Select(profile => profile.Id))
            .ToList();
        var queueChanged = !_document.PendingCredentialDeletionProfileIds
            .SequenceEqual(reconciledQueue);
        _document.PendingCredentialDeletionProfileIds = reconciledQueue;
        var queuedIds = reconciledQueue.ToArray();
        if (queuedIds.Length == 0)
        {
            if (queueChanged)
            {
                using var queueTransaction = await _workspaceTransactions
                    .EnterAsync();
                _ = await SaveWorkspaceAsync();
            }

            return 0;
        }

        var result = await new CredentialCleanupService(_credentialProvider)
            .RetryAsync(queuedIds);
        if (result.CompletedProfileIds.Count == 0)
        {
            return result.PendingProfileIds.Count;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        var previousQueue = _document.PendingCredentialDeletionProfileIds;
        var completed = result.CompletedProfileIds.ToHashSet();
        _document.PendingCredentialDeletionProfileIds = previousQueue
            .Where(profileId => !completed.Contains(profileId))
            .Distinct()
            .ToList();
        if (!await SaveWorkspaceAsync())
        {
            _document.PendingCredentialDeletionProfileIds = previousQueue;
        }

        return _document.PendingCredentialDeletionProfileIds.Count;
    }

    private async void AttachPuttyWindow_Click(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<AttachablePuttyWindow> Discover()
        {
            var hostedProcessIds = Sessions
                .Select(session => session.Host.ProcessId)
                .Where(processId => processId.HasValue)
                .Select(processId => processId!.Value)
                .ToHashSet();
            return PuttyWindowDiscovery.FindAttachableWindows(
                _terminalBackends,
                hostedProcessIds);
        }

        var chooser = new AttachPuttyWindowWindow(Discover)
        {
            Owner = this
        };
        if (chooser.ShowDialog() != true || chooser.SelectedWindows.Count == 0)
        {
            return;
        }

        var failures = new List<string>();
        var attachedCount = 0;
        foreach (var selected in chooser.SelectedWindows)
        {
            if (_closing)
            {
                break;
            }

            var failure = await AttachExistingWindowAsync(selected);
            if (failure is null)
            {
                attachedCount++;
            }
            else
            {
                failures.Add(selected.DisplayTitle + ": " + failure);
            }
        }

        StatusText.Text = $"Attached {attachedCount} window(s); {failures.Count} failed.";
        if (failures.Count > 0)
        {
            AppMessageBox.Show(this, string.Join(Environment.NewLine, failures), "Attach terminal windows",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task<string?> AttachExistingWindowAsync(AttachablePuttyWindow selected)
    {
        if (Sessions.Any(session => session.Host.ProcessId == selected.ProcessId))
        {
            return "That terminal process is already attached.";
        }

        Process? process = null;
        try
        {
            var registration = _terminalBackends.GetRequired(
                selected.TerminalBackendId);
            process = Process.GetProcessById(selected.ProcessId);
            var host = registration.AttachExisting(
                process,
                selected.Handle);
            process = null;
            var profile = new ConnectionProfile
            {
                TerminalBackendId = selected.TerminalBackendId,
                Name = selected.DisplayTitle,
                Protocol = ConnectionProtocol.Raw
            };
            return await AddHostedSessionAsync(profile, host, false)
                ? null : "The terminal window could not be hosted.";
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return exception.Message;
        }
        finally
        {
            process?.Dispose();
        }
    }

    private void PuttySystemMenu_Click(object sender, RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is TerminalSessionViewModel session)
        {
            ShowPuttySystemMenu(session);
        }
    }

    private void TerminalSettings_Click(object sender, RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is not
                TerminalSessionViewModel session ||
            !SupportsSessionAction(
                session,
                TerminalBackendAction.ChangeNativeSettings))
        {
            return;
        }

        try
        {
            session.Host.OpenSettings();
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
        }
        catch (Win32Exception exception)
        {
            StatusText.Text = exception.Message;
        }
    }

    private void PuttySystemMenuButton_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is not
                TerminalSessionViewModel session)
        {
            return;
        }

        var screenPoint = PuttySystemMenuButton.PointToScreen(
            new Point(0, PuttySystemMenuButton.ActualHeight));
        if (!double.IsFinite(screenPoint.X) ||
            !double.IsFinite(screenPoint.Y))
        {
            ShowPuttySystemMenu(session);
            return;
        }

        ShowPuttySystemMenu(
            session,
            new NativeMenuAnchor(
                (int)Math.Clamp(
                    Math.Round(screenPoint.X),
                    int.MinValue,
                    int.MaxValue),
                (int)Math.Clamp(
                    Math.Round(screenPoint.Y),
                    int.MinValue,
                    int.MaxValue)));
    }

    private void SessionTab_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TerminalSessionViewModel session })
        {
            SessionStrip.SelectedItem = session;
            ShowPuttySystemMenu(session);
            e.Handled = true;
        }
    }

    private void ShowPuttySystemMenu(
        TerminalSessionViewModel session,
        NativeMenuAnchor? anchor = null)
    {
        if (!SupportsSessionAction(
                session,
                TerminalBackendAction.ShowNativeMenu))
        {
            StatusText.Text =
                $"{session.Title}'s terminal backend has no native menu.";
            return;
        }

        try
        {
            SessionStrip.SelectedItem = session;
            var args = new RoutedEventArgs();
            Action Scoped(Action execute) => () =>
            {
                if (_closing || !Sessions.Contains(session)) return;
                SessionStrip.SelectedItem = session;
                execute();
            };
            session.Host.ShowIntegratedMenu([
                new("NMT: Duplicate tab", session.CanRelaunch, Scoped(() => DuplicateSession_Click(this, args)), "Duplicate Session"),
                new("NMT: Reconnect", session.CanRelaunch, Scoped(() => Reconnect_Click(this, args)), "Restart Session"),
                new("NMT: Rename tab…", true, Scoped(() => RenameSession_Click(this, args))),
                new("NMT: Send script…", true, Scoped(() => SendScript_Click(this, args))),
                new("NMT: Detach", session.Host.IsAttached, Scoped(() => Detach_Click(this, args))),
                new("NMT: Close tab", true, Scoped(() => CloseSession_Click(this, args)), "Close")
            ], anchor);
        }
        catch (InvalidOperationException)
        {
            StatusText.Text = $"{session.Title} is not connected.";
        }
        catch (Win32Exception exception)
        {
            StatusText.Text = exception.Message;
        }
    }

    private void NextSession_Click(object sender, RoutedEventArgs e)
    {
        CycleSession(1);
    }

    private void PreviousSession_Click(object sender, RoutedEventArgs e)
    {
        CycleSession(-1);
    }

    private void FocusTerminal_Click(object sender, RoutedEventArgs e)
        => ToggleTerminalFocus();

    private bool IsTerminalFocused() => Sessions.Any(session => session.Host.IsAttached && TerminalFocusInterop.ProcessHasFocus(session.Host.ProcessId));

    private void ToggleTerminalFocus()
    {
        // Invoking the command from the shell can activate it before the
        // click handler runs. Logical focus still identifies the terminal.
        var logicalFocus = FocusManager.GetFocusedElement(this);
        if (IsTerminalFocused() || Sessions.Any(session =>
                session.Host.IsAttached && ReferenceEquals(session.Host.View, logicalFocus)))
        {
            ++_terminalFocusRequestGeneration;
            var target = _lastApplicationFocus as UIElement;
            if (target is null || !target.IsVisible || !target.IsEnabled || !target.Focusable) target = SearchText;
            Keyboard.ClearFocus();
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(target), target);
            if (Window.GetWindow(target) is { } targetWindow)
                _ = TerminalFocusInterop.TryFocus(new WindowInteropHelper(targetWindow).Handle, activate: true);
            _ = Keyboard.Focus(target);
        }
        else if (SessionStrip.SelectedItem is TerminalSessionViewModel session)
        {
            if (Keyboard.FocusedElement is UIElement focused && focused is not HwndHost && !session.Host.View.IsKeyboardFocusWithin &&
                !SessionStrip.IsKeyboardFocusWithin && !SessionNavigator.IsKeyboardFocusWithin)
                _lastApplicationFocus = focused;
            _showStartPage = false;
            UpdateSessionVisibility();
            QueueTerminalFocus(session);
        }
    }

    private void CycleSession(int offset)
    {
        if (Sessions.Count == 0)
        {
            return;
        }

        var current = Math.Max(0, SessionStrip.SelectedIndex);
        SessionStrip.SelectedIndex = (current + offset + Sessions.Count) % Sessions.Count;
    }

    private async void DuplicateSession_Click(object sender, RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is TerminalSessionViewModel { CanRelaunch: true } session)
        {
            await OpenSessionAsync(
                session.Profile,
                includeInBroadcast: session.IncludeInBroadcast);
        }
    }

    private async void RenameSession_Click(object sender, RoutedEventArgs e)
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel session)
        {
            return;
        }

        var prompt = new SessionTitleWindow(session.Title)
        {
            Owner = this
        };
        if (prompt.ShowDialog() == true &&
            prompt.ResultTitle is { } title)
        {
            using var transaction = await _workspaceTransactions.EnterAsync();
            var previousTitle = session.PreferredTitle;
            var nextTitle =
                MakeUniquePersistentSessionTitle(title, session);
            if (string.Equals(
                    previousTitle,
                    nextTitle,
                    StringComparison.Ordinal))
            {
                return;
            }

            session.SetPreferredTitle(nextTitle);
            CaptureOpenProfileIds();
            if (!await SaveWorkspaceAsync())
            {
                session.SetPreferredTitle(previousTitle);
                CaptureOpenProfileIds();
                return;
            }

            StatusText.Text = $"Renamed tab to {nextTitle}.";
        }
    }

    private async void PuttyConfiguration_Click(object sender, RoutedEventArgs e)
    {
        if (!_terminalBackends.TryGet(
                BuiltInTerminalBackends.PuttyBackendId,
                out var registration))
        {
            AppMessageBox.Show(
                this,
                "The PuTTY backend is not registered.",
                "Could not open PuTTY",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var puttyPath = await EnsureTerminalPathAsync(
            registration.Descriptor);
        if (puttyPath is null)
        {
            return;
        }

        try
        {
            using var process = Process.Start(
                new ProcessStartInfo
                {
                    FileName = puttyPath,
                    WorkingDirectory = Path.GetDirectoryName(puttyPath) ??
                        AppContext.BaseDirectory,
                    UseShellExecute = false
                }) ?? throw new InvalidOperationException(
                    "Windows did not start the PuTTY configuration process.");
        }
        catch (Exception exception)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Could not open PuTTY",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void SendScript_Click(object sender, RoutedEventArgs e)
    {
        if (Sessions.Count == 0)
        {
            AppMessageBox.Show(
                this,
                "Open at least one session first.",
                "Send script",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (_sendScriptWindow is not null)
        {
            _sendScriptWindow.Activate();
            return;
        }

        var window = new SendScriptWindow(
            Sessions,
            _automationSink,
            PersistBroadcastSelectionAsync,
            _scriptCompiler,
            PersistBroadcastSelectionsAsync)
        {
            Owner = this
        };
        _sendScriptWindow = window;
        window.Closed += (_, _) => _sendScriptWindow = null;
        window.Show();
    }

    private async Task<bool> PersistBroadcastSelectionAsync(
        TerminalSessionViewModel session,
        bool include)
    {
        if (!Sessions.Contains(session))
        {
            return false;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        if (!Sessions.Contains(session))
        {
            return false;
        }

        return await _broadcastSelectionPersistence.ApplyAsync(
            session,
            include,
            CaptureOpenProfileIds,
            SaveWorkspaceAsync);
    }

    private async Task<bool> PersistBroadcastSelectionsAsync(
        IReadOnlyDictionary<TerminalSessionViewModel, bool> selection)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        if (selection.Keys.Any(session => !Sessions.Contains(session)))
        {
            return false;
        }

        return await _broadcastSelectionPersistence.ApplyManyAsync(
            selection, CaptureOpenProfileIds, SaveWorkspaceAsync);
    }

    private void CommandPalette_Click(
        object sender,
        RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_closing)
        {
            return;
        }

        var commands = BuildCommandPaletteCommands();
        var palette = new CommandPaletteWindow(
            commands.Select(command => command.Descriptor).ToArray())
        {
            Owner = this,
        };
        if (palette.ShowDialog() != true ||
            string.IsNullOrWhiteSpace(palette.SelectedCommandId))
        {
            return;
        }

        var selected = commands.Single(
            command => command.Descriptor.Id == palette.SelectedCommandId);
        if (!selected.Descriptor.IsAvailable)
        {
            return;
        }

        selected.Execute();
    }

    private IReadOnlyList<RegisteredShellCommand>
        BuildCommandPaletteCommands()
    {
        var selectedSession =
            SessionStrip.SelectedItem as TerminalSessionViewModel;
        var hasSelectedTreeItem = _selectedTreeItem is not null;
        var hasSelectedSession = selectedSession is not null;
        var hasMultipleSessions = Sessions.Count > 1;
        var hasCheckedProfiles =
            _batchProfileIds.Count > 0 &&
            !_connectingBatch;

        return
        [
            RegisterShellCommand(
                ShellCommandIds.ServerAdd,
                "Add server",
                "Server",
                "Create a saved connection profile.",
                "new connection profile host",
                () => AddServer_Click(this, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ServerFolderAdd,
                "Add folder",
                "Server",
                "Create a folder in the saved server tree.",
                "new group tree",
                () => AddFolder_Click(this, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ServerEdit,
                "Edit selected server or folder",
                "Server",
                "Edit the selected saved tree item.",
                "rename profile connection group",
                () => Edit_Click(this, new RoutedEventArgs()),
                isAvailable: hasSelectedTreeItem,
                unavailableReason: "Select a server or folder first.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ServerConnect,
                "Connect selected server or folder",
                "Server",
                "Open the selected server or enabled servers in its folder.",
                "open launch terminal",
                () => Connect_Click(this, new RoutedEventArgs()),
                isAvailable: hasSelectedTreeItem,
                unavailableReason: "Select a server or folder first.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ServerConnectChecked,
                "Connect checked servers",
                "Server",
                "Open every checked saved server.",
                "batch launch terminals",
                () => ConnectChecked_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.ConnectChecked),
                isAvailable: hasCheckedProfiles,
                unavailableReason: _connectingBatch
                    ? "A checked-server connection batch is already running."
                    : "Check at least one server first.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ServerQuickConnectFocus,
                "Focus Quick connect",
                "Server",
                "Move keyboard focus to the Quick connect host field.",
                "host temporary connection",
                () => FocusQuickConnect_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.FocusQuickConnect)),
            RegisterShellCommand(
                ShellCommandIds.ServerMove,
                "Move selected server or folder",
                "Server",
                "Move the selected tree item into another folder.",
                "organize profile group tree",
                () => MoveTreeItem_Click(this, new RoutedEventArgs()),
                isAvailable: MoveTreeItemMenu.IsEnabled,
                unavailableReason:
                    "Select an item with an available destination folder.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ServerDelete,
                "Delete selected server or folder",
                "Server",
                "Delete the selected saved tree item after confirmation.",
                "remove profile group",
                () => Delete_Click(this, new RoutedEventArgs()),
                isAvailable: hasSelectedTreeItem,
                unavailableReason: "Select a server or folder first.",
                changesPersistedState: true,
                requiresConfirmation: true),
            RegisterShellCommand(
                ShellCommandIds.ServerImportPuttySessions,
                "Import PuTTY saved sessions",
                "Import",
                "Read the registered PuTTY connection source and atomically " +
                "add or refresh saved profiles.",
                "saved sessions registry connection source inventory",
                () => ImportPutty_Click(this, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ServerImportKittySessions,
                "Import KiTTY saved sessions",
                "Import",
                "Read the registered KiTTY connection source and atomically " +
                "add or refresh saved profiles.",
                "saved sessions registry connection source inventory",
                ImportKittySessionsCommand,
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.SessionAttach,
                "Attach standalone terminal window",
                "Session",
                "Choose a standalone PuTTY or KiTTY window to host.",
                "orphan external putty kitty",
                () => AttachPuttyWindow_Click(this, new RoutedEventArgs())),
            RegisterShellCommand(
                ShellCommandIds.SessionNext,
                "Select next session",
                "Session",
                "Select the next open terminal tab.",
                "tab cycle forward",
                () => NextSession_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.NextSession),
                isAvailable: hasMultipleSessions,
                unavailableReason: "Open at least two sessions first.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.SessionPrevious,
                "Select previous session",
                "Session",
                "Select the previous open terminal tab.",
                "tab cycle backward",
                () => PreviousSession_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.PreviousSession),
                isAvailable: hasMultipleSessions,
                unavailableReason: "Open at least two sessions first.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.SessionFocusTerminal,
                "Toggle application / terminal focus",
                "Session",
                "Switch keyboard focus between the application and selected terminal.",
                "console keyboard",
                () => FocusTerminal_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.FocusTerminal),
                isAvailable: FocusTerminalMenu.IsEnabled,
                unavailableReason:
                    "Select a running attached terminal first."),
            RegisterShellCommand(
                ShellCommandIds.SessionDuplicate,
                "Duplicate selected session",
                "Session",
                "Open another terminal from the selected session profile.",
                "copy clone tab",
                () => DuplicateSession_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.DuplicateSession),
                isAvailable: DuplicateSessionMenu.IsEnabled,
                unavailableReason:
                    "Select a session that can be launched again.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.SessionRename,
                "Rename selected tab",
                "Session",
                "Change only the selected open tab title.",
                "title label",
                () => RenameSession_Click(this, new RoutedEventArgs()),
                isAvailable: RenameSessionMenu.IsEnabled,
                unavailableReason: "Select an open session first.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.SessionReconnect,
                "Reconnect selected session",
                "Session",
                "Restart the selected terminal connection.",
                "retry relaunch",
                () => Reconnect_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.ReconnectSession),
                isAvailable: ReconnectSessionMenu.IsEnabled,
                unavailableReason:
                    "Select a session that supports reconnecting."),
            RegisterShellCommand(
                ShellCommandIds.SessionNativeMenu,
                "Open terminal system menu",
                "Session",
                "Open the selected terminal's native system menu.",
                "putty window menu",
                () => PuttySystemMenu_Click(this, new RoutedEventArgs()),
                isAvailable: PuttySystemMenu.IsEnabled,
                unavailableReason:
                    "Select a running terminal with a native menu."),
            RegisterShellCommand(
                ShellCommandIds.SessionTerminalSettings,
                "Change terminal settings",
                "Session",
                "Open the selected terminal's native settings dialog.",
                "putty reconfiguration appearance font colour",
                () => TerminalSettings_Click(this, new RoutedEventArgs()),
                isAvailable: TerminalSettingsMenu.IsEnabled,
                unavailableReason:
                    "Select a running terminal that exposes settings."),
            RegisterShellCommand(
                ShellCommandIds.SessionDetach,
                "Detach selected session",
                "Session",
                "Return the selected terminal to a standalone window.",
                "unhost external window",
                () => Detach_Click(this, new RoutedEventArgs()),
                isAvailable: DetachSessionMenu.IsEnabled,
                unavailableReason:
                    "Select an attached terminal that can be detached.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.SessionSendScript,
                "Open Send script",
                "Session",
                "Send a bounded script to selected terminal sessions.",
                "automation broadcast text",
                () => SendScript_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.SendScript),
                isAvailable: Sessions.Count > 0,
                unavailableReason: "Open at least one session first."),
            RegisterShellCommand(
                ShellCommandIds.SessionClose,
                "Close selected session",
                "Session",
                "Close the selected tab and its owned terminal.",
                "disconnect remove tab",
                () => CloseSession_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.CloseSession),
                isAvailable: hasSelectedSession,
                unavailableReason: "Select an open session first.",
                changesPersistedState: true,
                requiresConfirmation: true),
            RegisterShellCommand(
                ShellCommandIds.ToolsPuttyConfiguration,
                "Open PuTTY configuration",
                "Tools",
                "Open the configured PuTTY client without connecting.",
                "settings native client",
                () => PuttyConfiguration_Click(this, new RoutedEventArgs())),
            RegisterShellCommand(
                ShellCommandIds.ToolsHotkeys,
                "Configure application hotkeys",
                "Tools",
                "Edit foreground-scoped application shortcuts.",
                "keyboard shortcuts keys",
                () => Hotkeys_Click(this, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ToolsAppearance,
                "Open appearance settings",
                "Tools",
                "Choose the shell theme and visible interface surfaces.",
                "theme light dark system custom sidebar toolbar menu",
                () => ShellSettings_Click(this, new RoutedEventArgs()),
                shortcut: "Ctrl+Shift+,",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ToolsToolbarActions,
                "Configure toolbar actions",
                "Tools",
                "Choose and arrange commands shown on the toolbar.",
                "customize buttons order actions",
                () => ToolbarActions_Click(this, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ToolsSettings,
                "Open application settings",
                "Tools",
                "Configure terminal paths, restore behavior, and limits.",
                "preferences options putty kitty",
                () => Settings_Click(this, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ViewToggleSidebar,
                "Show or hide server tree",
                "View",
                "Toggle the saved server-tree sidebar.",
                "sidebar navigation",
                () => ToggleServerTree_Click(this, new RoutedEventArgs()),
                shortcut: HotkeyLabel(HotkeyAction.ToggleServerTree),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ViewLayoutTabbed,
                "Use tabbed terminal layout",
                "View",
                "Show one selected terminal at a time.",
                "single tabs",
                () => Layout_Click(SingleLayoutMenu, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ViewLayoutGrid,
                "Use grid terminal layout",
                "View",
                "Tile open terminals in a balanced grid.",
                "tile panes",
                () => Layout_Click(GridLayoutMenu, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ViewLayoutColumns,
                "Use column terminal layout",
                "View",
                "Tile open terminals in columns.",
                "vertical tile panes",
                () => Layout_Click(ColumnsLayoutMenu, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ViewLayoutRows,
                "Use row terminal layout",
                "View",
                "Tile open terminals in rows.",
                "horizontal tile panes",
                () => Layout_Click(RowsLayoutMenu, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ViewLayoutDocked,
                "Use docked terminal layout",
                "View",
                "Arrange terminals in persistent nested docked panes.",
                "split panes tree",
                () => Layout_Click(DockedLayoutMenu, new RoutedEventArgs()),
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.ViewLayoutResetDocked,
                "Reset docked terminal layout",
                "View",
                "Rebuild balanced docked panes from the current tab order.",
                "repair panes split",
                () => ResetDockedLayout_Click(this, new RoutedEventArgs()),
                isAvailable: Sessions.Count > 0,
                unavailableReason: "Open at least one session first.",
                changesPersistedState: true),
            RegisterShellCommand(
                ShellCommandIds.HelpAbout,
                "About NMT PuTTY",
                "Help",
                "Show application version and project information.",
                "version license",
                () => About_Click(this, new RoutedEventArgs())),
            .. BuildTerminalChromeCommands(),
        ];
    }

    private static RegisteredShellCommand RegisterShellCommand(
        string id,
        string displayName,
        string category,
        string description,
        string keywords,
        Action execute,
        string shortcut = "",
        bool isAvailable = true,
        string unavailableReason = "",
        bool changesPersistedState = false,
        bool requiresConfirmation = false)
    {
        return new RegisteredShellCommand(
            new ShellCommandDescriptor(
                id,
                displayName,
                category,
                description,
                keywords,
                shortcut,
                isAvailable,
                unavailableReason,
                changesPersistedState,
                requiresConfirmation),
            execute);
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await ShowSettingsAsync(initialCategory: null);
    }

    private async void ShellSettings_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await ShowSettingsAsync(SettingsCategory.Appearance);
    }

    private async void ToolbarActions_Click(
        object sender,
        RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        await ShowSettingsAsync(SettingsCategory.Toolbar);
    }

    private async void Hotkeys_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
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
            BuildCommandPaletteCommands()
                .Select(command => command.Descriptor)
                .ToArray(),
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

    private async void Layout_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string layoutName } ||
            !Enum.TryParse<TerminalLayoutMode>(layoutName, true, out var layout))
        {
            return;
        }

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

    private async void ResetDockedLayout_Click(object sender, RoutedEventArgs e)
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

    private void SessionStrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count > 0) _showStartPage = false;
        var selected =
            SessionStrip.SelectedItem as TerminalSessionViewModel;
        SynchronizeSessionNavigatorSelection(selected);
        UpdateSessionVisibility();
        if (selected is not null)
        {
            StatusText.Text = $"{selected.Title}: {selected.Status}";
            if (!_focusSessionAfterNavigatorCloses)
            {
                QueueTerminalFocus(selected);
            }
        }
    }

    private void SessionStrip_GotKeyboardFocus(
        object sender,
        KeyboardFocusChangedEventArgs e)
    {
        _ = sender;
        if (e.NewFocus is DependencyObject focused &&
            FindVisualAncestor<Button>(focused) is not null)
        {
            return;
        }

        if (SessionStrip.SelectedItem is TerminalSessionViewModel selected)
        {
            QueueTerminalFocus(selected);
        }
    }

    private void SessionNavigator_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (_updatingSessionSelection ||
            SessionNavigator.SelectedItem is not
                TerminalSessionViewModel selected ||
            !Sessions.Contains(selected))
        {
            return;
        }

        var selectionChanged =
            !ReferenceEquals(SessionStrip.SelectedItem, selected);
        _focusSessionAfterNavigatorCloses =
            SessionNavigator.IsDropDownOpen;
        if (selectionChanged)
        {
            _updatingSessionSelection = true;
            try
            {
                SessionStrip.SelectedItem = selected;
            }
            finally
            {
                _updatingSessionSelection = false;
            }
        }

        if (!_focusSessionAfterNavigatorCloses && !selectionChanged)
        {
            QueueTerminalFocus(selected);
        }
    }

    private void SessionNavigator_DropDownClosed(
        object sender,
        EventArgs e)
    {
        if (!_focusSessionAfterNavigatorCloses)
        {
            return;
        }

        _focusSessionAfterNavigatorCloses = false;
        if (SessionNavigator.SelectedItem is
                TerminalSessionViewModel selected &&
            ReferenceEquals(SessionStrip.SelectedItem, selected))
        {
            QueueTerminalFocus(selected);
        }
    }

    private void SynchronizeSessionNavigatorSelection(
        TerminalSessionViewModel? selected)
    {
        if (_updatingSessionSelection ||
            ReferenceEquals(SessionNavigator.SelectedItem, selected))
        {
            return;
        }

        _updatingSessionSelection = true;
        try
        {
            SessionNavigator.SelectedItem = selected;
        }
        finally
        {
            _updatingSessionSelection = false;
        }
    }

    private void SessionStrip_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _sessionDragStart = e.GetPosition(SessionStrip);
        _sessionDragCandidate = e.OriginalSource is DependencyObject source &&
                                FindVisualAncestor<Button>(source) is null
            ? GetSessionItem(source)
            : null;
        _dockFallbackTarget = SessionStrip.SelectedItem as TerminalSessionViewModel;
        if (ReferenceEquals(_dockFallbackTarget, _sessionDragCandidate))
        {
            _dockFallbackTarget = Sessions.FirstOrDefault(
                session => !ReferenceEquals(session, _sessionDragCandidate));
        }
    }

    private void SessionStrip_PreviewMouseLeftButtonUp(
        object sender,
        MouseButtonEventArgs e)
    {
        _ = sender;
        _sessionDragCandidate = null;
        if (e.OriginalSource is not DependencyObject source ||
            FindVisualAncestor<Button>(source) is not null ||
            GetSessionItem(source) is not { } selected)
        {
            return;
        }

        SessionStrip.SelectedItem = selected;
        _showStartPage = false;
        UpdateSessionVisibility();
        QueueTerminalFocus(selected);
    }

    private void QueueTerminalFocus(TerminalSessionViewModel session)
    {
        var generation = ++_terminalFocusRequestGeneration;
        QueueTerminalFocusAttempt(session, generation, attempt: 0);
    }

    private void QueueTerminalFocusAttempt(
        TerminalSessionViewModel session,
        long generation,
        int attempt)
    {
        Dispatcher.BeginInvoke(
            () => RestoreTerminalFocus(session, generation, attempt),
            attempt == 0
                ? System.Windows.Threading.DispatcherPriority.Input
                : System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    private void RestoreTerminalFocus(
        TerminalSessionViewModel session,
        long generation,
        int attempt)
    {
        if (_closing || generation != _terminalFocusRequestGeneration ||
            !ReferenceEquals(SessionStrip.SelectedItem, session) ||
            !Sessions.Contains(session) ||
            _showStartPage || session.LifecycleSnapshot.Phase != TerminalLifecyclePhase.Running ||
            !session.Host.IsAttached)
        {
            return;
        }

        if (!session.Host.FocusTerminal() && attempt < 2)
        {
            QueueTerminalFocusAttempt(session, generation, attempt + 1);
        }
    }

    private void SessionStrip_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _sessionDragCandidate is null)
        {
            return;
        }

        var current = e.GetPosition(SessionStrip);
        if (Math.Abs(current.X - _sessionDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _sessionDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var dragged = _sessionDragCandidate;
        _sessionDragCandidate = null;
        CaptureDockDragPaneBounds();
        foreach (var session in Sessions)
        {
            session.Host.SetTerminalVisible(false);
        }

        try
        {
            DragDrop.DoDragDrop(
                SessionStrip,
                new DataObject(typeof(TerminalSessionViewModel), dragged),
                DragDropEffects.Move | DragDropEffects.Copy);
        }
        finally
        {
            ResetDockTarget();
            _dockDragPaneBounds = [];
            _dockFallbackTarget = null;
            UpdateSessionVisibility();
        }
    }

    private void SessionStrip_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetData(typeof(TerminalSessionViewModel)) is TerminalSessionViewModel
            ? (IsCopyDrop(e) ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void SessionStrip_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TerminalSessionViewModel)) is not TerminalSessionViewModel dragged)
        {
            return;
        }

        var sourceIndex = Sessions.IndexOf(dragged);
        if (sourceIndex < 0)
        {
            return;
        }

        if (IsCopyDrop(e))
        {
            var insertionIndex = GetSessionInsertionIndex(e.OriginalSource, e);
            if (await DuplicateDraggedSessionAsync(dragged) is { } copy)
                await MoveSessionAsync(copy, _sessionOrderOperations.PlanDrop(Sessions.Count, Sessions.IndexOf(copy), insertionIndex));
            e.Handled = true;
            return;
        }

        var plan = _sessionOrderOperations.PlanDrop(
            Sessions.Count,
            sourceIndex,
            GetSessionInsertionIndex(e.OriginalSource, e));
        await MoveSessionAsync(dragged, plan);

        e.Handled = true;
    }

    private async void MoveSessionEarlier_Click(
        object sender,
        RoutedEventArgs e)
    {
        await MoveSelectedSessionAsync(SessionMoveDirection.Earlier);
    }

    private static bool IsCopyDrop(DragEventArgs e) => (e.KeyStates & DragDropKeyStates.ControlKey) != 0;

    private async Task<TerminalSessionViewModel?> DuplicateDraggedSessionAsync(TerminalSessionViewModel source)
    {
        if (!source.CanRelaunch) { StatusText.Text = "This externally owned session cannot be duplicated."; return null; }
        var id = Guid.NewGuid();
        return await OpenSessionAsync(source.Profile, id, includeInBroadcast: source.IncludeInBroadcast)
            ? Sessions.FirstOrDefault(session => session.Id == id) : null;
    }

    private async void MoveSessionLater_Click(
        object sender,
        RoutedEventArgs e)
    {
        await MoveSelectedSessionAsync(SessionMoveDirection.Later);
    }

    private async Task MoveSelectedSessionAsync(
        SessionMoveDirection direction)
    {
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel selected)
        {
            return;
        }

        var sourceIndex = Sessions.IndexOf(selected);
        if (sourceIndex < 0)
        {
            return;
        }

        var plan = _sessionOrderOperations.PlanAdjacent(
            Sessions.Count,
            sourceIndex,
            direction);
        await MoveSessionAsync(selected, plan);
    }

    private async Task<bool> MoveSessionAsync(
        TerminalSessionViewModel session,
        SessionMovePlan plan)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        if (!plan.ChangesOrder ||
            plan.SourceIndex < 0 ||
            plan.SourceIndex >= Sessions.Count ||
            plan.DestinationIndex < 0 ||
            plan.DestinationIndex >= Sessions.Count ||
            !ReferenceEquals(Sessions[plan.SourceIndex], session))
        {
            return false;
        }

        Sessions.Move(plan.SourceIndex, plan.DestinationIndex);
        SessionStrip.SelectedItem = session;
        CaptureOpenProfileIds();
        UpdateSessionVisibility();
        if (!await SaveWorkspaceAsync())
        {
            Sessions.Move(plan.DestinationIndex, plan.SourceIndex);
            SessionStrip.SelectedItem = session;
            CaptureOpenProfileIds();
            UpdateSessionVisibility();
            return false;
        }

        StatusText.Text =
            $"Moved {session.Title} to tab {plan.DestinationIndex + 1}.";
        return true;
    }

    private void TerminalSurface_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TerminalSessionViewModel)) is not TerminalSessionViewModel dragged ||
            (Sessions.Count < 2 && !IsCopyDrop(e)))
        {
            ResetDockTarget();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var point = e.GetPosition(TerminalSurface);
        TerminalDockPaneBounds? fallbackBounds = _dockFallbackTarget is { } fallback
            ? new TerminalDockPaneBounds(
                fallback.Id,
                0,
                0,
                TerminalSurface.ActualWidth,
                TerminalSurface.ActualHeight)
            : null;
        var target = _dockOperations.FindDropTarget(
            IsCopyDrop(e) ? Guid.Empty : dragged.Id,
            point.X,
            point.Y,
            _dockDragPaneBounds,
            fallbackBounds);
        if (target is null)
        {
            ResetDockTarget();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var session = Sessions.FirstOrDefault(candidate =>
            candidate.Id == target.Value.SessionId);
        if (session is null)
        {
            ResetDockTarget();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var targetBounds = target.Value.Bounds;
        var bounds = new Rect(
            targetBounds.X,
            targetBounds.Y,
            targetBounds.Width,
            targetBounds.Height);
        _dockTargetSession = session;
        _dockTargetEdge = target.Value.Edge;
        ShowDockPreview(bounds, _dockTargetEdge.Value);
        e.Effects = IsCopyDrop(e) ? DragDropEffects.Copy : DragDropEffects.Move;
        e.Handled = true;
    }

    private void TerminalSurface_DragLeave(object sender, DragEventArgs e)
    {
        ResetDockTarget();
    }

    private async void TerminalSurface_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TerminalSessionViewModel)) is not TerminalSessionViewModel dragged ||
            _dockTargetSession is not { } target ||
            _dockTargetEdge is not { } edge)
        {
            ResetDockTarget();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var copy = IsCopyDrop(e);
        var dropped = copy ? await DuplicateDraggedSessionAsync(dragged) : dragged;
        e.Effects = dropped is not null && await DockSessionAsync(dropped, target, edge)
            ? (copy ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        ResetDockTarget();
        e.Handled = true;
    }

    private async Task<bool> DockSessionAsync(
        TerminalSessionViewModel dragged,
        TerminalSessionViewModel target,
        TerminalDockEdge edge)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        if (ReferenceEquals(dragged, target) ||
            !Sessions.Contains(dragged) ||
            !Sessions.Contains(target))
        {
            StatusText.Text = "Docking target is no longer available.";
            return false;
        }

        var previousSettings = _document.Settings.Copy();
        var previousDockLayout = _document.DockLayout?.Copy();
        try
        {
            _document.DockLayout = _dockOperations.Normalize(
                _document.DockLayout,
                Sessions.Select(session => session.Id).ToArray());
            _document.DockLayout = _dockOperations.Dock(
                _document.DockLayout,
                dragged.Id,
                target.Id,
                edge);
            _document.Settings.TerminalLayout = TerminalLayoutMode.Docked;
            SessionStrip.SelectedItem = dragged;
            UpdateLayoutMenuChecks();
            UpdateSessionVisibility();
            if (!await SaveWorkspaceAsync())
            {
                _document.Settings = previousSettings;
                _document.DockLayout = previousDockLayout;
                UpdateLayoutMenuChecks();
                UpdateSessionVisibility();
                return false;
            }

            StatusText.Text = $"Docked {dragged.Title} {edge.ToString().ToLowerInvariant()} " +
                $"of {target.Title}.";
            return true;
        }
        catch (InvalidOperationException exception)
        {
            _document.Settings = previousSettings;
            _document.DockLayout = previousDockLayout;
            UpdateLayoutMenuChecks();
            UpdateSessionVisibility();
            StatusText.Text = $"Docking failed: {exception.Message}";
            return false;
        }
    }

    private void DockSessionMenu_SubmenuOpened(
        object sender,
        RoutedEventArgs e)
    {
        DockSessionMenu.Items.Clear();
        if (SessionStrip.SelectedItem is not TerminalSessionViewModel dragged)
        {
            DockSessionMenu.Items.Add(new MenuItem
            {
                Header = "No selected tab",
                IsEnabled = false
            });
            return;
        }

        var targets = Sessions
            .Where(session => !ReferenceEquals(session, dragged))
            .ToArray();
        for (var targetIndex = 0; targetIndex < targets.Length; targetIndex++)
        {
            if (targetIndex > 0)
            {
                DockSessionMenu.Items.Add(new Separator());
            }

            var target = targets[targetIndex];
            foreach (var (label, edge) in new[]
                     {
                         ("_Left of", TerminalDockEdge.Left),
                         ("_Right of", TerminalDockEdge.Right),
                         ("_Above", TerminalDockEdge.Top),
                         ("_Below", TerminalDockEdge.Bottom)
                     })
            {
                var edgeMenu = new MenuItem
                {
                    Header = $"{label} {EscapeMenuHeader(target.Title)}",
                    Tag = new DockMenuRequest(
                        dragged.Id,
                        target.Id,
                        edge)
                };
                AutomationProperties.SetName(
                    edgeMenu,
                    $"{edge} of {target.Title}");
                edgeMenu.Click += DockSessionEdge_Click;
                DockSessionMenu.Items.Add(edgeMenu);
            }
        }
    }

    private async void DockSessionEdge_Click(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: DockMenuRequest request })
        {
            return;
        }

        var dragged = Sessions.FirstOrDefault(session =>
            session.Id == request.DraggedSessionId);
        var target = Sessions.FirstOrDefault(session =>
            session.Id == request.TargetSessionId);
        if (dragged is null || target is null)
        {
            StatusText.Text = "Docking target is no longer available.";
            return;
        }

        await DockSessionAsync(dragged, target, request.Edge);
    }

    private static string EscapeMenuHeader(string value)
    {
        return value.Replace("_", "__", StringComparison.Ordinal);
    }

    private void CaptureDockDragPaneBounds()
    {
        var bounds = new List<TerminalDockPaneBounds>();
        foreach (var (sessionId, target) in _terminalPaneTargets)
        {
            var origin = target.TranslatePoint(new Point(), TerminalSurface);
            var pane = new TerminalDockPaneBounds(
                sessionId,
                origin.X,
                origin.Y,
                target.ActualWidth,
                target.ActualHeight);
            if (pane.IsUsable)
            {
                bounds.Add(pane);
            }
        }

        _dockDragPaneBounds = bounds;
    }

    private void ShowDockPreview(Rect targetBounds, TerminalDockEdge edge)
    {
        var preview = edge switch
        {
            TerminalDockEdge.Left => new Rect(
                targetBounds.Left,
                targetBounds.Top,
                targetBounds.Width / 2,
                targetBounds.Height),
            TerminalDockEdge.Right => new Rect(
                targetBounds.Left + targetBounds.Width / 2,
                targetBounds.Top,
                targetBounds.Width / 2,
                targetBounds.Height),
            TerminalDockEdge.Top => new Rect(
                targetBounds.Left,
                targetBounds.Top,
                targetBounds.Width,
                targetBounds.Height / 2),
            TerminalDockEdge.Bottom => new Rect(
                targetBounds.Left,
                targetBounds.Top + targetBounds.Height / 2,
                targetBounds.Width,
                targetBounds.Height / 2),
            _ => targetBounds
        };
        DockPreview.Width = Math.Max(1, preview.Width);
        DockPreview.Height = Math.Max(1, preview.Height);
        DockPreview.Margin = new Thickness(preview.Left, preview.Top, 0, 0);
        DockPreview.Visibility = Visibility.Visible;
    }

    private void ResetDockTarget()
    {
        _dockTargetSession = null;
        _dockTargetEdge = null;
        DockPreview.Visibility = Visibility.Collapsed;
    }

    private TerminalSessionViewModel? GetSessionItem(object originalSource)
    {
        return originalSource is DependencyObject dependencyObject
            ? (ItemsControl.ContainerFromElement(SessionStrip, dependencyObject) as ListBoxItem)
                ?.DataContext as TerminalSessionViewModel
            : null;
    }

    private int GetSessionInsertionIndex(object originalSource, DragEventArgs e)
    {
        if (originalSource is not DependencyObject dependencyObject ||
            ItemsControl.ContainerFromElement(SessionStrip, dependencyObject) is not ListBoxItem item)
        {
            return Sessions.Count;
        }

        var index = SessionStrip.ItemContainerGenerator.IndexFromContainer(item);
        return e.GetPosition(item).X >= item.ActualWidth / 2 ? index + 1 : index;
    }

    private static T? FindVisualAncestor<T>(DependencyObject? source)
        where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
            {
                return match;
            }

            source = source switch
            {
                FrameworkContentElement content => content.Parent,
                Visual => VisualTreeHelper.GetParent(source),
                System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(source),
                _ => LogicalTreeHelper.GetParent(source)
            };
        }

        return null;
    }

    private void UpdateSessionVisibility()
    {
        if (_showStartPage)
        {
            foreach (var session in Sessions)
            {
                session.Host.View.Visibility = Visibility.Hidden;
                session.Host.SetTerminalVisible(false);
            }
            Grid.SetRow(EmptyState, 0);
            Grid.SetColumn(EmptyState, 0);
            Grid.SetRowSpan(EmptyState, Math.Max(1, TerminalSurface.RowDefinitions.Count));
            Grid.SetColumnSpan(EmptyState, Math.Max(1, TerminalSurface.ColumnDefinitions.Count));
            EmptyState.Visibility = Visibility.Visible;
            Panel.SetZIndex(EmptyState, int.MaxValue);
            RefreshStartPage();
            return;
        }
        var selected = SessionStrip.SelectedItem as TerminalSessionViewModel;
        if (selected is null && Sessions.Count > 0)
        {
            selected = Sessions[0];
            SessionStrip.SelectedItem = selected;
        }

        var layout = _document.Settings.TerminalLayout;
        if (layout == TerminalLayoutMode.Docked)
        {
            RenderDockedLayout();
            UpdateSessionCommandAvailability(selected);
            return;
        }

        ClearDockedLayoutVisual();
        RemoveTerminalSplitters();
        ClearTerminalStatePresenters();
        _terminalPaneTargets.Clear();
        TerminalSurface.RowDefinitions.Clear();
        TerminalSurface.ColumnDefinitions.Clear();
        var tiled = layout != TerminalLayoutMode.Single;
        var visibleCount = tiled ? Sessions.Count : Math.Min(1, Sessions.Count);
        var columns = layout switch
        {
            TerminalLayoutMode.Columns => Math.Max(1, visibleCount),
            TerminalLayoutMode.Rows => 1,
            TerminalLayoutMode.Grid => Math.Max(1, (int)Math.Ceiling(Math.Sqrt(visibleCount))),
            _ => 1
        };
        var rows = layout switch
        {
            TerminalLayoutMode.Columns => 1,
            TerminalLayoutMode.Rows => Math.Max(1, visibleCount),
            TerminalLayoutMode.Grid => Math.Max(1, (int)Math.Ceiling((double)visibleCount / columns)),
            _ => 1
        };
        _terminalColumnCount = columns;
        _terminalRowCount = rows;
        _document.Settings.TerminalPaneLayouts.TryGetValue(layout, out var paneLayout);
        AddTerminalColumns(columns, paneLayout?.ColumnWeights);
        AddTerminalRows(rows, paneLayout?.RowWeights);

        for (var index = 0; index < Sessions.Count; index++)
        {
            var session = Sessions[index];
            EnsureTerminalSurfaceChild(session.Host.View);
            var visible = tiled || ReferenceEquals(session, selected);
            var unavailable = HasUnavailableTerminalState(session);
            var showHost = visible && !unavailable;
            session.Host.View.Visibility = showHost
                ? Visibility.Visible
                : Visibility.Hidden;
            session.Host.SetTerminalVisible(showHost);
            session.Host.View.Margin = tiled ? new Thickness(2) : new Thickness(0);
            Grid.SetRow(session.Host.View, tiled ? (index / columns) * 2 : 0);
            Grid.SetColumn(session.Host.View, tiled ? (index % columns) * 2 : 0);
            Panel.SetZIndex(
                session.Host.View,
                showHost ? Sessions.Count + 1 : 0);
            if (visible && unavailable)
            {
                var presenter = CreateTerminalStatePresenter(session);
                presenter.Margin = tiled
                    ? new Thickness(2)
                    : new Thickness(0);
                Grid.SetRow(
                    presenter,
                    tiled ? (index / columns) * 2 : 0);
                Grid.SetColumn(
                    presenter,
                    tiled ? (index % columns) * 2 : 0);
                Panel.SetZIndex(presenter, Sessions.Count + 2);
                _terminalStatePresenters.Add(presenter);
                TerminalSurface.Children.Add(presenter);
                _terminalPaneTargets[session.Id] = presenter;
            }
            else if (visible)
            {
                _terminalPaneTargets[session.Id] = session.Host.View;
            }
        }

        AddTerminalSplitters(tiled, rows, columns);
        Grid.SetRow(EmptyState, 0);
        Grid.SetColumn(EmptyState, 0);
        Grid.SetRowSpan(EmptyState, TerminalSurface.RowDefinitions.Count);
        Grid.SetColumnSpan(EmptyState, TerminalSurface.ColumnDefinitions.Count);
        var showEmptyState =
            Sessions.Count == 0 &&
            _document.ShellPreferences.ShowStartPage;
        EmptyState.Visibility = showEmptyState
            ? Visibility.Visible
            : Visibility.Collapsed;
        Panel.SetZIndex(EmptyState, showEmptyState ? 10 : -1);
        Grid.SetRow(DockPreview, 0);
        Grid.SetColumn(DockPreview, 0);
        Grid.SetRowSpan(DockPreview, TerminalSurface.RowDefinitions.Count);
        Grid.SetColumnSpan(DockPreview, TerminalSurface.ColumnDefinitions.Count);
        UpdateSessionCommandAvailability(selected);
    }

    private void UpdateSessionCommandAvailability(TerminalSessionViewModel? selected)
    {
        var canRelaunch = selected is { CanRelaunch: true } session
            && SupportsSessionAction(
                session,
                TerminalBackendAction.Launch);
        var canReconnect = selected is { CanRelaunch: true } reconnectSession
            && SupportsSessionAction(
                reconnectSession,
                TerminalBackendAction.Reconnect);
        var canSendCredential =
            selected is { } credentialSession &&
            credentialSession.Host.IsAttached &&
            SupportsSessionAction(
                credentialSession,
                TerminalBackendAction.SendText);
        var canSendKey =
            selected is { } keySession &&
            keySession.LifecycleSnapshot.Phase ==
                TerminalLifecyclePhase.Running &&
            keySession.Host.IsAttached &&
            SupportsSessionAction(
                keySession,
                TerminalBackendAction.SendSpecialKey);
        var canShowNativeMenu =
            selected is { } nativeMenuSession &&
            nativeMenuSession.Host.IsAttached &&
            SupportsSessionAction(
                nativeMenuSession,
                TerminalBackendAction.ShowNativeMenu);
        var canChangeNativeSettings =
            selected is { } nativeSettingsSession &&
            nativeSettingsSession.Host.IsAttached &&
            SupportsSessionAction(
                nativeSettingsSession,
                TerminalBackendAction.ChangeNativeSettings);
        var canDetach =
            selected is { } detachSession &&
            detachSession.Host.IsAttached &&
            SupportsSessionAction(
                detachSession,
                TerminalBackendAction.Detach);
        var canFocusTerminal =
            selected is { } focusSession &&
            focusSession.LifecycleSnapshot.Phase ==
                TerminalLifecyclePhase.Running &&
            focusSession.Host.IsAttached;
        DuplicateSessionMenu.IsEnabled = canRelaunch;
        var selectedIndex = selected is null
            ? -1
            : Sessions.IndexOf(selected);
        MoveSessionEarlierMenu.IsEnabled =
            selectedIndex > 0 &&
            _sessionOrderOperations.CanMove(
                Sessions.Count,
                selectedIndex,
                SessionMoveDirection.Earlier);
        MoveSessionLaterMenu.IsEnabled =
            selectedIndex >= 0 &&
            selectedIndex < Sessions.Count - 1 &&
            _sessionOrderOperations.CanMove(
                Sessions.Count,
                selectedIndex,
                SessionMoveDirection.Later);
        DockSessionMenu.IsEnabled = selected is not null && Sessions.Count >= 2;
        ReconnectSessionMenu.IsEnabled = canReconnect;
        FocusTerminalMenu.IsEnabled = canFocusTerminal;
        FocusTerminalAccessButton.IsEnabled = canFocusTerminal;
        RenameSessionMenu.IsEnabled = selected is not null;
        RenameSessionButton.IsEnabled = selected is not null;
        SendKeySelector.IsEnabled = canSendKey;
        SendSelectedKeyButton.IsEnabled = canSendKey;
        PuttySystemMenu.IsEnabled = canShowNativeMenu;
        PuttySystemMenuButton.IsEnabled = canShowNativeMenu;
        TerminalSettingsMenu.IsEnabled = canChangeNativeSettings;
        TerminalSettingsButton.IsEnabled = canChangeNativeSettings;
        DetachSessionMenu.IsEnabled = canDetach;
        DetachSessionButton.IsEnabled = canDetach;
        SendKeyMenu.IsEnabled = canSendKey;
        SendCredentialMenu.IsEnabled = canSendCredential;
        SendStoredCredentialMenu.IsEnabled = canSendCredential;
        ForgetStoredCredentialMenu.IsEnabled = selected is not null;
        RefreshToolbarCommandAvailability();
    }

    private TerminalBackendDescriptor? ResolveSessionBackend(
        TerminalSessionViewModel session)
    {
        return session.Profile
            .ResolveTerminalBackend(_terminalBackends.Descriptors)
            .Backend;
    }

    private bool SupportsSessionAction(
        TerminalSessionViewModel session,
        TerminalBackendAction action)
    {
        var backend = ResolveSessionBackend(session);
        return backend is not null &&
            TerminalBackendActionPolicy.Evaluate(backend, action).IsAvailable;
    }

    private void RenderDockedLayout()
    {
        RemoveTerminalSplitters();
        ClearDockSplitterBindings();
        ClearTerminalStatePresenters();
        _terminalPaneTargets.Clear();
        foreach (var session in Sessions)
        {
            RemoveElementFromParent(session.Host.View);
        }

        if (_dockedLayoutRoot is not null)
        {
            RemoveElementFromParent(_dockedLayoutRoot);
            _dockedLayoutRoot = null;
        }

        TerminalSurface.RowDefinitions.Clear();
        TerminalSurface.ColumnDefinitions.Clear();
        TerminalSurface.RowDefinitions.Add(new RowDefinition());
        TerminalSurface.ColumnDefinitions.Add(new ColumnDefinition());
        _terminalRowCount = 1;
        _terminalColumnCount = 1;
        var renderPlan = TerminalDockRenderPlanner.Create(
            _dockOperations,
            _document.DockLayout,
            Sessions.Select(session => session.Id).ToArray(),
            _restoringOpenSessions);
        if (renderPlan.CommitToWorkspace)
        {
            _document.DockLayout = renderPlan.Layout;
        }

        if (renderPlan.Layout is not null)
        {
            var sessionsById = Sessions.ToDictionary(session => session.Id);
            _dockedLayoutRoot = BuildDockedLayoutElement(
                renderPlan.Layout,
                sessionsById);
            Grid.SetRow(_dockedLayoutRoot, 0);
            Grid.SetColumn(_dockedLayoutRoot, 0);
            Panel.SetZIndex(_dockedLayoutRoot, 1);
            TerminalSurface.Children.Add(_dockedLayoutRoot);
        }

        Grid.SetRow(EmptyState, 0);
        Grid.SetColumn(EmptyState, 0);
        Grid.SetRowSpan(EmptyState, 1);
        Grid.SetColumnSpan(EmptyState, 1);
        var showEmptyState =
            Sessions.Count == 0 &&
            _document.ShellPreferences.ShowStartPage;
        EmptyState.Visibility = showEmptyState
            ? Visibility.Visible
            : Visibility.Collapsed;
        Panel.SetZIndex(EmptyState, showEmptyState ? 10 : -1);
        Grid.SetRow(DockPreview, 0);
        Grid.SetColumn(DockPreview, 0);
        Grid.SetRowSpan(DockPreview, 1);
        Grid.SetColumnSpan(DockPreview, 1);
        Panel.SetZIndex(DockPreview, 500);
    }

    private FrameworkElement BuildDockedLayoutElement(
        TerminalDockLayoutNode node,
        IReadOnlyDictionary<Guid, TerminalSessionViewModel> sessionsById)
    {
        if (node.SessionId is Guid sessionId)
        {
            var session = sessionsById[sessionId];
            var container = new Grid
            {
                ClipToBounds = true,
                Background = Brushes.Transparent
            };
            var unavailable = HasUnavailableTerminalState(session);
            session.Host.View.Visibility = unavailable
                ? Visibility.Hidden
                : Visibility.Visible;
            session.Host.View.Margin = new Thickness(2);
            session.Host.SetTerminalVisible(!unavailable);
            container.Children.Add(session.Host.View);
            Panel.SetZIndex(
                session.Host.View,
                unavailable ? 0 : Sessions.Count + 1);
            if (unavailable)
            {
                var presenter = CreateTerminalStatePresenter(session);
                presenter.Margin = new Thickness(2);
                Panel.SetZIndex(presenter, Sessions.Count + 2);
                container.Children.Add(presenter);
            }

            _terminalPaneTargets[sessionId] = container;
            return container;
        }

        var grid = new Grid { ClipToBounds = true };
        var first = BuildDockedLayoutElement(node.First!, sessionsById);
        var second = BuildDockedLayoutElement(node.Second!, sessionsById);
        var ratio = double.IsFinite(node.Ratio) ? Math.Clamp(node.Ratio, 0.05, 0.95) : 0.5;
        node.Ratio = ratio;
        GridSplitter splitter;
        if (node.Orientation == TerminalSplitOrientation.Columns)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(ratio, GridUnitType.Star)
            });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1 - ratio, GridUnitType.Star)
            });
            Grid.SetColumn(first, 0);
            Grid.SetColumn(second, 2);
            splitter = CreateTerminalSplitter(
                GridResizeDirection.Columns,
                Cursors.SizeWE,
                "Resize docked terminal panes");
            Grid.SetColumn(splitter, 1);
        }
        else
        {
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(ratio, GridUnitType.Star)
            });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(5) });
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1 - ratio, GridUnitType.Star)
            });
            Grid.SetRow(first, 0);
            Grid.SetRow(second, 2);
            splitter = CreateTerminalSplitter(
                GridResizeDirection.Rows,
                Cursors.SizeNS,
                "Resize docked terminal panes");
            Grid.SetRow(splitter, 1);
        }

        grid.Children.Add(first);
        grid.Children.Add(second);
        var binding = new DockSplitterBinding(node, grid, splitter);
        splitter.Tag = binding;
        splitter.DragStarted += DockedSplitter_DragStarted;
        splitter.DragCompleted += DockedSplitter_DragCompleted;
        AttachDockSplitterDefinitionObserver(binding);
        _dockSplitterBindings.Add(binding);
        Panel.SetZIndex(splitter, Sessions.Count + 20);
        grid.Children.Add(splitter);
        return grid;
    }

    private static void DockedSplitter_DragStarted(
        object sender,
        DragStartedEventArgs e)
    {
        _ = e;
        if (sender is GridSplitter { Tag: DockSplitterBinding binding })
        {
            binding.IsDragging = true;
            binding.SaveGeneration++;
            binding.PendingPreviousRatio = null;
            binding.DragStartRatio = binding.Node.Ratio;
        }
    }

    private async void DockedSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is not GridSplitter { Tag: DockSplitterBinding binding })
        {
            return;
        }

        var previousRatio = binding.DragStartRatio ?? binding.Node.Ratio;
        binding.DragStartRatio = null;
        binding.IsDragging = false;
        if (e.Canceled)
        {
            binding.Node.Ratio = previousRatio;
            ApplyDockedSplitterRatio(binding);
            StatusText.Text = "Docked pane resize cancelled.";
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        double firstSize;
        double secondSize;
        if (binding.Node.Orientation == TerminalSplitOrientation.Columns)
        {
            firstSize = binding.Grid.ColumnDefinitions[0].ActualWidth;
            secondSize = binding.Grid.ColumnDefinitions[2].ActualWidth;
        }
        else
        {
            firstSize = binding.Grid.RowDefinitions[0].ActualHeight;
            secondSize = binding.Grid.RowDefinitions[2].ActualHeight;
        }

        var total = firstSize + secondSize;
        if (total > 0)
        {
            binding.Node.Ratio = Math.Clamp(firstSize / total, 0.05, 0.95);
            ApplyDockedSplitterRatio(binding);
        }

        if (!await SaveWorkspaceAsync())
        {
            binding.Node.Ratio = previousRatio;
            ApplyDockedSplitterRatio(binding);
            return;
        }

        StatusText.Text = "Docked pane sizes saved.";
    }

    private void AttachDockSplitterDefinitionObserver(
        DockSplitterBinding binding)
    {
        var descriptor = binding.Node.Orientation ==
                         TerminalSplitOrientation.Columns
            ? DependencyPropertyDescriptor.FromProperty(
                ColumnDefinition.WidthProperty,
                typeof(ColumnDefinition))
            : DependencyPropertyDescriptor.FromProperty(
                RowDefinition.HeightProperty,
                typeof(RowDefinition));
        if (descriptor is null)
        {
            throw new InvalidOperationException(
                "Could not observe the dock splitter definitions.");
        }

        object first;
        object second;
        if (binding.Node.Orientation == TerminalSplitOrientation.Columns)
        {
            first = binding.Grid.ColumnDefinitions[0];
            second = binding.Grid.ColumnDefinitions[2];
        }
        else
        {
            first = binding.Grid.RowDefinitions[0];
            second = binding.Grid.RowDefinitions[2];
        }

        EventHandler handler = (_, _) =>
            QueueAccessibleDockSplitterMeasurement(binding);
        binding.DefinitionDescriptor = descriptor;
        binding.ObservedDefinitions = [first, second];
        binding.DefinitionChangedHandler = handler;
        descriptor.AddValueChanged(first, handler);
        descriptor.AddValueChanged(second, handler);
    }

    private void QueueAccessibleDockSplitterMeasurement(
        DockSplitterBinding binding)
    {
        if (_closing || binding.IsDragging)
        {
            return;
        }

        var generation = ++binding.MeasureGeneration;
        var operation = Dispatcher.InvokeAsync(
            () =>
            {
                if (_closing ||
                    binding.IsDragging ||
                    binding.MeasureGeneration != generation)
                {
                    return;
                }

                CaptureAccessibleDockSplitterChange(binding);
            },
            System.Windows.Threading.DispatcherPriority.Render);
        BackgroundTaskObserver.Observe(
            operation.Task,
            Dispatcher,
            "Measuring an accessible docked pane resize");
    }

    private void CaptureAccessibleDockSplitterChange(
        DockSplitterBinding binding)
    {
        if (!TryMeasureDockedSplitterRatio(binding, out var measuredRatio) ||
            Math.Abs(measuredRatio - binding.Node.Ratio) < 0.0001)
        {
            return;
        }

        binding.PendingPreviousRatio ??= binding.Node.Ratio;
        var saveGeneration = ++binding.SaveGeneration;
        BackgroundTaskObserver.Observe(
            PersistAccessibleDockSplitterAsync(
                binding,
                saveGeneration,
                measuredRatio),
            Dispatcher,
            "Saving an accessible docked pane resize");
    }

    private async Task PersistAccessibleDockSplitterAsync(
        DockSplitterBinding binding,
        long generation,
        double measuredRatio)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        if (_closing ||
            binding.SaveGeneration != generation ||
            binding.IsDragging ||
            !ContainsDockNode(_document.DockLayout, binding.Node))
        {
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        if (_closing ||
            binding.SaveGeneration != generation ||
            binding.IsDragging ||
            !ContainsDockNode(_document.DockLayout, binding.Node))
        {
            return;
        }

        var previousRatio =
            binding.PendingPreviousRatio ?? binding.Node.Ratio;
        binding.PendingPreviousRatio = null;
        binding.Node.Ratio = measuredRatio;
        ApplyDockedSplitterRatio(binding);
        if (!await SaveWorkspaceAsync())
        {
            binding.Node.Ratio = previousRatio;
            ApplyDockedSplitterRatio(binding);
            return;
        }

        StatusText.Text = "Accessible docked pane size saved.";
    }

    private static bool TryMeasureDockedSplitterRatio(
        DockSplitterBinding binding,
        out double ratio)
    {
        double firstSize;
        double secondSize;
        if (binding.Node.Orientation == TerminalSplitOrientation.Columns)
        {
            firstSize = binding.Grid.ColumnDefinitions[0].ActualWidth;
            secondSize = binding.Grid.ColumnDefinitions[2].ActualWidth;
        }
        else
        {
            firstSize = binding.Grid.RowDefinitions[0].ActualHeight;
            secondSize = binding.Grid.RowDefinitions[2].ActualHeight;
        }

        var total = firstSize + secondSize;
        ratio = total > 0
            ? Math.Clamp(firstSize / total, 0.05, 0.95)
            : binding.Node.Ratio;
        return total > 0;
    }

    private static bool ContainsDockNode(
        TerminalDockLayoutNode? current,
        TerminalDockLayoutNode target)
    {
        return current is not null &&
               (ReferenceEquals(current, target) ||
                ContainsDockNode(current.First, target) ||
                ContainsDockNode(current.Second, target));
    }

    private static void ApplyDockedSplitterRatio(
        DockSplitterBinding binding)
    {
        if (binding.Node.Orientation == TerminalSplitOrientation.Columns)
        {
            binding.Grid.ColumnDefinitions[0].Width =
                new GridLength(binding.Node.Ratio, GridUnitType.Star);
            binding.Grid.ColumnDefinitions[2].Width =
                new GridLength(1 - binding.Node.Ratio, GridUnitType.Star);
            return;
        }

        binding.Grid.RowDefinitions[0].Height =
            new GridLength(binding.Node.Ratio, GridUnitType.Star);
        binding.Grid.RowDefinitions[2].Height =
            new GridLength(1 - binding.Node.Ratio, GridUnitType.Star);
    }

    private void ClearDockedLayoutVisual()
    {
        ClearDockSplitterBindings();
        if (_dockedLayoutRoot is null)
        {
            return;
        }

        foreach (var session in Sessions)
        {
            RemoveElementFromParent(session.Host.View);
        }

        RemoveElementFromParent(_dockedLayoutRoot);
        _dockedLayoutRoot = null;
    }

    private void ClearDockSplitterBindings()
    {
        foreach (var binding in _dockSplitterBindings)
        {
            binding.SaveGeneration++;
            binding.MeasureGeneration++;
            binding.Splitter.DragStarted -= DockedSplitter_DragStarted;
            binding.Splitter.DragCompleted -= DockedSplitter_DragCompleted;
            if (binding.DefinitionDescriptor is { } descriptor &&
                binding.DefinitionChangedHandler is { } handler)
            {
                foreach (var definition in binding.ObservedDefinitions)
                {
                    descriptor.RemoveValueChanged(definition, handler);
                }
            }
        }

        _dockSplitterBindings.Clear();
    }

    private void EnsureTerminalSurfaceChild(FrameworkElement element)
    {
        if (VisualTreeHelper.GetParent(element) is null)
        {
            TerminalSurface.Children.Add(element);
        }
    }

    private static bool HasUnavailableTerminalState(
        TerminalSessionViewModel session)
    {
        return session.LifecycleSnapshot.Phase is
            TerminalLifecyclePhase.Failed or
            TerminalLifecyclePhase.Exited;
    }

    private FrameworkElement CreateTerminalStatePresenter(
        TerminalSessionViewModel session)
    {
        var presenter = new ContentControl
        {
            Content = session,
            ContentTemplate = (DataTemplate)FindResource(
                "UnavailableSessionTemplate"),
            Focusable = false,
        };
        AutomationProperties.SetName(
            presenter,
            $"{session.Title}: {session.Status}");
        return presenter;
    }

    private void ClearTerminalStatePresenters()
    {
        foreach (var presenter in _terminalStatePresenters)
        {
            TerminalSurface.Children.Remove(presenter);
        }

        _terminalStatePresenters.Clear();
    }

    private static void RemoveElementFromParent(FrameworkElement element)
    {
        switch (VisualTreeHelper.GetParent(element))
        {
            case Panel panel:
                panel.Children.Remove(element);
                break;
            case Decorator decorator when ReferenceEquals(decorator.Child, element):
                decorator.Child = null;
                break;
            case ContentControl contentControl when ReferenceEquals(contentControl.Content, element):
                contentControl.Content = null;
                break;
        }
    }

    private sealed class DockSplitterBinding(
        TerminalDockLayoutNode node,
        Grid grid,
        GridSplitter splitter)
    {
        public TerminalDockLayoutNode Node { get; } = node;

        public Grid Grid { get; } = grid;

        public GridSplitter Splitter { get; } = splitter;

        public double? DragStartRatio { get; set; }

        public double? PendingPreviousRatio { get; set; }

        public bool IsDragging { get; set; }

        public DependencyPropertyDescriptor? DefinitionDescriptor { get; set; }

        public EventHandler? DefinitionChangedHandler { get; set; }

        public object[] ObservedDefinitions { get; set; } = [];

        public long MeasureGeneration { get; set; }

        public long SaveGeneration { get; set; }
    }

    private sealed class TerminalSplitterBinding(
        DependencyPropertyDescriptor definitionDescriptor,
        object firstDefinition,
        object secondDefinition,
        EventHandler definitionChangedHandler)
    {
        public DependencyPropertyDescriptor DefinitionDescriptor { get; } =
            definitionDescriptor;

        public object FirstDefinition { get; } = firstDefinition;

        public object SecondDefinition { get; } = secondDefinition;

        public EventHandler DefinitionChangedHandler { get; } =
            definitionChangedHandler;

        public Dictionary<TerminalLayoutMode, TerminalPaneLayout>?
            DragStartLayouts
        { get; set; }

        public bool IsDragging { get; set; }
    }

    private readonly record struct DockMenuRequest(
        Guid DraggedSessionId,
        Guid TargetSessionId,
        TerminalDockEdge Edge);

    private void AddTerminalColumns(int count, IReadOnlyList<double>? savedWeights)
    {
        var weights = ResolvePaneWeights(savedWeights, count);
        for (var index = 0; index < count; index++)
        {
            TerminalSurface.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(weights[index], GridUnitType.Star)
            });
            if (index < count - 1)
            {
                TerminalSurface.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(5)
                });
            }
        }
    }

    private void AddTerminalRows(int count, IReadOnlyList<double>? savedWeights)
    {
        var weights = ResolvePaneWeights(savedWeights, count);
        for (var index = 0; index < count; index++)
        {
            TerminalSurface.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(weights[index], GridUnitType.Star)
            });
            if (index < count - 1)
            {
                TerminalSurface.RowDefinitions.Add(new RowDefinition
                {
                    Height = new GridLength(5)
                });
            }
        }
    }

    private void AddTerminalSplitters(bool tiled, int rows, int columns)
    {
        if (!tiled)
        {
            return;
        }

        for (var column = 1; column < columns; column++)
        {
            var splitter = CreateTerminalSplitter(
                GridResizeDirection.Columns,
                Cursors.SizeWE,
                $"Resize terminal columns {column} and {column + 1}");
            Grid.SetColumn(splitter, column * 2 - 1);
            Grid.SetRow(splitter, 0);
            Grid.SetRowSpan(splitter, TerminalSurface.RowDefinitions.Count);
            AddTerminalSplitter(splitter);
        }

        for (var row = 1; row < rows; row++)
        {
            var splitter = CreateTerminalSplitter(
                GridResizeDirection.Rows,
                Cursors.SizeNS,
                $"Resize terminal rows {row} and {row + 1}");
            Grid.SetRow(splitter, row * 2 - 1);
            Grid.SetColumn(splitter, 0);
            Grid.SetColumnSpan(splitter, TerminalSurface.ColumnDefinitions.Count);
            AddTerminalSplitter(splitter);
        }
    }

    private static GridSplitter CreateTerminalSplitter(
        GridResizeDirection direction,
        Cursor cursor,
        string accessibleName)
    {
        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = direction,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ShowsPreview = false,
            KeyboardIncrement = 10,
            Focusable = true,
            Cursor = cursor,
            Opacity = 0.65,
            ToolTip = accessibleName
        };
        splitter.SetResourceReference(Control.BackgroundProperty, "BorderBrush");
        AutomationProperties.SetName(splitter, accessibleName);
        return splitter;
    }

    private void AddTerminalSplitter(GridSplitter splitter)
    {
        var binding = AttachTerminalSplitterDefinitionObserver(splitter);
        splitter.Tag = binding;
        splitter.DragStarted += TerminalSplitter_DragStarted;
        splitter.DragCompleted += TerminalSplitter_DragCompleted;
        Panel.SetZIndex(splitter, Sessions.Count + 20);
        _terminalSplitters.Add(splitter);
        TerminalSurface.Children.Add(splitter);
    }

    private void RemoveTerminalSplitters()
    {
        foreach (var splitter in _terminalSplitters)
        {
            splitter.DragStarted -= TerminalSplitter_DragStarted;
            splitter.DragCompleted -= TerminalSplitter_DragCompleted;
            if (splitter.Tag is TerminalSplitterBinding binding)
            {
                binding.DefinitionDescriptor.RemoveValueChanged(
                    binding.FirstDefinition,
                    binding.DefinitionChangedHandler);
                binding.DefinitionDescriptor.RemoveValueChanged(
                    binding.SecondDefinition,
                    binding.DefinitionChangedHandler);
            }

            splitter.Tag = null;
            TerminalSurface.Children.Remove(splitter);
        }

        _terminalSplitters.Clear();
        _activeTerminalSplitterDrags = 0;
        _terminalSplitterMeasureGeneration++;
        _terminalSplitterSaveGeneration++;
        _pendingAccessibleTerminalPaneLayouts = null;
    }

    private void TerminalSplitter_DragStarted(
        object sender,
        DragStartedEventArgs e)
    {
        _ = e;
        if (sender is GridSplitter { Tag: TerminalSplitterBinding binding })
        {
            binding.IsDragging = true;
            binding.DragStartLayouts = CopyTerminalPaneLayouts();
            _activeTerminalSplitterDrags++;
            _terminalSplitterMeasureGeneration++;
        }
    }

    private async void TerminalSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is not GridSplitter { Tag: TerminalSplitterBinding binding })
        {
            return;
        }

        var previousLayouts =
            binding.DragStartLayouts ?? CopyTerminalPaneLayouts();
        binding.DragStartLayouts = null;
        binding.IsDragging = false;
        _activeTerminalSplitterDrags =
            Math.Max(0, _activeTerminalSplitterDrags - 1);
        if (e.Canceled)
        {
            _document.Settings.TerminalPaneLayouts = previousLayouts;
            UpdateSessionVisibility();
            StatusText.Text = "Pane resize cancelled.";
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        _applyingAccessibleTerminalPaneWeights = true;
        try
        {
            CaptureTerminalPaneWeights();
        }
        finally
        {
            _applyingAccessibleTerminalPaneWeights = false;
        }

        if (!await SaveWorkspaceAsync())
        {
            _document.Settings.TerminalPaneLayouts = previousLayouts;
            UpdateSessionVisibility();
            return;
        }

        StatusText.Text = "Pane sizes saved.";
    }

    private TerminalSplitterBinding AttachTerminalSplitterDefinitionObserver(
        GridSplitter splitter)
    {
        DependencyPropertyDescriptor descriptor;
        object first;
        object second;
        if (splitter.ResizeDirection == GridResizeDirection.Columns)
        {
            var index = Grid.GetColumn(splitter);
            descriptor = DependencyPropertyDescriptor.FromProperty(
                    ColumnDefinition.WidthProperty,
                    typeof(ColumnDefinition))
                ?? throw new InvalidOperationException(
                    "Could not observe terminal column widths.");
            first = TerminalSurface.ColumnDefinitions[index - 1];
            second = TerminalSurface.ColumnDefinitions[index + 1];
        }
        else
        {
            var index = Grid.GetRow(splitter);
            descriptor = DependencyPropertyDescriptor.FromProperty(
                    RowDefinition.HeightProperty,
                    typeof(RowDefinition))
                ?? throw new InvalidOperationException(
                    "Could not observe terminal row heights.");
            first = TerminalSurface.RowDefinitions[index - 1];
            second = TerminalSurface.RowDefinitions[index + 1];
        }

        EventHandler handler = (_, _) =>
            QueueAccessibleTerminalPaneMeasurement();
        descriptor.AddValueChanged(first, handler);
        descriptor.AddValueChanged(second, handler);
        return new TerminalSplitterBinding(
            descriptor,
            first,
            second,
            handler);
    }

    private void QueueAccessibleTerminalPaneMeasurement()
    {
        if (_closing ||
            _applyingAccessibleTerminalPaneWeights ||
            _activeTerminalSplitterDrags > 0)
        {
            return;
        }

        var generation = ++_terminalSplitterMeasureGeneration;
        var operation = Dispatcher.InvokeAsync(
            () =>
            {
                if (_closing ||
                    _applyingAccessibleTerminalPaneWeights ||
                    _activeTerminalSplitterDrags > 0 ||
                    _terminalSplitterMeasureGeneration != generation)
                {
                    return;
                }

                CaptureAccessibleTerminalPaneChange();
            },
            System.Windows.Threading.DispatcherPriority.Render);
        BackgroundTaskObserver.Observe(
            operation.Task,
            Dispatcher,
            "Measuring an accessible terminal pane resize");
    }

    private void CaptureAccessibleTerminalPaneChange()
    {
        var previousLayouts = CopyTerminalPaneLayouts();
        var measuredLayouts = MeasureTerminalPaneLayouts();

        if (TerminalPaneLayoutsEqual(
                previousLayouts,
                measuredLayouts))
        {
            return;
        }

        _pendingAccessibleTerminalPaneLayouts ??= previousLayouts;
        var generation = ++_terminalSplitterSaveGeneration;
        BackgroundTaskObserver.Observe(
            PersistAccessibleTerminalPaneChangeAsync(
                generation,
                measuredLayouts),
            Dispatcher,
            "Saving an accessible terminal pane resize");
    }

    private async Task PersistAccessibleTerminalPaneChangeAsync(
        long generation,
        Dictionary<TerminalLayoutMode, TerminalPaneLayout> measuredLayouts)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        if (_closing ||
            _activeTerminalSplitterDrags > 0 ||
            _terminalSplitterSaveGeneration != generation)
        {
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        if (_closing ||
            _activeTerminalSplitterDrags > 0 ||
            _terminalSplitterSaveGeneration != generation)
        {
            return;
        }

        var previousLayouts = _pendingAccessibleTerminalPaneLayouts;
        _pendingAccessibleTerminalPaneLayouts = null;
        _document.Settings.TerminalPaneLayouts = measuredLayouts;
        if (previousLayouts is null || await SaveWorkspaceAsync())
        {
            StatusText.Text = "Accessible pane size saved.";
            return;
        }

        _document.Settings.TerminalPaneLayouts = previousLayouts;
        UpdateSessionVisibility();
    }

    private static bool TerminalPaneLayoutsEqual(
        IReadOnlyDictionary<TerminalLayoutMode, TerminalPaneLayout> first,
        IReadOnlyDictionary<TerminalLayoutMode, TerminalPaneLayout> second)
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        foreach (var pair in first)
        {
            if (!second.TryGetValue(pair.Key, out var other) ||
                !PaneWeightsEqual(
                    pair.Value.ColumnWeights,
                    other.ColumnWeights) ||
                !PaneWeightsEqual(
                    pair.Value.RowWeights,
                    other.RowWeights))
            {
                return false;
            }
        }

        return true;
    }

    private static bool PaneWeightsEqual(
        IReadOnlyList<double> first,
        IReadOnlyList<double> second)
    {
        return first.Count == second.Count &&
               first
                   .Zip(second)
                   .All(pair =>
                       Math.Abs(pair.First - pair.Second) < 0.0001);
    }

    private Dictionary<TerminalLayoutMode, TerminalPaneLayout>
        CopyTerminalPaneLayouts()
    {
        return _document.Settings.TerminalPaneLayouts
            .ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Copy());
    }

    private void CaptureTerminalPaneWeights()
    {
        var layouts = MeasureTerminalPaneLayouts();
        _document.Settings.TerminalPaneLayouts = layouts;
        var layout = _document.Settings.TerminalLayout;
        if (layout is TerminalLayoutMode.Single or TerminalLayoutMode.Docked ||
            Sessions.Count < 2 ||
            !layouts.TryGetValue(layout, out var paneLayout))
        {
            return;
        }

        if (_terminalColumnCount > 1)
        {
            ApplyColumnWeights(paneLayout.ColumnWeights);
        }

        if (_terminalRowCount > 1)
        {
            ApplyRowWeights(paneLayout.RowWeights);
        }
    }

    private Dictionary<TerminalLayoutMode, TerminalPaneLayout>
        MeasureTerminalPaneLayouts()
    {
        var layouts = CopyTerminalPaneLayouts();
        var layout = _document.Settings.TerminalLayout;
        if (layout is TerminalLayoutMode.Single or TerminalLayoutMode.Docked ||
            Sessions.Count < 2)
        {
            return layouts;
        }

        if (!layouts.TryGetValue(layout, out var paneLayout))
        {
            paneLayout = new TerminalPaneLayout();
            layouts[layout] = paneLayout;
        }

        if (_terminalColumnCount > 1)
        {
            paneLayout.ColumnWeights = CaptureColumnWeights(
                _terminalColumnCount);
        }

        if (_terminalRowCount > 1)
        {
            paneLayout.RowWeights = CaptureRowWeights(_terminalRowCount);
        }

        return layouts;
    }

    private List<double> CaptureColumnWeights(int count)
    {
        return NormalizePaneWeights(
            Enumerable.Range(0, count)
                .Select(index => TerminalSurface.ColumnDefinitions[index * 2].ActualWidth));
    }

    private List<double> CaptureRowWeights(int count)
    {
        return NormalizePaneWeights(
            Enumerable.Range(0, count)
                .Select(index => TerminalSurface.RowDefinitions[index * 2].ActualHeight));
    }

    private void ApplyColumnWeights(IReadOnlyList<double> weights)
    {
        for (var index = 0; index < weights.Count; index++)
        {
            TerminalSurface.ColumnDefinitions[index * 2].Width =
                new GridLength(weights[index], GridUnitType.Star);
        }
    }

    private void ApplyRowWeights(IReadOnlyList<double> weights)
    {
        for (var index = 0; index < weights.Count; index++)
        {
            TerminalSurface.RowDefinitions[index * 2].Height =
                new GridLength(weights[index], GridUnitType.Star);
        }
    }

    private static IReadOnlyList<double> ResolvePaneWeights(
        IReadOnlyList<double>? savedWeights,
        int count)
    {
        return savedWeights?.Count == count &&
               savedWeights.All(weight => double.IsFinite(weight) && weight > 0)
            ? savedWeights
            : Enumerable.Repeat(1d, count).ToArray();
    }

    private static List<double> NormalizePaneWeights(IEnumerable<double> weights)
    {
        var captured = weights
            .Select(weight => double.IsFinite(weight) && weight > 0 ? weight : 1)
            .ToArray();
        var total = captured.Sum();
        return total > 0
            ? captured.Select(weight => weight / total).ToList()
            : Enumerable.Repeat(1d / Math.Max(1, captured.Length), captured.Length).ToList();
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
                (_showStartPage || Sessions.Count == 0 && _document.ShellPreferences.ShowStartPage)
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
    }

    private void StartPage_Click(object sender, RoutedEventArgs e)
    {
        ++_terminalFocusRequestGeneration;
        _showStartPage = true;
        UpdateSessionVisibility();
        RecentConnectionsList.Focus();
    }

    private void ResumeSessions_Click(object sender, RoutedEventArgs e)
    {
        _showStartPage = false;
        UpdateSessionVisibility();
        if (SessionStrip.SelectedItem is TerminalSessionViewModel session) QueueTerminalFocus(session);
    }

    private async void RecentConnection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RecentConnection recent }) return;
        var profile = _document.Profiles.FirstOrDefault(item => item.Id == recent.ProfileId) ?? recent.CreateProfile();
        await OpenSessionAsync(profile);
    }

    private async void ClearRecentConnections_Click(object sender, RoutedEventArgs e)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var previous = _document.RecentConnections;
        _document.RecentConnections = [];
        if (!await SaveWorkspaceAsync()) _document.RecentConnections = previous;
        RefreshStartPage();
    }

    private async void ToggleToolbar_Click(object sender, RoutedEventArgs e)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var previous = _document.ShellPreferences;
        _document.ShellPreferences = previous with { ShowToolbar = !previous.ShowToolbar };
        if (!await SaveWorkspaceAsync()) _document.ShellPreferences = previous;
        ApplyShellPreferences();
    }

    private void ServerTree_SelectedItemChanged(
        object sender,
        RoutedPropertyChangedEventArgs<object> e)
    {
        _selectedTreeItem = e.NewValue as TreeItemViewModel;
        if (!_rebuildingTree && !_changingTreeHighlight && _selectedTreeItem is { } item)
            HighlightTreeItem(item, Keyboard.Modifiers.HasFlag(ModifierKeys.Control), Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
        UpdateTreeSelectionActions();
    }

    private static Guid TreeItemId(TreeItemViewModel item) => item.Folder?.Id ?? item.Profile!.Id;

    private IReadOnlyList<Guid> HighlightedTreeRoots() => TreeSelectionOperations.Roots(
        _highlightedTreeIds,
        _document.Folders, _document.Profiles);

    private void SetTreeHighlights(IEnumerable<Guid> ids)
    {
        _highlightedTreeIds.Clear();
        _highlightedTreeIds.UnionWith(ids);
        foreach (var node in EnumerateTreeNodes(TreeRoots)) node.IsHighlighted = _highlightedTreeIds.Contains(TreeItemId(node));
    }

    private IEnumerable<TreeItemViewModel> VisibleTreeNodes(IEnumerable<TreeItemViewModel> roots)
    {
        foreach (var node in roots)
        {
            yield return node;
            if (node.IsExpanded)
                foreach (var child in VisibleTreeNodes(node.Children)) yield return child;
        }
    }

    private void HighlightTreeItem(TreeItemViewModel item, bool control, bool shift)
    {
        var id = TreeItemId(item);
        if (shift && _highlightAnchorId is Guid anchor)
        {
            var visible = VisibleTreeNodes(TreeRoots).Select(TreeItemId).ToList();
            var start = visible.IndexOf(anchor);
            var end = visible.IndexOf(id);
            if (start >= 0 && end >= 0)
            {
                var range = visible.Skip(Math.Min(start, end)).Take(Math.Abs(end - start) + 1);
                SetTreeHighlights(control ? _highlightedTreeIds.Concat(range).ToArray() : range);
                return;
            }
        }
        if (!control) SetTreeHighlights([id]);
        else
        {
            var next = _highlightedTreeIds.ToHashSet();
            if (!next.Add(id)) next.Remove(id);
            SetTreeHighlights(next);
        }
        _highlightAnchorId = id;
    }

    private void UpdateTreeSelectionActions()
    {
        var enabled = false;
        try
        {
            enabled = GetMoveDestinations(_selectedTreeItem).Count > 0;
        }
        catch (InvalidOperationException)
        {
            // A repaired or externally replaced tree can briefly rebuild while
            // selection still references its previous projection.
        }

        MoveTreeItemMenu.IsEnabled = enabled;
        MoveTreeItemContextMenu.IsEnabled = enabled;
        var contextActions =
            TreeContextMenuSelection.GetActionState(_selectedTreeItem);
        ServerPropertiesContextMenu.Visibility =
            contextActions.ShowServerProperties
                ? Visibility.Visible
                : Visibility.Collapsed;
        ServerPropertiesContextSeparator.Visibility =
            ServerPropertiesContextMenu.Visibility;
        RenameFolderContextMenu.Visibility =
            contextActions.ShowFolderRename
                ? Visibility.Visible
                : Visibility.Collapsed;
        RefreshToolbarCommandAvailability();
    }

    private IReadOnlyList<ConnectionTreeMoveDestination>
        GetMoveDestinations(TreeItemViewModel? item)
    {
        if (item?.Folder is ConnectionFolder folder)
        {
            return _treeOperations.GetFolderMoveDestinations(
                folder.Id,
                _document.Folders);
        }

        if (item?.Profile is ConnectionProfile profile)
        {
            return _treeOperations.GetProfileMoveDestinations(
                profile.Id,
                _document.Profiles,
                _document.Folders);
        }

        return [];
    }

    private async void MoveTreeItem_Click(
        object sender,
        RoutedEventArgs e)
    {
        var item = _selectedTreeItem;
        if (item is null)
        {
            return;
        }

        IReadOnlyList<ConnectionTreeMoveDestination> destinations;
        try
        {
            destinations = GetMoveDestinations(item);
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
            RebuildTree(SearchText.Text);
            return;
        }

        if (destinations.Count == 0)
        {
            StatusText.Text =
                $"{item.Name} has no other valid destination.";
            UpdateTreeSelectionActions();
            return;
        }

        var dialog = new MoveTreeItemWindow(item.Name, destinations)
        {
            Owner = this,
        };
        if (dialog.ShowDialog() != true ||
            dialog.SelectedDestination is not { } destination)
        {
            return;
        }

        await MoveTreeItemAsync(
            item,
            destination.FolderId,
            destination.DisplayName);
        e.Handled = true;
    }

    private void BatchSelection_Changed(object sender, RoutedEventArgs e)
    {
        if (_updatingBatchSelection ||
            sender is not CheckBox { Tag: TreeItemViewModel item } checkBox)
        {
            return;
        }

        var selected = checkBox.IsChecked == true;
        if (item.Profile is ConnectionProfile profile)
        {
            if (selected)
            {
                _batchProfileIds.Add(profile.Id);
            }
            else
            {
                _batchProfileIds.Remove(profile.Id);
            }
        }
        else if (item.Folder is ConnectionFolder folder)
        {
            var folderIds = GetDescendantFolderIds(folder.Id);
            foreach (var childProfile in _document.Profiles.Where(
                         profile => profile.FolderId is Guid id && folderIds.Contains(id)))
            {
                if (selected)
                {
                    _batchProfileIds.Add(childProfile.Id);
                }
                else
                {
                    _batchProfileIds.Remove(childProfile.Id);
                }
            }
        }

        RefreshBatchSelection();
        e.Handled = true;
    }

    private async void ServerTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _treeDragStart = e.GetPosition(ServerTree);
        _treeDragCandidate = null;
        if (e.OriginalSource is not DependencyObject source ||
            FindVisualAncestor<ToggleButton>(source) is not null ||
            GetTreeViewItem(source) is not { DataContext: TreeItemViewModel item } container)
        {
            return;
        }

        _treeDragCandidate = item;
        var modifiers = Keyboard.Modifiers;
        HighlightTreeItem(item, modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Shift));
        _changingTreeHighlight = true;
        try
        {
            container.IsSelected = true;
            _ = container.Focus();
        }
        finally
        {
            _changingTreeHighlight = false;
        }
        e.Handled = true;

        // The preview handler consumes the input to manage tree selection.
        if (e.ClickCount != 2 || modifiers != ModifierKeys.None)
        {
            return;
        }

        _treeDragCandidate = null;
        if (item.Profile is ConnectionProfile profile)
        {
            await OpenSessionAsync(profile);
        }
        else if (container.HasItems)
        {
            container.SetCurrentValue(TreeViewItem.IsExpandedProperty, !container.IsExpanded);
        }
    }

    private void ServerTree_PreviewMouseRightButtonDown(
        object sender,
        MouseButtonEventArgs e)
    {
        if (GetTreeItem(e.OriginalSource) is { } item && !_highlightedTreeIds.Contains(TreeItemId(item)))
            HighlightTreeItem(item, false, false);
        _changingTreeHighlight = true;
        try
        {
            _ = sender;
            _ = TreeContextMenuSelection.TrySelectItem(
                ServerTree,
                e.OriginalSource);
        }
        finally { _changingTreeHighlight = false; }
    }

    private void ServerTree_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _treeDragCandidate is null)
        {
            return;
        }

        var current = e.GetPosition(ServerTree);
        if (Math.Abs(current.X - _treeDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _treeDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var dragged = _treeDragCandidate;
        _treeDragCandidate = null;
        try
        {
            DragDrop.DoDragDrop(
                ServerTree,
                new DataObject(typeof(TreeItemViewModel), dragged),
                DragDropEffects.Move | DragDropEffects.Copy);
        }
        finally
        {
            SetTreeDropIndicator(null);
        }
    }

    private void ServerTree_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TreeItemViewModel)) is not TreeItemViewModel dragged)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var action = ResolveTreeDropAction(dragged, e.OriginalSource, e);
        SetTreeDropIndicator(action);
        e.Effects = action is not null
            ? (IsCopyDrop(e) ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void ServerTree_DragLeave(object sender, DragEventArgs e)
    {
        _ = sender;
        _ = e;
        SetTreeDropIndicator(null);
    }

    private async void ServerTree_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(TreeItemViewModel)) is not TreeItemViewModel dragged)
        {
            return;
        }

        var action = ResolveTreeDropAction(dragged, e.OriginalSource, e);
        SetTreeDropIndicator(null);
        if (action is null)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var copy = IsCopyDrop(e);
        var moved = copy ? await DuplicateTreeDropAsync(dragged, action) : await ReorderTreeItemAsync(dragged, action);

        e.Effects = moved
            ? (copy ? DragDropEffects.Copy : DragDropEffects.Move)
            : DragDropEffects.None;
        e.Handled = true;
    }

    private TreeDropAction? ResolveTreeDropAction(
        TreeItemViewModel dragged,
        object originalSource,
        DragEventArgs e)
    {
        var targetContainer = GetTreeViewItem(originalSource);
        var target = targetContainer?.DataContext as TreeItemViewModel;
        if (target is null || targetContainer is null)
        {
            return new TreeDropAction(
                null,
                TreeDropPlacement.After,
                null,
                null);
        }

        if (!IsCopyDrop(e) && (ReferenceEquals(dragged, target) ||
            (dragged.Folder?.Id ?? dragged.Profile?.Id) ==
            (target.Folder?.Id ?? target.Profile?.Id)))
        {
            return null;
        }

        if (target.Folder is ConnectionFolder targetFolder)
        {
            var targetSurface = GetTreeItemHeaderSurface(targetContainer);
            var position = e.GetPosition(targetSurface).Y /
                Math.Max(1, targetSurface.ActualHeight);
            var placement = position < 0.3
                ? TreeDropPlacement.Before
                : position > 0.7
                    ? TreeDropPlacement.After
                    : TreeDropPlacement.Inside;
            var destinationFolderId = placement == TreeDropPlacement.Inside
                ? targetFolder.Id
                : targetFolder.ParentId;
            var canMove = IsCopyDrop(e) || (placement == TreeDropPlacement.Inside
                ? CanMoveTreeItemTo(dragged, destinationFolderId)
                : CanManuallyMoveTreeItemTo(
                    dragged,
                    destinationFolderId));
            return canMove
                ? new TreeDropAction(
                    target,
                    placement,
                    destinationFolderId,
                    placement == TreeDropPlacement.Inside
                        ? null
                        : targetFolder.Id)
                : null;
        }

        if (target.Profile is ConnectionProfile targetProfile)
        {
            var destinationFolderId = targetProfile.FolderId;
            if (!IsCopyDrop(e) && !CanManuallyMoveTreeItemTo(
                    dragged,
                    destinationFolderId))
            {
                return null;
            }

            var targetSurface = GetTreeItemHeaderSurface(targetContainer);
            var placement = e.GetPosition(targetSurface).Y <
                targetSurface.ActualHeight / 2
                ? TreeDropPlacement.Before
                : TreeDropPlacement.After;
            return new TreeDropAction(
                target,
                placement,
                destinationFolderId,
                targetProfile.Id);
        }

        return null;
    }

    private bool CanManuallyMoveTreeItemTo(
        TreeItemViewModel item,
        Guid? destinationFolderId)
    {
        if (item.Folder is ConnectionFolder folder)
        {
            return _treeOperations.CanMoveFolder(
                folder.Id,
                destinationFolderId,
                _document.Folders);
        }

        if (item.Profile is not null)
        {
            return destinationFolderId is null ||
                _document.Folders.Any(folder =>
                    folder.Id == destinationFolderId);
        }

        return false;
    }

    private void SetTreeDropIndicator(TreeDropAction? action)
    {
        if (_treeDropIndicatorTarget is not null)
        {
            _treeDropIndicatorTarget.DropIndicator = TreeDropIndicator.None;
        }

        _treeDropIndicatorTarget = action?.Target;
        if (_treeDropIndicatorTarget is null)
        {
            return;
        }

        _treeDropIndicatorTarget.DropIndicator = action!.Placement switch
        {
            TreeDropPlacement.Before => TreeDropIndicator.Before,
            TreeDropPlacement.After => TreeDropIndicator.After,
            TreeDropPlacement.Inside => TreeDropIndicator.Inside,
            _ => TreeDropIndicator.None,
        };
    }

    private async Task<bool> ReorderTreeItemAsync(
        TreeItemViewModel item,
        TreeDropAction action)
    {
        var itemId = item.Folder?.Id ?? item.Profile?.Id;
        if (itemId is not Guid id)
        {
            return false;
        }

        var expandedDestinationIds = GetFolderAndAncestorIds(
            action.DestinationFolderId);
        try
        {
            var preparedShellPreferences =
                CreateExpandedFolderPreferences(
                    _document.Folders,
                    expandedDestinationIds);
            await _treeCommit.ReorderTreeItemAsync(
                _document,
                id,
                action.DestinationFolderId,
                action.RelativeItemId,
                insertAfter: action.Placement == TreeDropPlacement.After,
                preparedShellPreferences);
            foreach (var expandedFolder in _document.Folders.Where(folder =>
                         expandedDestinationIds.Contains(folder.Id)))
            {
                expandedFolder.IsExpanded = true;
            }

            StatusText.Text = action.Target is null
                ? $"Moved {item.Name} to the end of the top level. " +
                  "Tree sort is now Manual."
                : $"Moved {item.Name} " +
                  $"{action.Placement.ToString().ToLowerInvariant()} " +
                  $"{action.Target.Name}. Tree sort is now Manual.";
            RebuildTree(SearchText.Text, id);
            return true;
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
            RebuildTree(SearchText.Text, id);
            return false;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            RebuildTree(SearchText.Text, id);
            return false;
        }
    }

    private async Task<bool> DuplicateTreeDropAsync(TreeItemViewModel item, TreeDropAction action)
    {
        try
        {
            var ids = _highlightedTreeIds.Contains(TreeItemId(item)) ? HighlightedTreeRoots() : [TreeItemId(item)];
            var copies = await _treeCommit.DuplicateAsync(_document, ids, action.DestinationFolderId,
                action.RelativeItemId, action.Placement == TreeDropPlacement.After);
            RebuildTree(SearchText.Text, copies[0]);
            SetTreeHighlights(copies);
            StatusText.Text = $"Copied {copies.Count} item(s).";
            return true;
        }
        catch (Exception exception) { ShowWorkspaceSaveFailure(exception); return false; }
    }

    private bool CanMoveTreeItemTo(
        TreeItemViewModel item,
        Guid? targetFolderId)
    {
        if (item.Folder is ConnectionFolder folder)
        {
            return folder.ParentId != targetFolderId &&
                   _treeOperations.CanMoveFolder(
                       folder.Id,
                       targetFolderId,
                       _document.Folders);
        }

        if (item.Profile is ConnectionProfile profile)
        {
            return profile.FolderId != targetFolderId &&
                   (targetFolderId is null ||
                    _document.Folders.Any(folder =>
                        folder.Id == targetFolderId));
        }

        return false;
    }

    private async Task<bool> MoveTreeItemAsync(
        TreeItemViewModel item,
        Guid? targetFolderId,
        string targetDisplayName)
    {
        var itemId = item.Folder?.Id ?? item.Profile?.Id;
        if (itemId is null ||
            !CanMoveTreeItemTo(item, targetFolderId))
        {
            StatusText.Text =
                $"{item.Name} is already in that location or cannot be moved there.";
            return false;
        }

        var expandedDestinationIds =
            GetFolderAndAncestorIds(targetFolderId);
        try
        {
            var preparedShellPreferences =
                CreateExpandedFolderPreferences(
                    _document.Folders,
                    expandedDestinationIds);
            if (item.Folder is ConnectionFolder folder)
            {
                await _treeCommit.MoveFolderAsync(
                    _document,
                    folder.Id,
                    targetFolderId,
                    preparedShellPreferences);
            }
            else if (item.Profile is ConnectionProfile profile)
            {
                await _treeCommit.MoveProfileAsync(
                    _document,
                    profile.Id,
                    targetFolderId,
                    preparedShellPreferences);
            }

            foreach (var expandedFolder in _document.Folders.Where(folder =>
                         expandedDestinationIds.Contains(folder.Id)))
            {
                expandedFolder.IsExpanded = true;
            }

            StatusText.Text =
                $"Moved {item.Name} to {targetDisplayName}.";
            RebuildTree(SearchText.Text, itemId);
            return true;
        }
        catch (InvalidOperationException exception)
        {
            StatusText.Text = exception.Message;
            RebuildTree(SearchText.Text, itemId);
            return false;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            RebuildTree(SearchText.Text, itemId);
            return false;
        }
    }

    private TreeItemViewModel? GetTreeItem(object originalSource)
    {
        return GetTreeViewItem(originalSource)?.DataContext as
            TreeItemViewModel;
    }

    private TreeViewItem? GetTreeViewItem(object originalSource)
        => TreeContextMenuSelection.FindItem(ServerTree, originalSource);

    private static FrameworkElement GetTreeItemHeaderSurface(
        TreeViewItem item)
    {
        return item.Template.FindName("HeaderSurface", item) as
            FrameworkElement ?? item;
    }

    private void SearchText_Changed(object sender, TextChangedEventArgs e)
    {
        RebuildTree(SearchText.Text);
    }

    private void RebuildTree(
        string? filter = null,
        Guid? selectedItemId = null)
    {
        _rebuildingTree = true;
        selectedItemId ??= _selectedTreeItem is { } current ? TreeItemId(current) : null;
        UpdateTreeSortOrder();
        TreeRoots.Clear();
        var foldersByParent = _document.Folders
            .Where(folder => folder.ParentId is not null && folder.ParentId != folder.Id)
            .GroupBy(folder => folder.ParentId!.Value)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var profilesByFolder = _document.Profiles
            .Where(profile => profile.FolderId is not null)
            .GroupBy(profile => profile.FolderId!.Value)
            .ToDictionary(group => group.Key, group => group.ToArray());

        foreach (var folder in _document.Folders.Where(folder => folder.ParentId is null))
        {
            var node = BuildFolderNode(folder, foldersByParent, profilesByFolder, []);
            var filtered = TreeSearchFilter.Apply(node, filter);
            if (filtered is not null)
            {
                TreeRoots.Add(filtered);
            }
        }

        foreach (var profile in _document.Profiles.Where(profile => profile.FolderId is null))
        {
            var node = new TreeItemViewModel(profile);
            var filtered = TreeSearchFilter.Apply(node, filter);
            if (filtered is not null)
            {
                TreeRoots.Add(filtered);
            }
        }

        SortNodes(TreeRoots);
        if (selectedItemId is Guid id)
        {
            var selected = EnumerateTreeNodes(TreeRoots)
                .FirstOrDefault(node =>
                    (node.Folder?.Id ?? node.Profile?.Id) == id);
            if (selected is not null)
            {
                selected.IsSelected = true;
                _selectedTreeItem = selected;
            }
        }

        RefreshBatchSelection();
        RefreshTreeOpenIndicators();
        RefreshSessionColorTags();
        _highlightedTreeIds.IntersectWith(EnumerateTreeNodes(TreeRoots).Select(TreeItemId));
        if (_highlightedTreeIds.Count == 0 && selectedItemId is Guid selectedId) _highlightedTreeIds.Add(selectedId);
        SetTreeHighlights(_highlightedTreeIds.ToArray());
        _rebuildingTree = false;
        UpdateTreeSelectionActions();
        RefreshStartPage();
    }

    /// <summary>
    /// Marks saved servers that currently have an open session tab so the
    /// tree can show a live indicator. Runs on every tree rebuild and
    /// whenever a tab opens or closes.
    /// </summary>
    private void RefreshTreeOpenIndicators()
    {
        var openCounts = Sessions
            .GroupBy(session => session.Profile.Id)
            .ToDictionary(group => group.Key, group => group.Count());
        foreach (var node in EnumerateTreeNodes(TreeRoots))
        {
            if (node.Profile is ConnectionProfile profile)
            {
                node.OpenSessionCount = openCounts.GetValueOrDefault(profile.Id);
            }
        }
    }

    /// <summary>
    /// Gives each open tab the colour tag inherited from its saved server's
    /// folder. Runs on every tree rebuild (folder edits, moves, imports) and
    /// whenever a tab opens. Temporary sessions stay untagged.
    /// </summary>
    /// <summary>
    /// The "+" button after the last tab runs the Quick connect command by
    /// its stable ID, so it follows wherever Quick connect is presented.
    /// </summary>
    private void NewSessionTab_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        e.Handled = true;
        BuildCommandPaletteCommands()
            .FirstOrDefault(command => command.Descriptor.Id == ShellCommandIds.ServerQuickConnectFocus)
            ?.Execute();
    }

    private void RefreshSessionColorTags()
    {
        var foldersById = new Dictionary<Guid, ConnectionFolder>();
        foreach (var folder in _document.Folders)
        {
            foldersById.TryAdd(folder.Id, folder);
        }

        var savedFolderIds = new Dictionary<Guid, Guid?>();
        foreach (var profile in _document.Profiles)
        {
            savedFolderIds.TryAdd(profile.Id, profile.FolderId);
        }

        foreach (var session in Sessions)
        {
            session.ColorTag = savedFolderIds.TryGetValue(session.Profile.Id, out var folderId)
                ? FolderColorTags.Resolve(folderId, foldersById)
                : FolderColorTag.None;
        }
    }

    private HashSet<Guid> GetFolderAndAncestorIds(Guid? folderId)
    {
        var result = new HashSet<Guid>();
        var byId = _document.Folders.ToDictionary(folder => folder.Id);
        var currentId = folderId;
        while (currentId is Guid id &&
               result.Add(id) &&
               byId.TryGetValue(id, out var folder))
        {
            currentId = folder.ParentId;
        }

        return result;
    }

    private void RefreshBatchSelection()
    {
        _batchProfileIds.RemoveWhere(
            id => _document.Profiles.All(profile => profile.Id != id));
        _updatingBatchSelection = true;
        try
        {
            foreach (var node in EnumerateTreeNodes(TreeRoots))
            {
                if (node.Profile is ConnectionProfile profile)
                {
                    node.IsBatchSelected = _batchProfileIds.Contains(profile.Id);
                    continue;
                }

                if (node.Folder is ConnectionFolder folder)
                {
                    var folderIds = GetDescendantFolderIds(folder.Id);
                    var profileIds = _document.Profiles
                        .Where(profile => profile.FolderId is Guid id && folderIds.Contains(id))
                        .Select(profile => profile.Id)
                        .ToArray();
                    var selectedCount = profileIds.Count(_batchProfileIds.Contains);
                    node.IsBatchSelected = selectedCount == 0
                        ? false
                        : selectedCount == profileIds.Length
                            ? true
                            : null;
                }
            }
        }
        finally
        {
            _updatingBatchSelection = false;
        }

        SetCheckedCredentialsMenu.IsEnabled = _batchProfileIds.Count > 0;
        RefreshToolbarCommandAvailability();
    }

    private static IEnumerable<TreeItemViewModel> EnumerateTreeNodes(
        IEnumerable<TreeItemViewModel> roots)
    {
        foreach (var node in roots)
        {
            yield return node;
            foreach (var descendant in EnumerateTreeNodes(node.Children))
            {
                yield return descendant;
            }
        }
    }

    private TreeItemViewModel BuildFolderNode(
        ConnectionFolder folder,
        IReadOnlyDictionary<Guid, ConnectionFolder[]> foldersByParent,
        IReadOnlyDictionary<Guid, ConnectionProfile[]> profilesByFolder,
        HashSet<Guid> ancestors)
    {
        var node = new TreeItemViewModel(folder);
        if (!ancestors.Add(folder.Id))
        {
            return node;
        }

        foreach (var child in foldersByParent.GetValueOrDefault(folder.Id, []))
        {
            node.Children.Add(BuildFolderNode(child, foldersByParent, profilesByFolder, new HashSet<Guid>(ancestors)));
        }

        foreach (var profile in profilesByFolder.GetValueOrDefault(folder.Id, []))
        {
            node.Children.Add(new TreeItemViewModel(profile));
        }

        SortNodes(node.Children);
        return node;
    }

    private void SortNodes(ObservableCollection<TreeItemViewModel> nodes)
    {
        var sorted = nodes
            .OrderBy(node => _treeOrderById.GetValueOrDefault(
                node.Folder?.Id ?? node.Profile!.Id,
                int.MaxValue))
            .ThenBy(node => node.Folder?.Id ?? node.Profile!.Id)
            .ToArray();
        nodes.Clear();
        foreach (var node in sorted)
        {
            nodes.Add(node);
        }
    }

    private void UpdateTreeSortOrder()
    {
        var manualOrderById = _document.ShellPreferences
            .ManualTreeItemOrder
            .Select((id, order) => (id, order))
            .GroupBy(entry => entry.id)
            .ToDictionary(group => group.Key, group => group.First().order);
        var usesManualOrder = _document.ShellPreferences.TreeSort ==
            SessionTreeSortPreference.Manual;
        var missingOrderOffset = manualOrderById.Count;
        var folderNodes = _document.Folders
            .Select((folder, order) => new ConnectionFolderNode(
                folder.Id,
                folder.ParentId,
                usesManualOrder
                    ? manualOrderById.GetValueOrDefault(
                        folder.Id,
                        missingOrderOffset + order)
                    : order,
                folder.Name));
        var profileOrderOffset = _document.Folders.Count;
        var profileNodes = _document.Profiles
            .Select((profile, order) => new ConnectionProfileNode(
                profile.Id,
                profile.FolderId,
                usesManualOrder
                    ? manualOrderById.GetValueOrDefault(
                        profile.Id,
                        missingOrderOffset + profileOrderOffset + order)
                    : profileOrderOffset + order,
                profile.IncludeInBatch,
                profile.Name));
        var sorted = new SessionTreeSorter().Sort(
            folderNodes,
            profileNodes,
            _document.ShellPreferences.TreeSort,
            _document.ShellPreferences.SortFoldersFirst);

        _treeOrderById.Clear();
        foreach (var folder in sorted.Folders)
        {
            _treeOrderById.Add(folder.Id, folder.Order);
        }

        foreach (var profile in sorted.Profiles)
        {
            _treeOrderById.Add(profile.Id, profile.Order);
        }
    }

    private HashSet<Guid> GetDescendantFolderIds(Guid rootId)
    {
        var result = new HashSet<Guid> { rootId };
        var pending = new Queue<Guid>();
        pending.Enqueue(rootId);
        while (pending.TryDequeue(out var parentId))
        {
            foreach (var child in _document.Folders.Where(folder => folder.ParentId == parentId))
            {
                if (result.Add(child.Id))
                {
                    pending.Enqueue(child.Id);
                }
            }
        }

        return result;
    }

    private async Task<string?> EnsureTerminalPathAsync(
        TerminalBackendDescriptor backend)
    {
        var located = TerminalExecutableResolver.Find(
            _document.Settings,
            backend);
        if (located is not null)
        {
            TerminalExecutableResolver.Remember(
                _document.Settings,
                backend,
                located);
            return located;
        }

        var accepted = await ShowSettingsAsync(
            SettingsCategory.Terminal,
            backend);
        if (accepted is null)
        {
            return null;
        }

        located = TerminalExecutableResolver.Find(accepted, backend);
        if (located is null)
        {
            AppMessageBox.Show(
                this,
                $"Choose an executable for the '{backend.DisplayName}' terminal backend.",
                "Cannot connect",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        return located;
    }

    private async Task<bool> SaveWorkspaceAsync()
    {
        // Every caller must hold _workspaceTransactions across its mutation,
        // this save, and any rollback. Tree commits acquire the same gate in
        // WorkspaceTreeCommitService.
        var previousShellPreferences = _document.ShellPreferences;

        try
        {
            CaptureExpandedFolders();
            await _store.SaveAsync(_document);
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            _document.ShellPreferences = previousShellPreferences;
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> CommitImportedTreeAsync(
        WorkspaceDocument replacement)
    {
        try
        {
            await _treeCommit.CommitAsync(
                _document,
                replacement,
                CreateExpandedFolderPreferences(
                    replacement.Folders,
                    sourcePreferences: replacement.ShellPreferences));
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> AppendTreeAsync(
        IEnumerable<ConnectionFolder> folders,
        IEnumerable<ConnectionProfile> profiles)
    {
        var addedFolders = folders.ToArray();
        var addedProfiles = profiles.ToArray();
        try
        {
            await _treeCommit.AppendAsync(
                _document,
                addedFolders,
                addedProfiles,
                CreateExpandedFolderPreferences(
                    _document.Folders.Concat(addedFolders)));
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> RemoveTreeAsync(
        IEnumerable<Guid> folderIds,
        IEnumerable<Guid> profileIds,
        IEnumerable<Guid>? pendingCredentialDeletionProfileIds = null)
    {
        var removedFolderIds = folderIds.ToHashSet();
        var removedProfileIds = profileIds.ToArray();
        try
        {
            await _treeCommit.RemoveAsync(
                _document,
                removedFolderIds,
                removedProfileIds,
                CreateExpandedFolderPreferences(
                    _document.Folders.Where(
                        folder => !removedFolderIds.Contains(folder.Id))),
                pendingCredentialDeletionProfileIds);
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> UpdateSavedProfileAsync(
        Guid profileId,
        ConnectionProfile configuration)
    {
        try
        {
            await _treeCommit.UpdateProfileAsync(
                _document,
                profileId,
                configuration,
                CreateExpandedFolderPreferences(_document.Folders));
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private async Task<bool> UpdateSavedFolderAsync(
        Guid folderId,
        string name,
        FolderColorTag color)
    {
        try
        {
            await _treeCommit.UpdateFolderAsync(
                _document,
                folderId,
                name,
                color,
                CreateExpandedFolderPreferences(_document.Folders));
            StatusText.Text = "Saved";
            return true;
        }
        catch (Exception exception)
        {
            ShowWorkspaceSaveFailure(exception);
            return false;
        }
    }

    private void ShowWorkspaceSaveFailure(Exception exception)
    {
        AppMessageBox.Show(
            this,
            $"Could not save the workspace.\n\n{exception.Message}",
            "Save failed",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private string MakeUniqueProfileName(string candidate)
    {
        var existing = _document.Profiles.Select(profile => profile.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(candidate))
        {
            return candidate;
        }

        for (var index = 2; ; index++)
        {
            var value = $"{candidate} {index}";
            if (!existing.Contains(value))
            {
                return value;
            }
        }
    }

    private string MakeUniqueFolderName(string candidate, Guid? parentId)
    {
        var existing = _document.Folders
            .Where(folder => folder.ParentId == parentId)
            .Select(folder => folder.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(candidate))
        {
            return candidate;
        }

        for (var index = 2; ; index++)
        {
            var value = $"{candidate} {index}";
            if (!existing.Contains(value))
            {
                return value;
            }
        }
    }

    private string MakeUniquePersistentSessionTitle(string candidate)
    {
        return MakeUniquePersistentSessionTitle(candidate, null);
    }

    private string MakeUniquePersistentSessionTitle(
        string candidate,
        TerminalSessionViewModel? sessionToIgnore)
    {
        return _openSessionOperations.CreateUniqueTitle(
            candidate,
            Sessions
                .Where(session => !ReferenceEquals(session, sessionToIgnore))
                .SelectMany(session => new[]
                {
                    session.PreferredTitle,
                    session.Title,
                }));
    }

    private void QuickProtocol_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        QuickPort.Text = QuickProtocol.SelectedItem switch
        {
            ConnectionProtocolOption { Value: ConnectionProtocol.Ssh } => "22",
            ConnectionProtocolOption { Value: ConnectionProtocol.Telnet } => "23",
            ConnectionProtocolOption { Value: ConnectionProtocol.Rlogin } => "513",
            ConnectionProtocolOption { Value: ConnectionProtocol.Raw } => string.Empty,
            ConnectionProtocolOption { Value: ConnectionProtocol.Serial } => string.Empty,
            _ => QuickPort.Text
        };
    }

    private void QuickHost_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            QuickConnect_Click(sender, e);
            e.Handled = true;
        }
    }

    private void FocusQuickConnect_Click(object sender, RoutedEventArgs e)
    {
        OpenQuickConnect();
    }

    private void FocusServerTree_Click(object sender, RoutedEventArgs e)
    {
        if (!_serverTreeVisible)
        {
            SetServerTreeVisible(true);
        }

        _serverToolPane.FocusPane();
        ServerTree.Focus();
    }

    private void ToggleServerTree_Click(object sender, RoutedEventArgs e)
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

    private void RebuildToolbarActions()
    {
        ToolbarActionsPanel.Children.Clear();
        _toolbarCommandButtons.Clear();
        var commands = BuildCommandPaletteCommands()
            .ToDictionary(
                command => command.Descriptor.Id,
                StringComparer.Ordinal);

        foreach (var commandId in
                 _document.ShellPreferences.ToolbarCommandIds)
        {
            commands.TryGetValue(commandId, out var command);
            var descriptor = command?.Descriptor;
            var button = new Button
            {
                Margin = new Thickness(0, 0, 4, 0),
                Content = CreateToolbarCommandContent(
                    commandId,
                    descriptor is not null),
                Tag = commandId,
            };
            if (commandId != ShellCommandIds.ServerConnect)
            {
                button.SetResourceReference(StyleProperty, "IconButtonStyle");
            }

            AutomationProperties.SetAutomationId(
                button,
                ToolbarAutomationId(commandId));
            AutomationProperties.SetName(
                button,
                descriptor?.DisplayName ??
                    $"Unavailable toolbar command {commandId}");
            if (command is not null)
            {
                button.Click += (_, _) => ExecuteToolbarCommand(commandId);
            }

            ToolbarActionsPanel.Children.Add(button);
            _toolbarCommandButtons.Add(commandId, button);
        }

        RefreshToolbarCommandAvailability();
    }

    private void RefreshToolbarCommandAvailability()
    {
        if (_toolbarCommandButtons.Count == 0)
        {
            return;
        }

        var commands = BuildCommandPaletteCommands()
            .ToDictionary(
                command => command.Descriptor.Id,
                StringComparer.Ordinal);
        foreach (var (commandId, button) in _toolbarCommandButtons)
        {
            if (!commands.TryGetValue(commandId, out var command))
            {
                const string unavailable =
                    "This saved command is not installed. " +
                    "Open Toolbar actions to remove it.";
                button.IsEnabled = false;
                button.ToolTip = unavailable;
                AutomationProperties.SetHelpText(button, unavailable);
                continue;
            }

            var descriptor = command.Descriptor;
            button.IsEnabled = descriptor.IsAvailable;
            var helpText = descriptor.IsAvailable ||
                string.IsNullOrWhiteSpace(descriptor.UnavailableReason)
                ? descriptor.Description
                : $"{descriptor.Description} " +
                  descriptor.UnavailableReason;
            button.ToolTip = string.IsNullOrWhiteSpace(
                descriptor.Shortcut)
                ? descriptor.DisplayName
                : $"{descriptor.DisplayName} ({descriptor.Shortcut})";
            AutomationProperties.SetHelpText(button, helpText);
        }
    }

    private void ExecuteToolbarCommand(string commandId)
    {
        var command = BuildCommandPaletteCommands()
            .FirstOrDefault(candidate =>
                candidate.Descriptor.Id == commandId);
        if (command?.Descriptor.IsAvailable == true)
        {
            command.Execute();
        }
    }

    private static object CreateToolbarCommandContent(
        string commandId,
        bool isKnown)
    {
        var glyph = new TextBlock
        {
            Text = isKnown ? ToolbarCommandGlyph(commandId) : "?",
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

    private static string ToolbarCommandGlyph(string commandId)
    {
        return commandId switch
        {
            ShellCommandIds.ServerAdd => "\uE710",
            ShellCommandIds.ServerFolderAdd => "\uE8B7",
            ShellCommandIds.ServerEdit => "\uE70F",
            ShellCommandIds.ServerConnect => "\uE768",
            ShellCommandIds.ServerConnectChecked => "\uE8B5",
            ShellCommandIds.ServerQuickConnectFocus => "\uE721",
            ShellCommandIds.ServerMove => "\uE8DE",
            ShellCommandIds.ServerDelete => "\uE74D",
            ShellCommandIds.SessionAttach => "\uE8A7",
            ShellCommandIds.SessionNext => "\uE72A",
            ShellCommandIds.SessionPrevious => "\uE72B",
            ShellCommandIds.SessionFocusTerminal => "\uE8A7",
            ShellCommandIds.SessionDuplicate => "\uE8C8",
            ShellCommandIds.SessionRename => "\uE70F",
            ShellCommandIds.SessionReconnect => "\uE72C",
            ShellCommandIds.SessionNativeMenu => "\uE700",
            ShellCommandIds.SessionTerminalSettings => "\uE713",
            ShellCommandIds.SessionDetach => "\uE8A7",
            ShellCommandIds.SessionSendScript => "\uE756",
            ShellCommandIds.SessionClose => "\uE8BB",
            ShellCommandIds.ToolsPuttyConfiguration => "\uE713",
            ShellCommandIds.ToolsHotkeys => "\uE765",
            ShellCommandIds.ToolsAppearance => "\uE790",
            ShellCommandIds.ToolsToolbarActions => "\uE80F",
            ShellCommandIds.ToolsSettings => "\uE713",
            ShellCommandIds.ViewToggleSidebar => "\uE8A7",
            ShellCommandIds.ViewLayoutTabbed => "\uE7C4",
            ShellCommandIds.ViewLayoutGrid => "\uE80A",
            ShellCommandIds.ViewLayoutColumns => "\uE8A9",
            ShellCommandIds.ViewLayoutRows => "\uE8A9",
            ShellCommandIds.ViewLayoutDocked => "\uE8A9",
            ShellCommandIds.ViewLayoutResetDocked => "\uE777",
            ShellCommandIds.HelpAbout => "\uE897",
            ShellCommandIds.ViewToggleSendBar => "\uE724",
            _ => "\uE10C",
        };
    }

    private static string ToolbarAutomationId(string commandId)
    {
        return commandId switch
        {
            ShellCommandIds.ServerConnect => "ConnectSelectedButton",
            ShellCommandIds.ServerAdd => "AddServerButton",
            ShellCommandIds.ServerEdit => "EditTreeItemButton",
            ShellCommandIds.ServerDelete => "DeleteTreeItemButton",
            ShellCommandIds.SessionSendScript => "SendScriptAccessButton",
            ShellCommandIds.SessionAttach => "AttachPuttyWindowAccessButton",
            _ => $"ToolbarCommandButton.{commandId}",
        };
    }

    private void ApplyWindowPlacement()
    {
        Width = Math.Clamp(_document.Settings.WindowWidth, MinWidth, 10_000);
        Height = Math.Clamp(_document.Settings.WindowHeight, MinHeight, 10_000);
        _lastNonMinimizedState = _document.Settings.IsWindowMaximized
            ? WindowState.Maximized
            : WindowState.Normal;

        if (_document.Settings.WindowLeft is not double left ||
            _document.Settings.WindowTop is not double top)
        {
            return;
        }

        var proposed = new Rect(left, top, Width, Height);
        var virtualScreen = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        proposed.Intersect(virtualScreen);
        if (proposed.Width < 80 || proposed.Height < 80)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = left;
        Top = top;
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        var savedPlacement =
            _document.ShellPreferences.WindowPlacement;
        if (savedPlacement is not null &&
            !NativeWindowPlacementManager.TryApply(
                this,
                savedPlacement))
        {
            ApplyWindowPlacement();
        }
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized)
        {
            _lastNonMinimizedState = WindowState;
        }
    }

    private void CaptureWindowPlacement()
    {
        CaptureTerminalPaneWeights();
        CaptureExpandedFolders();
        var isMaximized =
            _lastNonMinimizedState == WindowState.Maximized;
        var nativePlacement = NativeWindowPlacementManager.Capture(
            this,
            isMaximized);
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;
        if (double.IsFinite(bounds.Left) &&
            double.IsFinite(bounds.Top) &&
            double.IsFinite(bounds.Width) &&
            double.IsFinite(bounds.Height) &&
            bounds.Width >= MinWidth &&
            bounds.Height >= MinHeight)
        {
            _document.Settings.WindowLeft = bounds.Left;
            _document.Settings.WindowTop = bounds.Top;
            _document.Settings.WindowWidth = bounds.Width;
            _document.Settings.WindowHeight = bounds.Height;
        }

        var sidebarColumn =
            _document.ShellPreferences.SidebarPlacement == SidebarPlacement.Right
                ? TerminalColumn
                : ServerColumn;
        if (_serverTreeVisible &&
            sidebarColumn.ActualWidth >=
                ShellPreferencesNormalizer.MinimumSidebarWidth)
        {
            _lastServerTreeWidth = sidebarColumn.ActualWidth;
        }

        _document.Settings.ServerTreeWidth = _lastServerTreeWidth;
        _document.Settings.ShowServerTree = _serverTreeVisible;
        _document.Settings.IsWindowMaximized = isMaximized;
        _document.ShellPreferences = ShellPreferencesNormalizer.Normalize(
            _document.ShellPreferences with
            {
                ShowSidebar = _serverTreeVisible,
                SidebarWidth = _lastServerTreeWidth,
                WindowPlacement =
                    nativePlacement ??
                    _document.ShellPreferences.WindowPlacement,
            });
    }

    private void CaptureExpandedFolders()
    {
        _document.ShellPreferences = CreateExpandedFolderPreferences(
            _document.Folders);
    }

    private ShellPreferences CreateExpandedFolderPreferences(
        IEnumerable<ConnectionFolder> folders,
        IReadOnlySet<Guid>? additionallyExpandedFolderIds = null,
        ShellPreferences? sourcePreferences = null)
    {
        return ShellPreferencesNormalizer.Normalize(
            (sourcePreferences ?? _document.ShellPreferences) with
            {
                ExpandedFolderIds = folders
                    .Where(folder =>
                        folder.IsExpanded ||
                        (additionallyExpandedFolderIds?.Contains(folder.Id)
                         ?? false))
                    .Select(folder => folder.Id)
                    .ToArray(),
            });
    }

    private void CaptureOpenProfileIds()
    {
        var selectedSessionId = (
            SessionStrip.SelectedItem as TerminalSessionViewModel)
            ?.Id;
        CaptureOpenProfileIds(Sessions, selectedSessionId);
    }

    private void CaptureOpenProfileIds(
        IEnumerable<TerminalSessionViewModel> sessions,
        Guid? selectedSessionId)
    {
        var snapshot = new OpenSessionPersistencePolicy().Capture(
            _document.Settings.RestoreOpenSessions,
            _document.Profiles.Select(profile => profile.Id),
            sessions.Select(session =>
                new OpenSessionPersistenceCandidate(
                    session.Id,
                    session.Profile.Id,
                    session.PreferredTitle,
                    session.CanRelaunch,
                    session.IncludeInBroadcast)),
            selectedSessionId);
        _document.OpenSessions = snapshot.Sessions.ToList();
        _document.OpenProfileIds = _document.OpenSessions
            .Select(session => session.ProfileId)
            .ToList();
        _document.ActiveSessionId = snapshot.ActiveSessionId;
        _document.DockLayout = _dockOperations.Normalize(
            _document.DockLayout,
            snapshot.Sessions.Select(session => session.Id).ToArray());
    }

    private async Task<PersistedOpenSessionState?>
        PersistSessionRemovalAsync(TerminalSessionViewModel session)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        var selectedIndex = Sessions.IndexOf(session);
        if (selectedIndex < 0)
        {
            return null;
        }

        var remainingSessions = Sessions
            .Where(candidate => !ReferenceEquals(candidate, session))
            .ToArray();
        var selectedSession =
            SessionStrip.SelectedItem as TerminalSessionViewModel;
        Guid? selectedSessionId;
        if (ReferenceEquals(selectedSession, session))
        {
            selectedSessionId = remainingSessions.Length == 0
                ? null
                : remainingSessions[Math.Min(
                    Math.Max(0, selectedIndex - 1),
                    remainingSessions.Length - 1)].Id;
        }
        else
        {
            selectedSessionId = remainingSessions
                .FirstOrDefault(candidate =>
                    ReferenceEquals(candidate, selectedSession))
                ?.Id;
        }

        var previous = new PersistedOpenSessionState(
            _document.OpenProfileIds,
            _document.OpenSessions,
            _document.ActiveSessionId,
            _document.DockLayout);
        CaptureOpenProfileIds(remainingSessions, selectedSessionId);
        if (await SaveWorkspaceAsync())
        {
            return previous;
        }

        ApplyPersistedOpenSessionState(previous);
        return null;
    }

    private async Task<string?> RestoreSessionPersistenceAsync(
        PersistedOpenSessionState previous)
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        ApplyPersistedOpenSessionState(previous);
        try
        {
            await _store.SaveAsync(_document);
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }

    private void ApplyPersistedOpenSessionState(
        PersistedOpenSessionState state)
    {
        _document.OpenProfileIds = state.OpenProfileIds;
        _document.OpenSessions = state.OpenSessions;
        _document.ActiveSessionId = state.ActiveSessionId;
        _document.DockLayout = state.DockLayout;
    }

    private static string FormatPersistenceRollbackFailure(string? failure)
    {
        return failure is null
            ? string.Empty
            : $"\n\nThe saved open-session state could not be restored: " +
                failure;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ServerTree.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.A)
        {
            SetTreeHighlights(VisibleTreeNodes(TreeRoots).Select(TreeItemId).ToArray());
            e.Handled = true;
        }
        else if (ServerTree.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Space && _selectedTreeItem is { } highlighted)
        {
            HighlightTreeItem(highlighted, control: true, shift: false);
            e.Handled = true;
        }
        else if (ServerTree.IsKeyboardFocusWithin && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Enter)
        {
            Connect_Click(sender, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
            && e.Key == Key.OemComma)
        {
            ShellSettings_Click(sender, e);
            e.Handled = true;
        }
        else if (ServerTree.IsKeyboardFocusWithin &&
            Keyboard.Modifiers == ModifierKeys.Control &&
            e.Key == Key.C)
        {
            CopyTreeItem_Click(sender, e);
            e.Handled = true;
        }
        else if (ServerTree.IsKeyboardFocusWithin &&
                 Keyboard.Modifiers == ModifierKeys.Control &&
                 e.Key == Key.V)
        {
            PasteTreeItem_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && ServerTree.IsKeyboardFocusWithin)
        {
            Delete_Click(sender, e);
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

    private void ExecuteHotkey(HotkeyAction action)
    {
        if (_closing)
        {
            return;
        }

        var eventArgs = new RoutedEventArgs();
        switch (action)
        {
            case HotkeyAction.CommandPalette:
                CommandPalette_Click(this, eventArgs);
                break;
            case HotkeyAction.NextSession:
                NextSession_Click(this, eventArgs);
                break;
            case HotkeyAction.PreviousSession:
                PreviousSession_Click(this, eventArgs);
                break;
            case HotkeyAction.FocusQuickConnect:
                FocusQuickConnect_Click(this, eventArgs);
                break;
            case HotkeyAction.FocusServerTree:
                FocusServerTree_Click(this, eventArgs);
                break;
            case HotkeyAction.FocusTerminal:
                ToggleTerminalFocus();
                break;
            case HotkeyAction.CloseSession:
                CloseSession_Click(this, eventArgs);
                break;
            case HotkeyAction.ReconnectSession:
                Reconnect_Click(this, eventArgs);
                break;
            case HotkeyAction.ToggleServerTree:
                ToggleServerTree_Click(this, eventArgs);
                break;
            case HotkeyAction.SendScript:
                SendScript_Click(this, eventArgs);
                break;
            case HotkeyAction.DuplicateSession:
                DuplicateSession_Click(this, eventArgs);
                break;
            case HotkeyAction.ConnectChecked:
                ConnectChecked_Click(this, eventArgs);
                break;
            case HotkeyAction.NewServer: AddServer_Click(this, eventArgs); break;
            case HotkeyAction.NewFolder: AddFolder_Click(this, eventArgs); break;
            case HotkeyAction.ServerProperties: Edit_Click(this, eventArgs); break;
            case HotkeyAction.DuplicateServer: Duplicate_Click(this, eventArgs); break;
            case HotkeyAction.RenameSession: RenameSession_Click(this, eventArgs); break;
            case HotkeyAction.AttachWindows: AttachPuttyWindow_Click(this, eventArgs); break;
            case HotkeyAction.DetachSession: Detach_Click(this, eventArgs); break;
            case HotkeyAction.TerminalSettings: TerminalSettings_Click(this, eventArgs); break;
            case HotkeyAction.TerminalMenu:
                if (SessionStrip.SelectedItem is TerminalSessionViewModel selected && IsTerminalFocused())
                {
                    var point = selected.Host.View.PointToScreen(new Point(24, 24));
                    ShowPuttySystemMenu(selected, new NativeMenuAnchor((int)point.X, (int)point.Y));
                }
                break;
            case HotkeyAction.FindSession: OpenSessions_Click(this, eventArgs); break;
            case HotkeyAction.FocusQuickSend:
                FocusQuickSend();
                break;
            case HotkeyAction.ToggleToolbar: ToggleToolbar_Click(this, eventArgs); break;
            case HotkeyAction.StartPage: StartPage_Click(this, eventArgs); break;
            case HotkeyAction.Settings: Settings_Click(this, eventArgs); break;
            case HotkeyAction.Help: GettingStarted_Click(this, eventArgs); break;
            case HotkeyAction.ConnectSelected: Connect_Click(this, eventArgs); break;
            case HotkeyAction.DeleteServers: Delete_Click(this, eventArgs); break;
            case HotkeyAction.ImportTree: ImportTree_Click(this, eventArgs); break;
            case HotkeyAction.ExportTree: ExportTree_Click(this, eventArgs); break;
            case HotkeyAction.UpdateCheckedServers: SetCheckedCredentials_Click(this, eventArgs); break;
            case HotkeyAction.ToggleSessionsPane: ToggleSessionsPane_Click(this, eventArgs); break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action), action, null);
        }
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

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_shutdownCommitted)
        {
            return;
        }

        e.Cancel = true;
        if (_closing)
        {
            return;
        }

        _closing = true;
        if (!await TryShutdownAsync())
        {
            _closing = false;
            return;
        }

        _shutdownCommitted = true;
        // A store may finish synchronously. Let this Closing event unwind
        // before raising the final, committed close.
        _ = Dispatcher.BeginInvoke(Close);
    }

    private async Task<bool> TryShutdownAsync()
    {
        ApplicationQuitPlan quitPlan;
        try
        {
            var candidates = Sessions
                .Select(session => new QuitSessionCandidate(
                    session.Id,
                    session.LifecycleSnapshot))
                .ToArray();
            quitPlan = new ApplicationQuitPlanner().CreatePlan(
                _document.ShellPreferences,
                candidates);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or
                ArgumentException)
        {
            AppMessageBox.Show(
                this,
                $"NMT PuTTY could not create a safe shutdown plan.\n\n" +
                exception.Message,
                "Exit NMT PuTTY",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        if (quitPlan.RequiresConfirmation)
        {
            var ownedCount = Sessions.Count(
                session => session.Host.OwnsProcess);
            var externalCount = Sessions.Count(
                session => !session.Host.OwnsProcess);
            var pendingCount = quitPlan.Decisions.Count(
                decision =>
                    decision.Action ==
                    QuitSessionAction.CancelPendingOperation);
            var description =
                $"Close NMT PuTTY with {Sessions.Count} session tab(s) open?";
            if (ownedCount > 0)
            {
                description +=
                    $"\n\n{ownedCount} owned terminal process(es) will be ended.";
            }

            if (externalCount > 0)
            {
                description +=
                    $"\n\n{externalCount} externally attached terminal window(s) will be detached and left running.";
            }

            if (pendingCount > 0)
            {
                description +=
                    $"\n\n{pendingCount} pending terminal operation(s) will be cancelled.";
            }

            if (AppMessageBox.Show(
                    this,
                    description,
                    "Exit NMT PuTTY",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question) != MessageBoxResult.Yes)
            {
                return false;
            }
        }

        using (var transaction = await _workspaceTransactions.EnterAsync())
        {
            CaptureWindowPlacement();
            CaptureOpenProfileIds();
            try
            {
                await _store.SaveAsync(_document);
            }
            catch (Exception exception)
            {
                if (AppMessageBox.Show(
                        this,
                        $"The workspace could not be saved:\n\n{exception.Message}\n\nExit anyway?",
                        "Save failed",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    return false;
                }
            }
        }

        var sessionsById = Sessions.ToDictionary(session => session.Id);
        _quickSendCancellation?.Cancel();
        CancelAllPostConnectAutomation();
        var cleanedSessions = new List<TerminalSessionViewModel>();
        var cleanupFailures = new List<string>();
        foreach (var decision in quitPlan.Decisions)
        {
            if (sessionsById.TryGetValue(
                    decision.SessionId,
                    out var session))
            {
                session.Coordinator.CancelCurrentOperation();
            }
        }

        foreach (var decision in quitPlan.Decisions)
        {
            if (!sessionsById.TryGetValue(
                    decision.SessionId,
                    out var session))
            {
                continue;
            }

            try
            {
                await session.Coordinator.DisposeAsync();
                if (session.Host.IsAttached && !session.Host.OwnsProcess)
                {
                    throw new InvalidOperationException(
                        "The external terminal remained attached after " +
                        "lifecycle cleanup.");
                }

                cleanedSessions.Add(session);
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(
                    $"{session.Title}: {exception.Message}");
            }
        }

        foreach (var session in cleanedSessions)
        {
            ForgetPostConnectAutomation(session.Id);
            try
            {
                session.DisposeHost(
                    host => RemoveElementFromParent(host.View));
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(
                    $"{session.Title}: the terminal host could not be " +
                    $"released ({exception.Message})");
            }

            Sessions.Remove(session);
        }

        if (cleanedSessions.Count > 0)
        {
            if (Sessions.Count > 0 && SessionStrip.SelectedItem is null)
            {
                SessionStrip.SelectedIndex = 0;
            }

            UpdateSessionVisibility();
        }

        if (cleanupFailures.Count > 0)
        {
            var persistenceFailure =
                await PersistRemainingOpenSessionsAfterInterruptedShutdownAsync();
            var details = string.Join("\n", cleanupFailures.Select(
                failure => $"• {failure}"));
            if (persistenceFailure is not null)
            {
                details +=
                    $"\n\nThe remaining-session list could not be saved: " +
                    persistenceFailure;
            }

            AppMessageBox.Show(
                this,
                "NMT PuTTY could not safely finish shutting down every " +
                $"session. Sessions that did close were removed.\n\n{details}",
                "Exit NMT PuTTY",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        if (PuttyCloseWarningSuppression.RetryPendingCleanup() > 0 &&
            AppMessageBox.Show(
                this,
                "A temporary PuTTY launch session could not be removed. " +
                "Your saved PuTTY sessions were not changed.\n\n" +
                "Exit anyway?",
                "Temporary PuTTY session not removed",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning) != MessageBoxResult.Yes)
        {
            _ = await PersistRemainingOpenSessionsAfterInterruptedShutdownAsync();
            return false;
        }

        _hotkeyService?.Dispose();
        _hotkeyService = null;
        return true;
    }

    private async Task<string?>
        PersistRemainingOpenSessionsAfterInterruptedShutdownAsync()
    {
        using var transaction = await _workspaceTransactions.EnterAsync();
        CaptureOpenProfileIds();
        try
        {
            await _store.SaveAsync(_document);
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }

    private void About_Click(object sender, RoutedEventArgs e)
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

    private void Exit_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private sealed record PreparedTerminalHost(
        ILifecycleTerminalHost Host,
        TerminalLifecycleCoordinator Coordinator);

    private sealed record PersistedOpenSessionState(
        List<Guid> OpenProfileIds,
        List<OpenSessionState> OpenSessions,
        Guid? ActiveSessionId,
        TerminalDockLayoutNode? DockLayout);

    private sealed record PostConnectAutomationRun(
        long LifecycleGeneration,
        long AutomationGeneration,
        CancellationTokenSource Cancellation);
}
