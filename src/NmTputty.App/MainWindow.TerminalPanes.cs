using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NmTputty.App.Interop;
using NmTputty.App.Services;
using NmTputty.App.Views;
using NmTputty.Core.Automation;
using NmTputty.Core.Commands;
using NmTputty.Core.Lifecycle;
using NmTputty.Core.Models;
using NmTputty.Core.Services;
using NmTputty.Core.Sessions;
using NmTputty.Core.Sources;
using NmTputty.Core.Terminal;

namespace NmTputty.App;

// Tiled terminal layouts (grid, columns, rows) and their resizable splitters.
public partial class MainWindow
{
    private void AddTerminalColumns(int count, IReadOnlyList<double>? savedWeights)
    {
        var weights = ResolvePaneWeights(savedWeights, count);
        for (var index = 0; index < count; index++)
        {
            TerminalSurface.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(weights[index], GridUnitType.Star)
            });
            if (index < count - 1)
            {
                TerminalSurface.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(5)
                });
            }
        }
    }

    private void AddTerminalRows(int count, IReadOnlyList<double>? savedWeights)
    {
        var weights = ResolvePaneWeights(savedWeights, count);
        for (var index = 0; index < count; index++)
        {
            TerminalSurface.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(weights[index], GridUnitType.Star)
            });
            if (index < count - 1)
            {
                TerminalSurface.RowDefinitions.Add(new RowDefinition
                {
                    Height = new GridLength(5)
                });
            }
        }
    }

    private void AddTerminalSplitters(bool tiled, int rows, int columns)
    {
        if (!tiled)
        {
            return;
        }

        for (var column = 1; column < columns; column++)
        {
            var splitter = CreateTerminalSplitter(
                GridResizeDirection.Columns,
                Cursors.SizeWE,
                $"Resize terminal columns {column} and {column + 1}");
            Grid.SetColumn(splitter, column * 2 - 1);
            Grid.SetRow(splitter, 0);
            Grid.SetRowSpan(splitter, TerminalSurface.RowDefinitions.Count);
            AddTerminalSplitter(splitter);
        }

        for (var row = 1; row < rows; row++)
        {
            var splitter = CreateTerminalSplitter(
                GridResizeDirection.Rows,
                Cursors.SizeNS,
                $"Resize terminal rows {row} and {row + 1}");
            Grid.SetRow(splitter, row * 2 - 1);
            Grid.SetColumn(splitter, 0);
            Grid.SetColumnSpan(splitter, TerminalSurface.ColumnDefinitions.Count);
            AddTerminalSplitter(splitter);
        }
    }

    private static GridSplitter CreateTerminalSplitter(
        GridResizeDirection direction,
        Cursor cursor,
        string accessibleName)
    {
        var splitter = new GridSplitter
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            ResizeDirection = direction,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            ShowsPreview = false,
            KeyboardIncrement = 10,
            Focusable = true,
            Cursor = cursor,
            Opacity = 0.65,
            ToolTip = accessibleName
        };
        splitter.SetResourceReference(Control.BackgroundProperty, "BorderBrush");
        AutomationProperties.SetName(splitter, accessibleName);
        return splitter;
    }

    private void AddTerminalSplitter(GridSplitter splitter)
    {
        var binding = AttachTerminalSplitterDefinitionObserver(splitter);
        splitter.Tag = binding;
        splitter.DragStarted += TerminalSplitter_DragStarted;
        splitter.DragCompleted += TerminalSplitter_DragCompleted;
        Panel.SetZIndex(splitter, Sessions.Count + 20);
        _terminalSplitters.Add(splitter);
        TerminalSurface.Children.Add(splitter);
    }

    private void RemoveTerminalSplitters()
    {
        foreach (var splitter in _terminalSplitters)
        {
            splitter.DragStarted -= TerminalSplitter_DragStarted;
            splitter.DragCompleted -= TerminalSplitter_DragCompleted;
            if (splitter.Tag is TerminalSplitterBinding binding)
            {
                binding.DefinitionDescriptor.RemoveValueChanged(
                    binding.FirstDefinition,
                    binding.DefinitionChangedHandler);
                binding.DefinitionDescriptor.RemoveValueChanged(
                    binding.SecondDefinition,
                    binding.DefinitionChangedHandler);
            }

            splitter.Tag = null;
            TerminalSurface.Children.Remove(splitter);
        }

        _terminalSplitters.Clear();
        _activeTerminalSplitterDrags = 0;
        _terminalSplitterMeasureGeneration++;
        _terminalSplitterSaveGeneration++;
        _pendingAccessibleTerminalPaneLayouts = null;
    }

    private void TerminalSplitter_DragStarted(
        object sender,
        DragStartedEventArgs e)
    {
        _ = e;
        if (sender is GridSplitter { Tag: TerminalSplitterBinding binding })
        {
            binding.IsDragging = true;
            binding.DragStartLayouts = CopyTerminalPaneLayouts();
            _activeTerminalSplitterDrags++;
            _terminalSplitterMeasureGeneration++;
        }
    }

    private async void TerminalSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is not GridSplitter { Tag: TerminalSplitterBinding binding })
        {
            return;
        }

        var previousLayouts =
            binding.DragStartLayouts ?? CopyTerminalPaneLayouts();
        binding.DragStartLayouts = null;
        binding.IsDragging = false;
        _activeTerminalSplitterDrags =
            Math.Max(0, _activeTerminalSplitterDrags - 1);
        if (e.Canceled)
        {
            _document.Settings.TerminalPaneLayouts = previousLayouts;
            UpdateSessionVisibility();
            StatusText.Text = "Pane resize cancelled.";
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        _applyingAccessibleTerminalPaneWeights = true;
        try
        {
            CaptureTerminalPaneWeights();
        }
        finally
        {
            _applyingAccessibleTerminalPaneWeights = false;
        }

        if (!await SaveWorkspaceAsync())
        {
            _document.Settings.TerminalPaneLayouts = previousLayouts;
            UpdateSessionVisibility();
            return;
        }

        StatusText.Text = "Pane sizes saved.";
    }

    private TerminalSplitterBinding AttachTerminalSplitterDefinitionObserver(
        GridSplitter splitter)
    {
        DependencyPropertyDescriptor descriptor;
        object first;
        object second;
        if (splitter.ResizeDirection == GridResizeDirection.Columns)
        {
            var index = Grid.GetColumn(splitter);
            descriptor = DependencyPropertyDescriptor.FromProperty(
                    ColumnDefinition.WidthProperty,
                    typeof(ColumnDefinition))
                ?? throw new InvalidOperationException(
                    "Could not observe terminal column widths.");
            first = TerminalSurface.ColumnDefinitions[index - 1];
            second = TerminalSurface.ColumnDefinitions[index + 1];
        }
        else
        {
            var index = Grid.GetRow(splitter);
            descriptor = DependencyPropertyDescriptor.FromProperty(
                    RowDefinition.HeightProperty,
                    typeof(RowDefinition))
                ?? throw new InvalidOperationException(
                    "Could not observe terminal row heights.");
            first = TerminalSurface.RowDefinitions[index - 1];
            second = TerminalSurface.RowDefinitions[index + 1];
        }

        EventHandler handler = (_, _) =>
            QueueAccessibleTerminalPaneMeasurement();
        descriptor.AddValueChanged(first, handler);
        descriptor.AddValueChanged(second, handler);
        return new TerminalSplitterBinding(
            descriptor,
            first,
            second,
            handler);
    }

    private void QueueAccessibleTerminalPaneMeasurement()
    {
        if (Shell.IsClosing ||
            _applyingAccessibleTerminalPaneWeights ||
            _activeTerminalSplitterDrags > 0)
        {
            return;
        }

        var generation = ++_terminalSplitterMeasureGeneration;
        var operation = Dispatcher.InvokeAsync(
            () =>
            {
                if (Shell.IsClosing ||
                    _applyingAccessibleTerminalPaneWeights ||
                    _activeTerminalSplitterDrags > 0 ||
                    _terminalSplitterMeasureGeneration != generation)
                {
                    return;
                }

                CaptureAccessibleTerminalPaneChange();
            },
            System.Windows.Threading.DispatcherPriority.Render);
        BackgroundTaskObserver.Observe(
            operation.Task,
            Dispatcher,
            "Measuring an accessible terminal pane resize");
    }

    private void CaptureAccessibleTerminalPaneChange()
    {
        var previousLayouts = CopyTerminalPaneLayouts();
        var measuredLayouts = MeasureTerminalPaneLayouts();

        if (TerminalPaneLayoutsEqual(
                previousLayouts,
                measuredLayouts))
        {
            return;
        }

        _pendingAccessibleTerminalPaneLayouts ??= previousLayouts;
        var generation = ++_terminalSplitterSaveGeneration;
        BackgroundTaskObserver.Observe(
            PersistAccessibleTerminalPaneChangeAsync(
                generation,
                measuredLayouts),
            Dispatcher,
            "Saving an accessible terminal pane resize");
    }

    private async Task PersistAccessibleTerminalPaneChangeAsync(
        long generation,
        Dictionary<TerminalLayoutMode, TerminalPaneLayout> measuredLayouts)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        if (Shell.IsClosing ||
            _activeTerminalSplitterDrags > 0 ||
            _terminalSplitterSaveGeneration != generation)
        {
            return;
        }

        using var transaction = await _workspaceTransactions.EnterAsync();
        if (Shell.IsClosing ||
            _activeTerminalSplitterDrags > 0 ||
            _terminalSplitterSaveGeneration != generation)
        {
            return;
        }

        var previousLayouts = _pendingAccessibleTerminalPaneLayouts;
        _pendingAccessibleTerminalPaneLayouts = null;
        _document.Settings.TerminalPaneLayouts = measuredLayouts;
        if (previousLayouts is null || await SaveWorkspaceAsync())
        {
            StatusText.Text = "Accessible pane size saved.";
            return;
        }

        _document.Settings.TerminalPaneLayouts = previousLayouts;
        UpdateSessionVisibility();
    }

    private static bool TerminalPaneLayoutsEqual(
        IReadOnlyDictionary<TerminalLayoutMode, TerminalPaneLayout> first,
        IReadOnlyDictionary<TerminalLayoutMode, TerminalPaneLayout> second)
    {
        if (first.Count != second.Count)
        {
            return false;
        }

        foreach (var pair in first)
        {
            if (!second.TryGetValue(pair.Key, out var other) ||
                !PaneWeightsEqual(
                    pair.Value.ColumnWeights,
                    other.ColumnWeights) ||
                !PaneWeightsEqual(
                    pair.Value.RowWeights,
                    other.RowWeights))
            {
                return false;
            }
        }

        return true;
    }

    private static bool PaneWeightsEqual(
        IReadOnlyList<double> first,
        IReadOnlyList<double> second)
    {
        return first.Count == second.Count &&
               first
                   .Zip(second)
                   .All(pair =>
                       Math.Abs(pair.First - pair.Second) < 0.0001);
    }

    private Dictionary<TerminalLayoutMode, TerminalPaneLayout>
        CopyTerminalPaneLayouts()
    {
        return _document.Settings.TerminalPaneLayouts
            .ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Copy());
    }

    private void CaptureTerminalPaneWeights()
    {
        var layouts = MeasureTerminalPaneLayouts();
        _document.Settings.TerminalPaneLayouts = layouts;
        var layout = _document.Settings.TerminalLayout;
        if (layout is TerminalLayoutMode.Single or TerminalLayoutMode.Docked ||
            Sessions.Count < 2 ||
            !layouts.TryGetValue(layout, out var paneLayout))
        {
            return;
        }

        if (_terminalColumnCount > 1)
        {
            ApplyColumnWeights(paneLayout.ColumnWeights);
        }

        if (_terminalRowCount > 1)
        {
            ApplyRowWeights(paneLayout.RowWeights);
        }
    }

    private Dictionary<TerminalLayoutMode, TerminalPaneLayout>
        MeasureTerminalPaneLayouts()
    {
        var layouts = CopyTerminalPaneLayouts();
        var layout = _document.Settings.TerminalLayout;
        if (layout is TerminalLayoutMode.Single or TerminalLayoutMode.Docked ||
            Sessions.Count < 2)
        {
            return layouts;
        }

        if (!layouts.TryGetValue(layout, out var paneLayout))
        {
            paneLayout = new TerminalPaneLayout();
            layouts[layout] = paneLayout;
        }

        if (_terminalColumnCount > 1)
        {
            paneLayout.ColumnWeights = CaptureColumnWeights(
                _terminalColumnCount);
        }

        if (_terminalRowCount > 1)
        {
            paneLayout.RowWeights = CaptureRowWeights(_terminalRowCount);
        }

        return layouts;
    }

    private List<double> CaptureColumnWeights(int count)
    {
        return NormalizePaneWeights(
            Enumerable.Range(0, count)
                .Select(index => TerminalSurface.ColumnDefinitions[index * 2].ActualWidth));
    }

    private List<double> CaptureRowWeights(int count)
    {
        return NormalizePaneWeights(
            Enumerable.Range(0, count)
                .Select(index => TerminalSurface.RowDefinitions[index * 2].ActualHeight));
    }

    private void ApplyColumnWeights(IReadOnlyList<double> weights)
    {
        for (var index = 0; index < weights.Count; index++)
        {
            TerminalSurface.ColumnDefinitions[index * 2].Width =
                new GridLength(weights[index], GridUnitType.Star);
        }
    }

    private void ApplyRowWeights(IReadOnlyList<double> weights)
    {
        for (var index = 0; index < weights.Count; index++)
        {
            TerminalSurface.RowDefinitions[index * 2].Height =
                new GridLength(weights[index], GridUnitType.Star);
        }
    }

    private static IReadOnlyList<double> ResolvePaneWeights(
        IReadOnlyList<double>? savedWeights,
        int count)
    {
        return savedWeights?.Count == count &&
               savedWeights.All(weight => double.IsFinite(weight) && weight > 0)
            ? savedWeights
            : Enumerable.Repeat(1d, count).ToArray();
    }

    private static List<double> NormalizePaneWeights(IEnumerable<double> weights)
    {
        var captured = weights
            .Select(weight => double.IsFinite(weight) && weight > 0 ? weight : 1)
            .ToArray();
        var total = captured.Sum();
        return total > 0
            ? captured.Select(weight => weight / total).ToList()
            : Enumerable.Repeat(1d / Math.Max(1, captured.Length), captured.Length).ToList();
    }
}
