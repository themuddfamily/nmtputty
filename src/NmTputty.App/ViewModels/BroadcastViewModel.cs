using NmTputty.Core.Automation;

namespace NmTputty.App.ViewModels;

/// <summary>
/// Send-bar state: who Quick Send addresses (the selected session, every
/// session, or chosen sessions), the broadcast banner text, and whether a
/// Quick Send run is in progress and can be cancelled. Delivery and the
/// warning outlines around terminal panes stay in the window.
/// </summary>
public sealed class BroadcastViewModel : ObservableObject
{
    private readonly SessionStripViewModel _sessions;
    private QuickSendTargetMode _targetMode = QuickSendTargetMode.Selected;
    private CancellationTokenSource? _sendCancellation;

    public BroadcastViewModel(SessionStripViewModel sessions)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        CancelSendCommand = new RelayCommand(CancelSend, () => IsSending);
    }

    public QuickSendTargetMode TargetMode
    {
        get => _targetMode;
        set
        {
            if (SetProperty(ref _targetMode, Enum.IsDefined(value) ? value : QuickSendTargetMode.Selected))
            {
                OnPropertyChanged(nameof(IsBroadcasting));
                OnPropertyChanged(nameof(IsChoosingTargets));
            }
        }
    }

    /// <summary>Whether Quick Send addresses more than the selected session.</summary>
    public bool IsBroadcasting => QuickSendTargeting.IsBroadcast(_targetMode);

    /// <summary>Whether the target list is chosen explicitly.</summary>
    public bool IsChoosingTargets => _targetMode == QuickSendTargetMode.Chosen;

    /// <summary>Whether a Quick Send run is in progress.</summary>
    public bool IsSending => _sendCancellation is not null;

    /// <summary>Whether a new Quick Send may start.</summary>
    public bool CanSend => !IsSending;

    public RelayCommand CancelSendCommand { get; }

    /// <summary>Sessions a Quick Send would address right now, in tab order.</summary>
    public IReadOnlyList<TerminalSessionViewModel> ResolveCandidates(
        TerminalSessionViewModel? selected) =>
        QuickSendTargeting.Resolve(
            _targetMode,
            _sessions.Sessions,
            selected,
            session => session.IncludeInBroadcast);

    /// <summary>The banner text for the given number of targets.</summary>
    public string DescribeTargets(int count) =>
        QuickSendTargeting.DescribeBroadcast(_targetMode, count);

    /// <summary>
    /// Marks a Quick Send run as started and returns its cancellation token
    /// source; the caller owns and disposes it and must call <see cref="EndSend"/>.
    /// </summary>
    public CancellationTokenSource BeginSend()
    {
        if (_sendCancellation is not null)
        {
            throw new InvalidOperationException("A Quick Send run is already in progress.");
        }

        _sendCancellation = new CancellationTokenSource();
        RaiseSendStateChanged();
        return _sendCancellation;
    }

    public void EndSend()
    {
        _sendCancellation = null;
        RaiseSendStateChanged();
    }

    private void CancelSend() => _sendCancellation?.Cancel();

    private void RaiseSendStateChanged()
    {
        OnPropertyChanged(nameof(IsSending));
        OnPropertyChanged(nameof(CanSend));
        CancelSendCommand.RaiseCanExecuteChanged();
    }
}
