using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using NmTputty.Core.Services;

namespace NmTputty.App.Views;

public partial class UpdateCheckWindow : Window
{
    private readonly CancellationTokenSource _cancellation = new();
    private Uri? _release;
    private bool _closed;
    public UpdateCheckWindow()
    {
        InitializeComponent();
        Loaded += Check_Loaded;
        Closed += (_, _) => { _closed = true; _cancellation.Cancel(); };
    }

    private async void Check_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            using var client = new HttpClient();
            var current = typeof(UpdateCheckWindow).Assembly.GetName().Version ?? new Version(0, 0);
            var result = await new ReleaseUpdateChecker(client).CheckAsync(current, _cancellation.Token);
            if (_closed) return;
            ResultText.Text = result.Message;
            _release = result.ReleaseUrl;
            ReleaseButton.IsEnabled = _release is not null;
        }
        catch (OperationCanceledException) when (_closed) { }
    }

    private void Release_Click(object sender, RoutedEventArgs e)
    {
        if (_release is null) return;
        try { Process.Start(new ProcessStartInfo(_release.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        { ResultText.Text = $"Could not open the release page. {exception.Message}"; }
    }
}
