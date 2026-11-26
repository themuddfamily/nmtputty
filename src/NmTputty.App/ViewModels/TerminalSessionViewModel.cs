using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.Core.Automation;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.ViewModels;

public sealed class TerminalSessionViewModel : ObservableObject
{
    private readonly object _automationGate = new();
    private ITerminalHost _host;
    private TerminalLifecycleCoordinator _coordinator;
    private string _title;
    private string _preferredTitle;
    private string _terminalWindowTitle = string.Empty;
    private string _status = "Starting";
    private bool _includeInBroadcast = true;
    private bool _isBroadcastTarget;
    private FolderColorTag _colorTag;
    private long _operationGeneration = 1;
    private long _lastLifecycleOperationGeneration;

    public TerminalSessionViewModel(
        ConnectionProfile profile,
        string title,
        ITerminalHost host,
        TerminalLifecycleCoordinator coordinator,
        bool canRelaunch = true,
        Guid? sessionId = null,
        bool includeInBroadcast = true)
    {
        Profile = profile;
        _title = title;
        _preferredTitle = title;
        _host = host;
        _coordinator = coordinator ??
            throw new ArgumentNullException(nameof(coordinator));
        _lastLifecycleOperationGeneration =
            _coordinator.Snapshot.OperationGeneration;
        _includeInBroadcast = includeInBroadcast;
        CanRelaunch = canRelaunch;
        Id = sessionId is Guid id && id != Guid.Empty ? id : Guid.NewGuid();
        _coordinator.Machine.Changed += Coordinator_Changed;
    }

    public Guid Id { get; }

    public ConnectionProfile Profile { get; }

    public bool CanRelaunch { get; }

    public TerminalLifecycleCoordinator Coordinator
    {
        get
        {
            lock (_automationGate)
            {
                return _coordinator;
            }
        }
    }

    public TerminalLifecycleSnapshot LifecycleSnapshot =>
        Coordinator.Snapshot;

    public TerminalVisualTone TabTone =>
        TerminalPresentationResolver.Resolve(LifecycleSnapshot).Tone;

    public TerminalVisualState TabVisualState =>
        TerminalPresentationResolver.Resolve(LifecycleSnapshot).State;

    public string TabVisualStateLabel =>
        TabVisualState switch
        {
            TerminalVisualState.Idle => "Idle terminal session",
            TerminalVisualState.Connecting => "Connecting terminal session",
            TerminalVisualState.Active => "Active terminal session",
            TerminalVisualState.Reconnecting => "Reconnecting terminal session",
            TerminalVisualState.Detached => "Detached terminal session",
            TerminalVisualState.Inactive => "Inactive terminal session",
            TerminalVisualState.Error => "Failed terminal session",
            TerminalVisualState.Closing => "Closing terminal session",
            TerminalVisualState.Closed => "Closed terminal session",
            _ => "Terminal session",
        };

    public string TabAutomationHelpText =>
        string.IsNullOrWhiteSpace(TerminalWindowTitle)
            ? $"{TabVisualStateLabel}. {Status}"
            : $"{TabVisualStateLabel}. {Status}. " +
              $"Terminal window title: {TerminalWindowTitle}";

    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    internal string PreferredTitle => _preferredTitle;

    public string TerminalWindowTitle
    {
        get => _terminalWindowTitle;
        private set
        {
            if (SetProperty(ref _terminalWindowTitle, value))
            {
                OnPropertyChanged(nameof(TabAutomationHelpText));
            }
        }
    }

