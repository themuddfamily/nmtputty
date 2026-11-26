using System.IO;
using System.Windows;
using NmTputty.App.Services;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using Velopack;

namespace NmTputty.App;

public partial class App : Application
{
    private WorkspaceInstanceCoordinator? _instanceCoordinator;

    [STAThread]
    private static void Main(string[] args)
    {
        _ = args;
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .Run();

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var location = WorkspaceLocationPolicy.Resolve(
                e.Args,
                AppContext.BaseDirectory,
                Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData),
                File.Exists(Path.Combine(
                    AppContext.BaseDirectory,
                    WorkspaceLocationPolicy.PortableMarkerFileName)));
            var instanceCoordinator =
                new WorkspaceInstanceCoordinator(location.FilePath);
            if (!instanceCoordinator.TryAcquire())
            {
                instanceCoordinator.SignalPrimary();
                instanceCoordinator.Dispose();
                Shutdown(0);
                return;
            }

            _instanceCoordinator = instanceCoordinator;
            var store = new JsonWorkspaceStore(location.FilePath);
            var firstRun = !File.Exists(store.FilePath) && !File.Exists(store.BackupFilePath);
            var document = await LoadWorkspaceWithRecoveryAsync(store);
            if (document is null)
            {
                Shutdown(1);
                return;
            }

            var window = new MainWindow(
                store,
                document,
                location.IsPortable,
                firstRun: firstRun);
            MainWindow = window;
            window.Show();
            instanceCoordinator.StartActivationListener(
                Dispatcher,
                () => ActivateExistingWindow(window));
        }
        catch (Exception exception)
        {
            AppMessageBox.Show(
                $"NMT PuTTY could not start.\n\n{exception.Message}",
                "Startup error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeService.StopWatchingSystemTheme();
        _instanceCoordinator?.Dispose();
        _instanceCoordinator = null;
        base.OnExit(e);
    }

    private static void ActivateExistingWindow(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        if (!window.IsVisible)
        {
            window.Show();
        }

        _ = window.Activate();
        _ = window.Focus();
    }

    private static async Task<WorkspaceDocument?> LoadWorkspaceWithRecoveryAsync(
        JsonWorkspaceStore store)
    {
        try
        {
            return await store.LoadAsync();
        }
        catch (InvalidDataException exception)
        {
            WorkspaceDocument? backup = null;
            string? backupError = null;
            if (File.Exists(store.BackupFilePath))
            {
                try
                {
                    backup = await store.LoadBackupAsync();
                }
                catch (Exception backupException)
                    when (backupException is IOException
                        or UnauthorizedAccessException
                        or InvalidDataException)
                {
                    backupError = backupException.Message;
                }
            }

            var result = backup is not null
                ? AppMessageBox.Show(
                    $"The workspace file is damaged and cannot be loaded:\n\n{exception.Message}\n\n" +
                    $"Yes: restore the previous backup\n" +
                    $"No: preserve the damaged file and start with an empty workspace\n" +
                    $"Cancel: exit without changing files",
                    "Recover workspace",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning)
                : AppMessageBox.Show(
                    $"The workspace file is damaged and cannot be loaded:\n\n{exception.Message}\n\n" +
                    (backupError is null
                        ? "No valid previous backup is available.\n\n"
                        : $"The previous backup also failed to load:\n{backupError}\n\n") +
                    "Start with an empty workspace and preserve the damaged file?",
                    "Recover workspace",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

            if ((backup is not null && result == MessageBoxResult.Cancel) ||
                (backup is null && result != MessageBoxResult.Yes))
            {
                return null;
            }

            try
            {
                var quarantinePath = store.QuarantineCorruptFile();
                if (backup is not null && result == MessageBoxResult.Yes)
                {
                    await store.SaveAsync(backup);
                    AppMessageBox.Show(
                        $"The previous workspace backup was restored.\n\n" +
                        $"The damaged file was preserved at:\n{quarantinePath}",
                        "Workspace restored",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return backup;
                }

                AppMessageBox.Show(
                    $"The damaged workspace was preserved at:\n{quarantinePath}",
                    "Empty workspace created",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return new WorkspaceDocument();
            }
            catch (Exception recoveryException)
                when (recoveryException is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException)
            {
                AppMessageBox.Show(
                    $"The workspace could not be recovered safely.\n\n{recoveryException.Message}",
                    "Recovery failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return null;
            }
        }
    }
}
