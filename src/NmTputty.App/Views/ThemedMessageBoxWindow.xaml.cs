using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace NmTputty.App.Views;

public partial class ThemedMessageBoxWindow : Window
{
    private readonly string _message;
    private readonly MessageBoxResult _closeResult;

    internal ThemedMessageBoxWindow(
        string message,
        string caption,
        MessageBoxButton buttons,
        MessageBoxImage image,
        MessageBoxResult defaultResult,
        MessageBoxOptions options,
        string? optionText = null)
    {
        InitializeComponent();

        _message = message;
        Title = string.IsNullOrWhiteSpace(caption)
            ? "NMT PuTTY"
            : caption;
        MessageText.Text = message;
        _closeResult = GetCloseResult(buttons);
        ConfigureIcon(image);
        ConfigureOptions(options);
        ConfigureOption(optionText);
        ConfigureButtons(buttons, defaultResult);
    }

    internal MessageBoxResult Result { get; private set; }

    internal bool IsOptionChecked => OptionCheckBox.IsChecked == true;

    private void ConfigureOption(string? optionText)
    {
        if (string.IsNullOrWhiteSpace(optionText))
        {
            return;
        }

        OptionCheckBox.Content = optionText;
        AutomationProperties.SetName(OptionCheckBox, optionText);
        OptionCheckBox.Visibility = Visibility.Visible;
    }

    private void ConfigureIcon(MessageBoxImage image)
    {
        var (glyph, brushKey) = image switch
        {
            MessageBoxImage.Error => ("×", "DangerBrush"),
            MessageBoxImage.Question => ("?", "AccentBrush"),
            MessageBoxImage.Warning => ("!", "WarningBrush"),
            MessageBoxImage.Information => ("i", "AccentBrush"),
            _ => (string.Empty, string.Empty),
        };

        if (glyph.Length == 0)
        {
            IconSurface.Visibility = Visibility.Collapsed;
            return;
        }

        IconText.Text = glyph;
        IconSurface.SetResourceReference(
            BackgroundProperty,
            brushKey);
    }

    private void ConfigureOptions(MessageBoxOptions options)
    {
        if ((options & MessageBoxOptions.RightAlign) != 0)
        {
            MessageText.TextAlignment = TextAlignment.Right;
        }

        if ((options & MessageBoxOptions.RtlReading) != 0)
        {
            FlowDirection = FlowDirection.RightToLeft;
        }
    }

    private void ConfigureButtons(
        MessageBoxButton buttons,
        MessageBoxResult defaultResult)
    {
        var choices = buttons switch
        {
            MessageBoxButton.OK =>
                new[] { ("OK", MessageBoxResult.OK) },
            MessageBoxButton.OKCancel =>
                new[]
                {
                    ("OK", MessageBoxResult.OK),
                    ("Cancel", MessageBoxResult.Cancel),
                },
            MessageBoxButton.YesNo =>
                new[]
                {
                    ("Yes", MessageBoxResult.Yes),
                    ("No", MessageBoxResult.No),
                },
            MessageBoxButton.YesNoCancel =>
                new[]
                {
                    ("Yes", MessageBoxResult.Yes),
                    ("No", MessageBoxResult.No),
                    ("Cancel", MessageBoxResult.Cancel),
                },
            _ => throw new ArgumentOutOfRangeException(
                nameof(buttons),
                buttons,
                "Unsupported message-box button combination."),
        };

        var resolvedDefault = choices.Any(
            choice => choice.Item2 == defaultResult)
            ? defaultResult
            : choices[0].Item2;

        for (var index = 0; index < choices.Length; index++)
        {
            var (label, result) = choices[index];
            var button = new Button
            {
                Content = label,
                IsCancel = result == _closeResult,
                IsDefault = result == resolvedDefault,
                MinWidth = 88,
                Tag = result,
            };
            if (index > 0)
            {
                button.SetResourceReference(MarginProperty, "GapLeft2");
            }

            if (button.IsDefault)
            {
                button.SetResourceReference(StyleProperty, "AccentButtonStyle");
            }

            AutomationProperties.SetAutomationId(
                button,
                $"MessageBox{result}Button");
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetHelpText(
                button,
                $"Choose {label} for {Title}.");
            button.Click += Choice_Click;
            ButtonPanel.Children.Add(button);
        }
    }

    private static MessageBoxResult GetCloseResult(
        MessageBoxButton buttons) =>
        buttons switch
        {
            MessageBoxButton.OK => MessageBoxResult.OK,
            MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
            MessageBoxButton.YesNo => MessageBoxResult.No,
            MessageBoxButton.YesNoCancel => MessageBoxResult.Cancel,
            _ => MessageBoxResult.None,
        };

    private void Choice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MessageBoxResult result })
        {
            Result = result;
            Close();
        }
    }

    private void Window_Closing(
        object? sender,
        CancelEventArgs e)
    {
        _ = sender;
        _ = e;
        if (Result == MessageBoxResult.None)
        {
            Result = _closeResult;
        }
    }

    private void Window_PreviewKeyDown(
        object sender,
        KeyEventArgs e)
    {
        _ = sender;
        if (e.Key == Key.Escape)
        {
            Result = _closeResult;
            Close();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.C &&
            Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            try
            {
                Clipboard.SetText($"{Title}{Environment.NewLine}{Environment.NewLine}{_message}");
            }
            catch (ExternalException)
            {
                // Another process can briefly own the clipboard. The dialog
                // remains usable and the user can retry.
            }

            e.Handled = true;
        }
    }
}

