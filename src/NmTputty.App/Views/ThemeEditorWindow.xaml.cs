using System.Collections.ObjectModel;
using System.Windows;
using NmTputty.App.ViewModels;
using NmTputty.Core.Models;
using NmTputty.Core.Services;

namespace NmTputty.App.Views;

public partial class ThemeEditorWindow : Window
{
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

        Palette = ThemePaletteValidator.Normalize(new ThemePalette
        {
            Window = Value("window"),
            Surface = Value("surface"),
            SurfaceAlternate = Value("surfaceAlternate"),
            Border = Value("border"),
            Text = Value("text"),
            MutedText = Value("mutedText"),
            Accent = Value("accent"),
            AccentHover = Value("accentHover"),
            Success = Value("success"),
            Warning = Value("warning"),
            Danger = Value("danger")
        });
        DialogResult = true;
    }

    private void LoadRows(ThemePalette palette)
    {
        Rows.Clear();
        Rows.Add(new PaletteRow("window", "Window background", palette.Window));
        Rows.Add(new PaletteRow("surface", "Surface", palette.Surface));
        Rows.Add(new PaletteRow("surfaceAlternate", "Alternate surface", palette.SurfaceAlternate));
        Rows.Add(new PaletteRow("border", "Borders", palette.Border));
        Rows.Add(new PaletteRow("text", "Primary text", palette.Text));
        Rows.Add(new PaletteRow("mutedText", "Muted text", palette.MutedText));
        Rows.Add(new PaletteRow("accent", "Accent", palette.Accent));
        Rows.Add(new PaletteRow("accentHover", "Accent hover", palette.AccentHover));
        Rows.Add(new PaletteRow("success", "Connected / success", palette.Success));
        Rows.Add(new PaletteRow("warning", "Reconnect / warning", palette.Warning));
        Rows.Add(new PaletteRow("danger", "Danger", palette.Danger));
    }

    private string Value(string key)
    {
        return Rows.Single(row => row.Key == key).Color;
    }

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
