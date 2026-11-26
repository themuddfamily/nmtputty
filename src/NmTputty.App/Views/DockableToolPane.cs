using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using NmTputty.Core.Models;

namespace NmTputty.App.Views;

/// <summary>Reparents WPF-only tool content; native terminal hosts never enter a floating tool window.</summary>
public sealed class DockableToolPane : IDisposable
{
    private readonly Window _owner;
    private readonly string _title;
    private readonly Action<ToolPanePreferences> _change;
    private readonly Border _frame;
    private readonly Button _edge;
    private readonly DispatcherTimer _hideTimer;
    private Window? _floating;
    private bool _applying;
    private bool _disposed;
    private Point? _dragStart;
    public Grid View { get; } = new();
    public ToolPanePreferences State { get; private set; } = new();
    public bool IsAutoHideCollapsed { get; private set; }
    public bool IsFloatingWindowActive => _floating?.IsActive == true;
    public event Action<IInputElement>? ApplicationFocusChanged;
    public event Action? LayoutChanged;

    public DockableToolPane(Window owner, string title, FrameworkElement body, Action<ToolPanePreferences> change, bool bottomAllowed = true)
    {
        _owner = owner; _title = title; _change = change;
        var panel = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(5) };
        var options = new Button { Content = "⋯", ToolTip = $"Dock, pin or float {title}", Padding = new Thickness(8, 2, 8, 2) };
        System.Windows.Automation.AutomationProperties.SetName(options, $"{title} pane options");
        DockPanel.SetDock(options, Dock.Right);
        header.Children.Add(options);
        var pin = new Button { Content = "Pin", ToolTip = "Toggle pin / auto-hide", Padding = new Thickness(5, 2, 5, 2) };
        System.Windows.Automation.AutomationProperties.SetName(pin, $"Pin or auto-hide {title}");
        DockPanel.SetDock(pin, Dock.Right);
        header.Children.Add(pin);
        pin.Click += (_, _) => _change(State with { Mode = State.Mode == ToolPaneMode.AutoHide ? ToolPaneMode.Pinned : ToolPaneMode.AutoHide });
        header.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(5, 0, 5, 0) });
        var menu = new ContextMenu();
        Add("Dock left", () => _change(State with { Mode = ToolPaneMode.Pinned, Dock = ToolPaneDock.Left }));
        Add("Dock right", () => _change(State with { Mode = ToolPaneMode.Pinned, Dock = ToolPaneDock.Right }));
        if (bottomAllowed) Add("Dock bottom", () => _change(State with { Mode = ToolPaneMode.Pinned, Dock = ToolPaneDock.Bottom }));
        Add("Pin", () => _change(State with { Mode = ToolPaneMode.Pinned }));
        Add("Auto-hide", () => _change(State with { Mode = ToolPaneMode.AutoHide }));
        Add("Float", () => _change(State with { Mode = ToolPaneMode.Floating }));
        Add("Hide", () => _change(State with { IsVisible = false }));
        options.Click += (_, _) => { menu.PlacementTarget = options; menu.IsOpen = true; };
        header.ContextMenu = menu;
        header.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && !IsButton(source)) _dragStart = e.GetPosition(header);
        };
        header.PreviewMouseLeftButtonUp += (_, _) => _dragStart = null;
        header.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _dragStart is not Point start || State.Mode == ToolPaneMode.Floating) return;
            var position = e.GetPosition(header);
            if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            _dragStart = null;
            _change(State with { Mode = ToolPaneMode.Floating });
        };
        DockPanel.SetDock(header, Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(body);
        _frame = new Border { Child = panel, BorderThickness = new Thickness(1) };
        _frame.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _edge = new Button { Content = title, ToolTip = $"Show {title}", Padding = new Thickness(4) };
        System.Windows.Automation.AutomationProperties.SetName(_edge, $"Show auto-hidden {title}");
        _edge.Click += (_, _) =>
        {
            Expand();
            _frame.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        };
        _edge.MouseEnter += (_, _) => Expand();
        View.Children.Add(_frame);
        View.Children.Add(_edge);
        _hideTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) =>
        {
            if (State.Mode == ToolPaneMode.AutoHide && !IsAutoHideCollapsed && !View.IsMouseOver && !View.IsKeyboardFocusWithin && !menu.IsOpen)
            { IsAutoHideCollapsed = true; Render(); }
        }, owner.Dispatcher);
        View.Loaded += (_, _) => Apply(State);
        owner.Closed += Owner_Closed;

        void Add(string label, Action action)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
    }

    public void Apply(ToolPanePreferences state)
    {
        if (_disposed) return;
        _applying = true;
        try
        {
            State = ToolPanePreferences.Normalize(state);
            IsAutoHideCollapsed = State.Mode == ToolPaneMode.AutoHide;
            if (_floating is not null && (!State.IsVisible || State.Mode != ToolPaneMode.Floating))
            {
                var window = _floating;
                _floating = null;
                window.Content = null;
                View.Children.Add(_frame);
                window.Close();
            }
            if (State.IsVisible && State.Mode == ToolPaneMode.Floating && _floating is null && _owner.IsLoaded)
            {
                View.Children.Remove(_frame);
                var window = new Window
                {
                    Owner = _owner,
                    Title = _title,
                    Content = _frame,
                    Width = State.Width,
                    Height = State.Height,
                    MinWidth = 220,
                    MinHeight = 180,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Style = (Style)_owner.FindResource("AppWindowStyle")
                };
                _floating = window;
                window.SizeChanged += (_, _) => State = State with { Width = window.ActualWidth, Height = window.ActualHeight };
                window.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
                {
                    if (e.NewFocus is not null) ApplicationFocusChanged?.Invoke(e.NewFocus);
                }));
                window.Closing += Floating_Closing;
                window.Show();
            }
            Render();
        }
        finally { _applying = false; }
    }

    private void Floating_Closing(object? sender, CancelEventArgs e)
    {
        if (_applying || _disposed || sender is not Window window) return;
        e.Cancel = true;
        _change(State with { IsVisible = false, Width = window.ActualWidth, Height = window.ActualHeight });
    }

    public void FocusPane()
    {
        Expand();
        _floating?.Activate();
        _frame.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void Expand()
    {
        if (State.Mode != ToolPaneMode.AutoHide || !IsAutoHideCollapsed) return;
        IsAutoHideCollapsed = false;
        Render();
    }

    private void Render()
    {
        View.Visibility = State.IsVisible && State.Mode != ToolPaneMode.Floating ? Visibility.Visible : Visibility.Collapsed;
        _edge.Visibility = IsAutoHideCollapsed ? Visibility.Visible : Visibility.Collapsed;
        _frame.Visibility = IsAutoHideCollapsed ? Visibility.Collapsed : Visibility.Visible;
        LayoutChanged?.Invoke();
    }

    private static bool IsButton(DependencyObject source)
    {
        for (var current = source; current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
            if (current is ButtonBase) return true;
        return false;
    }

    private void Owner_Closed(object? sender, EventArgs e) => Dispose();
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _hideTimer.Stop();
        _owner.Closed -= Owner_Closed;
        _floating?.Close();
        _floating = null;
    }
}
