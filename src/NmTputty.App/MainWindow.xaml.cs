using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Security;
using NmTputty.Core.Services;
using NmTputty.Core.Sources;

namespace NmTputty.App;

// The shell window. Its DataContext is a ShellViewModel that owns the shell
// command registry (MainWindow.CommandDefinitions.cs) and the per-area view
// models (ViewModels/). Code that drives native terminal hosting, docking
// visuals, focus interop and dialogs stays in this window, split by area into
// MainWindow.<Area>.cs partial files. This file holds the shared state,
// construction and startup.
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
    private readonly HashSet<Guid> _sessionsBeingRemoved = [];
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
    private IInputElement? _lastApplicationFocus;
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
    private FrameworkElement? _dockedLayoutRoot;
    private Point _sessionDragStart;
    private bool _shutdownCommitted;
    private bool _restoringOpenSessions;
    private bool _serverTreeVisible = true;
    private bool _connectingBatch;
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
        Shell = new ShellViewModel(
            _document,
            profile => OpenSessionAsync(profile),
            Dispatcher);
        RegisterShellCommands(Shell.Commands);
        Shell.QuickConnect.Completed += QuickConnect_Completed;
        // The shell is the DataContext before the markup loads so command
        // and availability bindings attach as each element is created.
        DataContext = Shell;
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
            Shell.IsStartPageRequested = false;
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
        InitializeQuickSendKeys();
        InitializeBroadcastMode();
        BuildImportMenu();
        AttachContextMenuToShell(ServerTree.ContextMenu);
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

    /// <summary>
    /// Context menus sit outside the logical tree, so markup bindings inside
    /// them are deferred until the menu first opens. Give the menu the shell
    /// and re-apply its command and availability bindings so its items are
    /// accurate before then.
    /// </summary>
    private void AttachContextMenuToShell(ContextMenu menu)
    {
        menu.DataContext = Shell;
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            foreach (var property in new[] { MenuItem.CommandProperty, IsEnabledProperty })
            {
                if (BindingOperations.GetBinding(item, property) is { } binding)
                {
                    BindingOperations.SetBinding(item, property, binding);
                }
            }
        }
    }

    /// <summary>The window's DataContext: the command registry and area view models.</summary>
    internal ShellViewModel Shell { get; }

    public ObservableCollection<TreeItemViewModel> TreeRoots => Shell.TreeRoots;

    public ObservableCollection<TerminalSessionViewModel> Sessions => Shell.Sessions;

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
