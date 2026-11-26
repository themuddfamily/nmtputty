using System.Windows.Input;
using System.Windows.Threading;
using NmTputty.App.Services;

namespace NmTputty.App.ViewModels;

/// <summary>
/// A synchronous <see cref="ICommand"/>. Availability is re-queried only when
/// <see cref="RaiseCanExecuteChanged"/> is called, never by WPF's ambient
/// CommandManager polling, so enabled state changes exactly when the shell
/// refreshes it.
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) => _execute();

    public void RaiseCanExecuteChanged() =>
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>
/// An <see cref="ICommand"/> that starts asynchronous work. The returned task
/// is observed through <see cref="BackgroundTaskObserver"/> so failures are
/// reported instead of being silently discarded.
/// </summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<Task> _execute;
    private readonly Func<bool>? _canExecute;
    private readonly Dispatcher _dispatcher;
    private readonly string _operation;

    public AsyncRelayCommand(
        Func<Task> execute,
        Dispatcher dispatcher,
        string operation,
        Func<bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _operation = operation ?? throw new ArgumentNullException(nameof(operation));
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    public void Execute(object? parameter) =>
        BackgroundTaskObserver.Observe(_execute(), _dispatcher, _operation);

    public void RaiseCanExecuteChanged() =>
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
