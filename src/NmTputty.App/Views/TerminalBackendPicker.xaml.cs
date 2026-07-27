using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NmTputty.App.Services;
using NmTputty.Core.Terminal;

namespace NmTputty.App.Views;

public sealed record TerminalBackendChoice(
    string Id,
    string DisplayName,
    bool IsAvailable)
{
    public override string ToString() => DisplayName;
}

public partial class TerminalBackendPicker : UserControl
{
    private readonly ObservableCollection<TerminalBackendChoice> _choices = [];
    private TerminalBackendCatalog _catalog =
        BuiltInTerminalBackends.Catalog;

    public static readonly DependencyProperty BackendIdProperty =
        DependencyProperty.Register(
            nameof(BackendId),
            typeof(string),
            typeof(TerminalBackendPicker),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnBackendIdChanged,
                CoerceBackendId));

    public TerminalBackendPicker()
    {
        PopulateAvailableChoices();
        InitializeComponent();
        RefreshChoices(BackendId);
    }

    public IReadOnlyList<TerminalBackendChoice> Choices => _choices;

    public string? BackendId
    {
        get => (string?)GetValue(BackendIdProperty);
        set => SetValue(BackendIdProperty, value);
    }

    public event EventHandler? BackendIdChanged;

    public void SetCatalog(TerminalBackendCatalog catalog)
    {
        _catalog = catalog ??
            throw new ArgumentNullException(nameof(catalog));
        _choices.Clear();
        PopulateAvailableChoices();
        CoerceValue(BackendIdProperty);
        RefreshChoices(BackendId);
    }

    private static void OnBackendIdChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        var picker = (TerminalBackendPicker)dependencyObject;
        picker.RefreshChoices(eventArgs.NewValue as string);
        picker.BackendIdChanged?.Invoke(picker, EventArgs.Empty);
    }

    private static object? CoerceBackendId(
        DependencyObject dependencyObject,
        object? baseValue)
    {
        var picker = (TerminalBackendPicker)dependencyObject;

        if (baseValue is not string backendId)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(backendId))
        {
            return null;
        }

        if (backendId.Length > TerminalBackendDescriptor.MaximumIdentifierInputLength)
        {
            return backendId;
        }

        var trimmed = backendId.Trim();
        return picker._catalog.TryGet(trimmed, out var backend)
            ? backend.Id
            : trimmed;
    }

    private void RefreshChoices(string? backendId)
    {
        var selection = TerminalBackendSelectionPolicy.Select(
            _catalog,
            backendId);
        var isUnavailable =
            selection.Status == TerminalBackendSelectionStatus.Unavailable;

        if (isUnavailable
            && !_choices.Any(choice =>
                !choice.IsAvailable
                && string.Equals(choice.Id, backendId, StringComparison.Ordinal)))
        {
            const int maximumDisplayedIdLength = 48;
            var unavailableId = backendId!;
            var displayedId = unavailableId.Length <= maximumDisplayedIdLength
                ? unavailableId
                : unavailableId[..(maximumDisplayedIdLength - 1)] + "…";

            _choices.Add(
                new TerminalBackendChoice(
                    unavailableId,
                    $"{displayedId} (unavailable)",
                    false));
        }

        for (var index = _choices.Count - 1; index >= 0; index--)
        {
            var choice = _choices[index];
            if (!choice.IsAvailable
                && (!isUnavailable
                    || !string.Equals(
                        choice.Id,
                        backendId,
                        StringComparison.Ordinal)))
            {
                _choices.RemoveAt(index);
            }
        }
    }

    private void PopulateAvailableChoices()
    {
        foreach (var backend in _catalog.All)
        {
            _choices.Add(
                new TerminalBackendChoice(
                    backend.Id,
                    backend.DisplayName,
                    true));
        }
    }
}
