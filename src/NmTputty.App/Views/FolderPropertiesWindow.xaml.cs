using System.Windows;
using System.Windows.Input;
using NmTputty.Core.Models;

namespace NmTputty.App.Views;

/// <summary>A selectable folder colour tag; <see cref="ColorTag"/> drives the swatch style.</summary>
public sealed record FolderColorTagOption(FolderColorTag ColorTag, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Edits a folder's name and colour tag.</summary>
public partial class FolderPropertiesWindow : Window
{
    public FolderPropertiesWindow(string name, FolderColorTag color)
    {
        ArgumentNullException.ThrowIfNull(name);
        InitializeComponent();
        FolderNameText.Text = name;
        var options = FolderColorTags.All
            .Select(tag => new FolderColorTagOption(tag, tag == FolderColorTag.None ? "None" : tag.ToString()))
            .ToArray();
        ColorTagList.ItemsSource = options;
        ColorTagList.SelectedItem = options.Single(option => option.ColorTag == FolderColorTags.Normalize(color));
        Loaded += (_, _) =>
        {
            FolderNameText.Focus();
            FolderNameText.SelectAll();
        };
    }

    public string FolderName => FolderNameText.Text.Trim();

    public FolderColorTag ColorTag =>
        (ColorTagList.SelectedItem as FolderColorTagOption)?.ColorTag ?? FolderColorTag.None;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(FolderNameText.Text))
        {
            AppMessageBox.Show(this, "Enter a name.", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            FolderNameText.Focus();
            return;
        }

        DialogResult = true;
    }

    private void FolderNameText_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        FolderNameText.SelectAll();
    }
}
