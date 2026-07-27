using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using NmTputty.App.ViewModels;
using NmTputty.Core.Automation;

namespace NmTputty.App.Views;

public partial class SendScriptWindow : Window
{
    private readonly IReadOnlyCollection<TerminalSessionViewModel> _sessions;
    private readonly ITerminalAutomationSink _sink;
    private readonly Func<TerminalSessionViewModel, bool, Task<bool>>
        _persistBroadcastSelection;
    private readonly TerminalScriptCompiler _compiler;
    private readonly TerminalScriptFileService _scriptFiles = new();
    private CancellationTokenSource? _cancellation;

    public SendScriptWindow(
        IReadOnlyCollection<TerminalSessionViewModel> sessions,
        ITerminalAutomationSink sink,
        Func<TerminalSessionViewModel, bool, Task<bool>>
            persistBroadcastSelection,
        TerminalScriptCompiler compiler)
    {
        InitializeComponent();
        _sessions = sessions ??
            throw new ArgumentNullException(nameof(sessions));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _persistBroadcastSelection = persistBroadcastSelection ??
            throw new ArgumentNullException(
                nameof(persistBroadcastSelection));
        _compiler = compiler ??
            throw new ArgumentNullException(nameof(compiler));
        SessionsList.ItemsSource = sessions;
    }

    private async void BroadcastSelection_Changed(
        object sender,
        RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.CheckBox
            {
                DataContext: TerminalSessionViewModel session
            } checkBox)
        {
            return;
        }

        var include = checkBox.IsChecked == true;
        if (include == session.IncludeInBroadcast)
        {
            return;
        }

        checkBox.IsEnabled = false;
        try
        {
            var saved = await _persistBroadcastSelection(session, include);
            StatusText.Text = saved
                ? "Script targets saved."
                : "Script targets were not saved.";
        }
        catch (Exception exception)
        {
            StatusText.Text = "Script targets were not saved.";
            AppMessageBox.Show(
                this,
                $"The script target choice could not be saved.\n\n" +
                exception.Message,
                "Could not save script targets",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            checkBox.IsEnabled = true;
        }
    }

    private async void Load_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load script",
            Filter = "Script files (*.txt;*.script)|*.txt;*.script|Text files (*.txt)|*.txt|All files (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            ScriptText.Text = await _scriptFiles.LoadAsync(
                dialog.FileName);
            StatusText.Text = $"Loaded {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Could not load script",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _scriptFiles.ValidateForSave(ScriptText.Text);
        }
        catch (InvalidDataException exception)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Could not save script",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Save script",
            Filter = "Script files (*.script)|*.script|Text files (*.txt)|*.txt|All files (*.*)|*.*",
            DefaultExt = ".script",
            AddExtension = true,
            FileName = "script.script",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            await _scriptFiles.SaveAsync(
                dialog.FileName,
                ScriptText.Text);
            StatusText.Text = $"Saved {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AppMessageBox.Show(
                this,
                exception.Message,
                "Could not save script",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        var targets = _sessions
            .Where(session => session.IncludeInBroadcast && session.Host.IsAttached)
            .ToArray();
        if (targets.Length == 0)
        {
            AppMessageBox.Show(
                this,
                "Select at least one connected session.",
                "Send script",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        TerminalAutomationPlan plan;
        try
        {
            plan = _compiler.Compile(ScriptText.Text);
        }
        catch (Exception exception) when (
            exception is FormatException or ArgumentOutOfRangeException)
        {
            AppMessageBox.Show(this, exception.Message, "Invalid script", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _cancellation = new CancellationTokenSource();
        SendButton.IsEnabled = false;
        CancelSendButton.IsEnabled = true;
        LoadButton.IsEnabled = false;
        SaveButton.IsEnabled = false;
        try
        {
            StatusText.Text =
                $"Sending {plan.Steps.Count} step(s) to " +
                $"{targets.Length} session(s)…";
            var automationTargets = targets
                .Select(session => new TerminalAutomationTarget(
                    session.Id,
                    session.OperationGeneration))
                .ToArray();
            var result = await new TerminalAutomationExecutor(
                    _sink,
                    new TerminalAutomationExecutorOptions
                    {
                        MaximumTargets =
                            TerminalAutomationExecutorOptions
                                .AbsoluteMaximumTargets,
                    })
                .ExecuteAsync(
                    plan,
                    automationTargets,
                    _cancellation.Token);
            StatusText.Text =
                $"Completed {result.CompletedCount} session(s)" +
                (result.FailedCount > 0
                    ? $"; {result.FailedCount} failed"
                    : string.Empty) +
                (result.CancelledCount > 0
                    ? $"; {result.CancelledCount} cancelled"
                    : string.Empty) +
                ".";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "Cancelled.";
        }
        catch (Exception exception)
        {
            StatusText.Text = "Send failed.";
            AppMessageBox.Show(this, exception.Message, "Send script", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            SendButton.IsEnabled = true;
            CancelSendButton.IsEnabled = false;
            LoadButton.IsEnabled = true;
            SaveButton.IsEnabled = true;
        }
    }

    private void CancelSend_Click(object sender, RoutedEventArgs e)
    {
        _cancellation?.Cancel();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _cancellation?.Cancel();
    }
}
