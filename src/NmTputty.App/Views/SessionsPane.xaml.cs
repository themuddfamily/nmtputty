using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using NmTputty.App.ViewModels;

namespace NmTputty.App.Views;

public partial class SessionsPane : UserControl, IDisposable
{
    private readonly ObservableCollection<TerminalSessionViewModel> _sessions;
    private readonly ListCollectionView _view;
    private readonly Action<TerminalSessionViewModel> _switch;
    private readonly HashSet<TerminalSessionViewModel> _subscribed = [];
    private bool _closed;

    public SessionsPane(ObservableCollection<TerminalSessionViewModel> sessions, Action<TerminalSessionViewModel> switchSession)
    {
        _sessions = sessions;
        _switch = switchSession;
        InitializeComponent();
        _view = new ListCollectionView(sessions) { Filter = Matches };
        SessionList.ItemsSource = _view;
        _sessions.CollectionChanged += Sessions_Changed;
        SubscribeSessions();
        Loaded += (_, _) => FilterText.Focus();
        Refresh();
    }

    public void FocusSearch() => FilterText.Focus();

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _sessions.CollectionChanged -= Sessions_Changed;
        foreach (var session in _subscribed) session.PropertyChanged -= Session_Changed;
        _subscribed.Clear();
        SessionList.ItemsSource = null;
        _view.Filter = null;
        _view.DetachFromSourceCollection();
    }

    private bool Matches(object value)
    {
        if (value is not TerminalSessionViewModel session) return false;
        var query = FilterText.Text.Trim();
        return session.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            session.Status.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            session.Profile.Host.Contains(query, StringComparison.CurrentCultureIgnoreCase);
    }

    private void Refresh()
    {
        if (_view is null || _closed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(Refresh);
            return;
        }
        _view.Refresh();
        if (SessionList.SelectedItem is null && _view.Count > 0) SessionList.SelectedIndex = 0;
        ResultText.Text = $"{_view.Count} matching session(s). Double-click or press Enter to switch.";
    }

    private void Sessions_Changed(object? sender, NotifyCollectionChangedEventArgs e)
    {
        SubscribeSessions();
        Refresh();
    }

    private void SubscribeSessions()
    {
        foreach (var session in _subscribed.Where(session => !_sessions.Contains(session)).ToArray())
        {
            session.PropertyChanged -= Session_Changed;
            _subscribed.Remove(session);
        }

        foreach (var session in _sessions)
            if (_subscribed.Add(session)) session.PropertyChanged += Session_Changed;
    }

    private void Session_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TerminalSessionViewModel.Title) or nameof(TerminalSessionViewModel.Status)) Refresh();
    }

    private void Filter_Changed(object sender, System.Windows.Controls.TextChangedEventArgs e) => Refresh();
    private void SessionList_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; Switch_Click(sender, e); }
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        if (SessionList.SelectedItem is TerminalSessionViewModel session && _sessions.Contains(session)) _switch(session);
    }
}
