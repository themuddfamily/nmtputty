using System.Text;
using System.Windows;
using System.Windows.Controls;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App;

public partial class ServerTreeImportDecisionWindow : Window
{
    private readonly WorkspaceDocument _current;
    private readonly WorkspaceDocument _imported;
    private readonly string? _importNotice;

    public ServerTreeImportDecisionWindow(
        WorkspaceDocument current,
        WorkspaceDocument imported,
        string? importNotice = null)
    {
        _current = current ?? throw new ArgumentNullException(nameof(current));
        _imported = imported ?? throw new ArgumentNullException(nameof(imported));
        _importNotice = string.IsNullOrWhiteSpace(importNotice)
            ? null
            : importNotice.Trim();
        InitializeComponent();

        ModeComboBox.ItemsSource = new[]
        {
            new ImportModeOption(
                ServerTreeImportMode.MergeRemapImported,
                "Merge and remap collisions (recommended)",
                "Keep every existing and imported item. Imported IDs that " +
                "collide are replaced with new IDs."),
            new ImportModeOption(
                ServerTreeImportMode.MergeKeepExisting,
                "Merge and keep existing",
                "Add new imported items and skip imported items whose IDs " +
                "already exist."),
            new ImportModeOption(
                ServerTreeImportMode.MergeReplaceExisting,
                "Merge and replace matching IDs",
                "Keep the existing tree, but replace items whose IDs also " +
                "occur in the imported tree."),
            new ImportModeOption(
                ServerTreeImportMode.Replace,
                "Replace the saved tree",
                "Replace every saved folder and profile. Open terminal " +
                "processes are not changed automatically."),
        };
        ModeComboBox.SelectedIndex = 0;
    }

    public ServerTreeMergeResult? Result { get; private set; }

    private void Mode_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        UpdatePreview();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (Result is null)
        {
            UpdatePreview();
        }

        if (Result is not null)
        {
            DialogResult = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void UpdatePreview()
    {
        if (ModeComboBox.SelectedItem is not ImportModeOption option)
        {
            ApplyButton.IsEnabled = false;
            DescriptionTextBlock.Text = string.Empty;
            PreviewTextBlock.Text = "Choose an import action.";
            Result = null;
            return;
        }

        DescriptionTextBlock.Text = option.Description;
        try
        {
            Result = new ServerTreeMergeService().Merge(
                _current,
                _imported,
                option.Mode);
            PreviewTextBlock.Text = FormatPreview(Result, _importNotice);
            ApplyButton.IsEnabled = true;
        }
        catch (Exception exception)
        {
            Result = null;
            ApplyButton.IsEnabled = false;
            PreviewTextBlock.Text =
                $"The import cannot be applied.{Environment.NewLine}" +
                exception.Message;
        }
    }

    private static string FormatPreview(
        ServerTreeMergeResult result,
        string? importNotice)
    {
        var summary = result.Summary;
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(importNotice))
        {
            text.AppendLine(importNotice);
            text.AppendLine();
        }

        text.AppendLine("Folders");
        text.AppendLine(
            $"  Add {summary.AddedFolders}, replace " +
            $"{summary.ReplacedFolders}, skip {summary.SkippedFolders}, " +
            $"remove {summary.RemovedFolders}");
        text.AppendLine();
        text.AppendLine("Profiles");
        text.AppendLine(
            $"  Add {summary.AddedProfiles}, replace " +
            $"{summary.ReplacedProfiles}, skip {summary.SkippedProfiles}, " +
            $"remove {summary.RemovedProfiles}");

        if (result.RemappedFolderIds.Count > 0 ||
            result.RemappedProfileIds.Count > 0)
        {
            text.AppendLine();
            text.AppendLine(
                $"Remap {result.RemappedFolderIds.Count} folder IDs and " +
                $"{result.RemappedProfileIds.Count} profile IDs.");
        }

        if (result.OrphanedOpenSessionIds.Count > 0 ||
            result.MissingLegacyOpenProfileIds.Count > 0)
        {
            text.AppendLine();
            text.AppendLine(
                "Warning: some persisted open-session references will no " +
                "longer have a saved profile.");
            text.AppendLine(
                $"  Open tabs: {result.OrphanedOpenSessionIds.Count}");
            text.AppendLine(
                $"  Legacy profile references: " +
                $"{result.MissingLegacyOpenProfileIds.Count}");
            text.AppendLine(
                "Running terminals are not closed by this preview.");
        }

        return text.ToString().TrimEnd();
    }

    private sealed record ImportModeOption(
        ServerTreeImportMode Mode,
        string Label,
        string Description)
    {
        public override string ToString()
        {
            return Label;
        }
    }
}
