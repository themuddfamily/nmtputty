using System.Windows;
using System.Windows.Threading;

namespace NmTputty.App.Services;

internal static class BackgroundTaskObserver
{
    public static void Dispatch(
        Dispatcher dispatcher,
        Action action,
        string operation)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(action);

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        try
        {
            Observe(
                dispatcher.InvokeAsync(action).Task,
                dispatcher,
                operation);
        }
        catch (InvalidOperationException)
            when (dispatcher.HasShutdownStarted ||
                  dispatcher.HasShutdownFinished)
        {
            // The application began shutting down before the work was queued.
        }
    }

    public static async void Observe(
        Task task,
        Dispatcher dispatcher,
        string operation)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(dispatcher);

        try
        {
            await task.ConfigureAwait(false);
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            // Report a generic message below. Background operation details can
            // contain connection data and are not suitable for an ambient
            // exception dialog.
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        try
        {
            await dispatcher.InvokeAsync(() =>
            {
                const string title = "Background operation";
                var message = $"{operation} failed.";
                if (Application.Current?.MainWindow is Window owner)
                {
                    AppMessageBox.Show(
                        owner,
                        message,
                        title,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                AppMessageBox.Show(
                    message,
                    title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            });
        }
        catch (TaskCanceledException)
        {
            // The application is shutting down.
        }
        catch (InvalidOperationException)
            when (dispatcher.HasShutdownStarted ||
                  dispatcher.HasShutdownFinished)
        {
            // The application is shutting down.
        }
        catch (Exception)
        {
            // Reporting a background failure must not create another
            // unhandled background failure.
        }
    }
}