    public ITerminalHost Host
    {
        get
        {
            lock (_automationGate)
            {
                return _host;
            }
        }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            lock (_automationGate)
            {
                SetHost(value);
            }
        }
    }

    public long OperationGeneration
    {
        get
        {
            lock (_automationGate)
            {
                return _operationGeneration;
            }
        }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(TabAutomationHelpText));
            }
        }
    }

    public bool IncludeInBroadcast
    {
        get => _includeInBroadcast;
        set => SetProperty(ref _includeInBroadcast, value);
    }

    /// <summary>
    /// True while a Quick Send broadcast would reach this session; drives
    /// the tab and terminal-pane broadcast indicators.
    /// </summary>
    public bool IsBroadcastTarget
    {
        get => _isBroadcastTarget;
        set => SetProperty(ref _isBroadcastTarget, value);
    }

    /// <summary>Segoe Fluent/MDL2 glyph for the session's protocol.</summary>
    public string ProtocolGlyph => ConnectionProtocolGlyphs.For(Profile.Protocol);

    /// <summary>Protocol and terminal backend, for example "SSH · PuTTY".</summary>
    public string ConnectionDescription =>
        $"{ConnectionProtocolOption.For(Profile.Protocol).DisplayName} · " +
        (BuiltInTerminalBackends.Select(Profile).Backend?.DisplayName ?? "Terminal");

    /// <summary>
    /// The colour tag inherited from the saved server's folder, or
    /// <see cref="FolderColorTag.None"/> for unfiled and temporary sessions.
    /// </summary>
    public FolderColorTag ColorTag
    {
        get => _colorTag;
        set
        {
            if (SetProperty(ref _colorTag, FolderColorTags.Normalize(value)))
            {
                OnPropertyChanged(nameof(ColorTagLabel));
            }
        }
    }

    /// <summary>Accessible name of the tab's colour stripe.</summary>
    public string ColorTagLabel => _colorTag == FolderColorTag.None
        ? string.Empty
        : $"{_colorTag} folder tag";

    internal TerminalAutomationDeliveryStatus SendAutomationText(
        long expectedGeneration,
        ReadOnlySpan<char> text,
        CancellationToken cancellationToken)
    {
        lock (_automationGate)
        {
            var availability = ValidateAutomationTarget(expectedGeneration);
            if (availability != TerminalAutomationDeliveryStatus.Delivered)
            {
                return availability;
            }

            _host.SendText(text, cancellationToken);
            return TerminalAutomationDeliveryStatus.Delivered;
        }
    }

    internal void SetPreferredTitle(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (!string.Equals(_preferredTitle, title, StringComparison.Ordinal))
        {
            _preferredTitle = title;
            OnPropertyChanged(nameof(PreferredTitle));
        }

        Title = title;
    }

    internal void SetTerminalWindowTitle(string title)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        TerminalWindowTitle = title;
    }

    internal void RestorePreferredTitle()
    {
        Title = _preferredTitle;
    }

    internal TerminalAutomationDeliveryStatus SendAutomationKey(
        long expectedGeneration,
        TerminalAutomationKey key,
        CancellationToken cancellationToken)
    {
        lock (_automationGate)
        {
            var availability = ValidateAutomationTarget(expectedGeneration);
            if (availability != TerminalAutomationDeliveryStatus.Delivered)
            {
                return availability;
            }

            _host.SendKey(key, cancellationToken);
            return TerminalAutomationDeliveryStatus.Delivered;
        }
    }

    internal void ReplaceHost(
        ITerminalHost replacement,
        TerminalLifecycleCoordinator coordinator,
        Action<ITerminalHost> releaseView)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        ArgumentNullException.ThrowIfNull(coordinator);
        ArgumentNullException.ThrowIfNull(releaseView);
        lock (_automationGate)
        {
            var previous = _host;
            releaseView(previous);
            previous.Dispose();
            SetHost(replacement);
            SetCoordinator(coordinator);
        }
    }

    internal void DisposeHost(Action<ITerminalHost> releaseView)
    {
        ArgumentNullException.ThrowIfNull(releaseView);
        lock (_automationGate)
        {
            releaseView(_host);
            _host.Dispose();
        }
    }

    private TerminalAutomationDeliveryStatus ValidateAutomationTarget(
        long expectedGeneration)
    {
        if (_operationGeneration != expectedGeneration)
        {
            return TerminalAutomationDeliveryStatus.GenerationMismatch;
        }

        return _coordinator.Snapshot.Phase == TerminalLifecyclePhase.Running &&
               _host.IsAttached
            ? TerminalAutomationDeliveryStatus.Delivered
            : TerminalAutomationDeliveryStatus.TargetUnavailable;
    }

    private void SetHost(ITerminalHost value)
    {
        if (SetProperty(ref _host, value))
        {
            AdvanceAutomationGeneration();
            OnPropertyChanged(nameof(OperationGeneration));
        }
    }

    private void SetCoordinator(TerminalLifecycleCoordinator coordinator)
    {
        if (ReferenceEquals(_coordinator, coordinator))
        {
            return;
        }

        _coordinator.Machine.Changed -= Coordinator_Changed;
        _coordinator = coordinator;
        _lastLifecycleOperationGeneration =
            _coordinator.Snapshot.OperationGeneration;
        _coordinator.Machine.Changed += Coordinator_Changed;
        OnPropertyChanged(nameof(LifecycleSnapshot));
        OnPropertyChanged(nameof(TabTone));
        OnPropertyChanged(nameof(TabVisualState));
        OnPropertyChanged(nameof(TabVisualStateLabel));
        OnPropertyChanged(nameof(TabAutomationHelpText));
    }

    private void Coordinator_Changed(TerminalLifecycleSnapshot snapshot)
    {
        var generationChanged = false;
        lock (_automationGate)
        {
            if (_lastLifecycleOperationGeneration !=
                snapshot.OperationGeneration)
            {
                _lastLifecycleOperationGeneration =
                    snapshot.OperationGeneration;
                AdvanceAutomationGeneration();
                generationChanged = true;
            }
        }

        var dispatcher = Host.View.Dispatcher;
        if (dispatcher.HasShutdownStarted ||
            dispatcher.HasShutdownFinished)
        {
            return;
        }

        void Notify()
        {
            if (generationChanged)
            {
                OnPropertyChanged(nameof(OperationGeneration));
            }

            OnPropertyChanged(nameof(LifecycleSnapshot));
            OnPropertyChanged(nameof(TabTone));
            OnPropertyChanged(nameof(TabVisualState));
            OnPropertyChanged(nameof(TabVisualStateLabel));
            OnPropertyChanged(nameof(TabAutomationHelpText));
        }

        if (dispatcher.CheckAccess())
        {
            Notify();
        }
        else
        {
            BackgroundTaskObserver.Dispatch(
                dispatcher,
                Notify,
                "Updating terminal presentation");
        }
    }

    private void AdvanceAutomationGeneration()
    {
        _operationGeneration = _operationGeneration == long.MaxValue
            ? 1
            : _operationGeneration + 1;
    }
}