public readonly record struct AppMessageBoxCheckboxResult(
    MessageBoxResult Result,
    bool IsChecked);

public static class AppMessageBox
{
    public static MessageBoxResult Show(string messageBoxText) =>
        ShowCore(
            owner: null,
            messageBoxText,
            "NMT PuTTY",
            MessageBoxButton.OK,
            MessageBoxImage.None,
            MessageBoxResult.None,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        string messageBoxText,
        string caption) =>
        ShowCore(
            owner: null,
            messageBoxText,
            caption,
            MessageBoxButton.OK,
            MessageBoxImage.None,
            MessageBoxResult.None,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        string messageBoxText,
        string caption,
        MessageBoxButton button) =>
        ShowCore(
            owner: null,
            messageBoxText,
            caption,
            button,
            MessageBoxImage.None,
            MessageBoxResult.None,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon) =>
        ShowCore(
            owner: null,
            messageBoxText,
            caption,
            button,
            icon,
            MessageBoxResult.None,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult) =>
        ShowCore(
            owner: null,
            messageBoxText,
            caption,
            button,
            icon,
            defaultResult,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult,
        MessageBoxOptions options) =>
        ShowCore(
            owner: null,
            messageBoxText,
            caption,
            button,
            icon,
            defaultResult,
            options);

    public static MessageBoxResult Show(
        Window owner,
        string messageBoxText) =>
        ShowCore(
            owner,
            messageBoxText,
            "NMT PuTTY",
            MessageBoxButton.OK,
            MessageBoxImage.None,
            MessageBoxResult.None,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        Window owner,
        string messageBoxText,
        string caption) =>
        ShowCore(
            owner,
            messageBoxText,
            caption,
            MessageBoxButton.OK,
            MessageBoxImage.None,
            MessageBoxResult.None,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        Window owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button) =>
        ShowCore(
            owner,
            messageBoxText,
            caption,
            button,
            MessageBoxImage.None,
            MessageBoxResult.None,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        Window owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon) =>
        ShowCore(
            owner,
            messageBoxText,
            caption,
            button,
            icon,
            MessageBoxResult.None,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        Window owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult) =>
        ShowCore(
            owner,
            messageBoxText,
            caption,
            button,
            icon,
            defaultResult,
            MessageBoxOptions.None);

    public static MessageBoxResult Show(
        Window owner,
        string messageBoxText,
        string caption,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult,
        MessageBoxOptions options) =>
        ShowCore(
            owner,
            messageBoxText,
            caption,
            button,
            icon,
            defaultResult,
            options);

    public static AppMessageBoxCheckboxResult ShowWithCheckbox(
        Window owner,
        string messageBoxText,
        string caption,
        string checkboxText,
        MessageBoxButton button,
        MessageBoxImage icon,
        MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(checkboxText);

        return ShowDetailedCore(
            owner,
            messageBoxText,
            caption,
            button,
            icon,
            defaultResult,
            MessageBoxOptions.None,
            checkboxText);
    }

    private static MessageBoxResult ShowCore(
        Window? owner,
        string message,
        string caption,
        MessageBoxButton buttons,
        MessageBoxImage image,
        MessageBoxResult defaultResult,
        MessageBoxOptions options) =>
        ShowDetailedCore(
            owner,
            message,
            caption,
            buttons,
            image,
            defaultResult,
            options,
            optionText: null).Result;

    private static AppMessageBoxCheckboxResult ShowDetailedCore(
        Window? owner,
        string message,
        string caption,
        MessageBoxButton buttons,
        MessageBoxImage image,
        MessageBoxResult defaultResult,
        MessageBoxOptions options,
        string? optionText)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(caption);

        var application = Application.Current;
        if (application is not null &&
            !application.Dispatcher.CheckAccess())
        {
            return application.Dispatcher.Invoke(
                () => ShowDetailedCore(
                    owner,
                    message,
                    caption,
                    buttons,
                    image,
                    defaultResult,
                    options,
                    optionText));
        }

        var resolvedOwner = owner ?? application?.Windows
            .OfType<Window>()
            .FirstOrDefault(window => window.IsActive && window.IsVisible);
        if (resolvedOwner is null &&
            application?.MainWindow is { IsVisible: true } mainWindow)
        {
            resolvedOwner = mainWindow;
        }

        var dialog = new ThemedMessageBoxWindow(
            message,
            caption,
            buttons,
            image,
            defaultResult,
            options,
            optionText);
        if (resolvedOwner is not null)
        {
            dialog.Owner = resolvedOwner;
        }
        else
        {
            dialog.ShowInTaskbar = true;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        var previousMainWindow = application?.MainWindow;
        var previousShutdownMode = application?.ShutdownMode;
        var temporarilyUseExplicitShutdown =
            application is not null &&
            previousMainWindow is null &&
            previousShutdownMode == ShutdownMode.OnMainWindowClose;
        if (temporarilyUseExplicitShutdown)
        {
            application!.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        try
        {
            _ = dialog.ShowDialog();
            return new AppMessageBoxCheckboxResult(
                dialog.Result,
                dialog.IsOptionChecked);
        }
        finally
        {
            if (temporarilyUseExplicitShutdown)
            {
                if (ReferenceEquals(application!.MainWindow, dialog))
                {
                    application.MainWindow = null;
                }

                application.ShutdownMode = previousShutdownMode!.Value;
            }
        }
    }
}
