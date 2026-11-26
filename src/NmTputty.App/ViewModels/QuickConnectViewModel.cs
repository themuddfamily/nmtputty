using System.Windows.Input;
using System.Windows.Threading;
using NmTputty.App.Services;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.ViewModels;

public enum QuickConnectOutcome
{
    MissingHost,
    InvalidPort,
    Opened,
    Failed,
}

/// <summary>
/// The Quick connect flyout: protocol, host, port and username for an
/// unsaved connection. Opening validates the fields, asks the shell to host
/// the session, and reports the outcome so the view can move focus or close.
/// </summary>
public sealed class QuickConnectViewModel : ObservableObject
{
    private readonly Func<ConnectionProfile, Task<bool>> _openSession;
    private ConnectionProtocolOption _selectedProtocol =
        ConnectionProtocolOption.For(ConnectionProtocol.Ssh);
    private string _host = string.Empty;
    private string _port = QuickConnectRequest.DefaultPortText(ConnectionProtocol.Ssh)!;
    private string _username = string.Empty;

    public QuickConnectViewModel(
        Func<ConnectionProfile, Task<bool>> openSession,
        Dispatcher dispatcher)
    {
        _openSession = openSession ?? throw new ArgumentNullException(nameof(openSession));
        OpenCommand = new AsyncRelayCommand(OpenAsync, dispatcher, "Quick connect");
    }

    /// <summary>Raised after an open attempt with what the view should do next.</summary>
    public event EventHandler<QuickConnectOutcome>? Completed;

    public IReadOnlyList<ConnectionProtocolOption> Protocols => ConnectionProtocolOption.All;

    public ConnectionProtocolOption SelectedProtocol
    {
        get => _selectedProtocol;
        set
        {
            if (value is null || !SetProperty(ref _selectedProtocol, value))
            {
                return;
            }

            if (QuickConnectRequest.DefaultPortText(value.Value) is { } port)
            {
                Port = port;
            }
        }
    }

    public string Host
    {
        get => _host;
        set => SetProperty(ref _host, value ?? string.Empty);
    }

    public string Port
    {
        get => _port;
        set => SetProperty(ref _port, value ?? string.Empty);
    }

    public string Username
    {
        get => _username;
        set => SetProperty(ref _username, value ?? string.Empty);
    }

    public ICommand OpenCommand { get; }

    /// <summary>Validates the fields and opens the connection.</summary>
    public async Task<QuickConnectOutcome> OpenAsync()
    {
        var outcome = QuickConnectRequest.TryCreate(
            Host,
            Port,
            Username,
            SelectedProtocol.Value,
            out var profile) switch
        {
            QuickConnectValidation.MissingHost => QuickConnectOutcome.MissingHost,
            QuickConnectValidation.InvalidPort => QuickConnectOutcome.InvalidPort,
            _ => await _openSession(profile!)
                ? QuickConnectOutcome.Opened
                : QuickConnectOutcome.Failed,
        };
        Completed?.Invoke(this, outcome);
        return outcome;
    }
}
