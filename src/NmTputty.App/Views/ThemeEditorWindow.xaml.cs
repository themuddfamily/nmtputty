using System.Collections.ObjectModel;
using System.Windows;
using NmTputty.App.ViewModels;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Views;

public partial class ThemeEditorWindow : Window
{
    // Base colours first, then the semantic tokens added in schema 11.
    private static readonly PaletteToken[] Tokens =
    [
        new("window", "Window background", p => p.Window, (p, v) => p.Window = v),
        new("surface", "Surface", p => p.Surface, (p, v) => p.Surface = v),
        new("surfaceAlternate", "Alternate surface", p => p.SurfaceAlternate, (p, v) => p.SurfaceAlternate = v),
        new("border", "Borders", p => p.Border, (p, v) => p.Border = v),
        new("text", "Primary text", p => p.Text, (p, v) => p.Text = v),
        new("mutedText", "Muted text", p => p.MutedText, (p, v) => p.MutedText = v),
        new("accent", "Accent", p => p.Accent, (p, v) => p.Accent = v),
        new("accentHover", "Accent hover", p => p.AccentHover, (p, v) => p.AccentHover = v),
        new("success", "Connected / success", p => p.Success, (p, v) => p.Success = v),
        new("warning", "Reconnect / warning", p => p.Warning, (p, v) => p.Warning = v),
        new("danger", "Danger", p => p.Danger, (p, v) => p.Danger = v),
        new("onAccent", "Text on accent", p => p.OnAccent, (p, v) => p.OnAccent = v),
        new("terminalBackdrop", "Terminal backdrop", p => p.TerminalBackdrop, (p, v) => p.TerminalBackdrop = v),
        new("selection", "Selection background", p => p.Selection, (p, v) => p.Selection = v),
        new("focusRing", "Keyboard focus ring", p => p.FocusRing, (p, v) => p.FocusRing = v),
        new("hoverSurface", "Hover surface", p => p.HoverSurface, (p, v) => p.HoverSurface = v),
        new("pressedSurface", "Pressed surface", p => p.PressedSurface, (p, v) => p.PressedSurface = v),
        new("disabledText", "Disabled text", p => p.DisabledText, (p, v) => p.DisabledText = v),
        new("tabActiveIndicator", "Active tab indicator", p => p.TabActiveIndicator, (p, v) => p.TabActiveIndicator = v),
    ];

    public ThemeEditorWindow(ThemePalette source)
    {
        InitializeComponent();
        LoadRows(source);
        PaletteGrid.ItemsSource = Rows;
    }

    public ObservableCollection<PaletteRow> Rows { get; } = [];

    public ThemePalette Palette { get; private set; } = new();

    private void Defaults_Click(object sender, RoutedEventArgs e)
    {
        LoadRows(new ThemePalette());
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        PaletteGrid.CommitEdit();
        var invalid = Rows.FirstOrDefault(row => !ThemePaletteValidator.IsValidColor(row.Color));
        if (invalid is not null)
        {
            AppMessageBox.Show(
                this,
                $"{invalid.DisplayName} must use #RRGGBB or #AARRGGBB.",
                "Invalid color",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var edited = new ThemePalette();
        foreach (var token in Tokens)
        {
            token.Set(edited, Value(token.Key));
        }

        var palette = ThemePaletteValidator.Normalize(edited);
        var issues = ThemePaletteValidator.CheckContrast(palette);
        if (issues.Count > 0)
        {
            var details = string.Join(
                Environment.NewLine,
                issues.Select(issue => "• " + issue.Describe()));
            var choice = AppMessageBox.Show(
                this,
                "Some text may be hard to read:" + Environment.NewLine +
                details + Environment.NewLine + Environment.NewLine +
                "Until the colors are adjusted, NMT PuTTY substitutes a " +
                "readable text color when drawing. Save this palette anyway?",
                "Low contrast",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (choice != MessageBoxResult.Yes)
            {
                return;
            }
        }

        Palette = palette;
        DialogResult = true;
    }

    private void LoadRows(ThemePalette palette)
    {
        Rows.Clear();
        foreach (var token in Tokens)
        {
            Rows.Add(new PaletteRow(token.Key, token.DisplayName, token.Get(palette)));
        }
    }

    private string Value(string key)
    {
        return Rows.Single(row => row.Key == key).Color;
    }

    private sealed record PaletteToken(
        string Key,
        string DisplayName,
        Func<ThemePalette, string> Get,
        Action<ThemePalette, string> Set);

    public sealed class PaletteRow : ObservableObject
    {
        private string _color;

        public PaletteRow(string key, string displayName, string color)
        {
            Key = key;
            DisplayName = displayName;
            _color = color;
        }

        public string Key { get; }

        public string DisplayName { get; }

        public string Color
        {
            get => _color;
            set => SetProperty(ref _color, value);
        }
    }
}
