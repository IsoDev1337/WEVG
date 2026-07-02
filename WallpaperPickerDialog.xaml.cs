using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using WEVG.WallpaperEngine;

namespace WEVG;

/// <summary>
/// Visual wallpaper picker: a searchable, thumbnailed list of every installed
/// wallpaper, so the user never has to browse numbered Workshop folders.
/// </summary>
public partial class WallpaperPickerDialog : Window
{
    private readonly List<WallpaperInfo> _all;
    public WallpaperInfo? Selected { get; private set; }

    public WallpaperPickerDialog(List<WallpaperInfo> wallpapers)
    {
        InitializeComponent();
        _all = wallpapers;
        List.ItemsSource = _all;
        List.SelectedItem = _all.FirstOrDefault();
        UpdateCount(_all.Count);
        Loaded += (_, _) => SearchBox.Focus();
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        string q = SearchBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? _all
            : _all.Where(w => w.Title.Contains(q, System.StringComparison.OrdinalIgnoreCase)).ToList();
        List.ItemsSource = filtered;
        if (List.SelectedItem == null) List.SelectedItem = filtered.FirstOrDefault();
        UpdateCount(filtered.Count);
    }

    private void UpdateCount(int n) => CountText.Text = n == 1 ? "1 wallpaper" : $"{n} wallpapers";

    private void List_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (List.SelectedItem != null) Confirm();
    }

    private void Select_Click(object sender, RoutedEventArgs e) => Confirm();

    private void Confirm()
    {
        if (List.SelectedItem is WallpaperInfo info)
        {
            Selected = info;
            DialogResult = true;
        }
    }

    private void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Wallpaper Engine project|project.json",
            Title = "Select the wallpaper's project.json"
        };
        if (dlg.ShowDialog() == true)
        {
            Selected = WallpaperEngineLocator.ReadProjectInfo(dlg.FileName);
            DialogResult = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}

/// <summary>Loads a preview image path into a small, memory-light thumbnail.</summary>
public sealed class PathToThumbnailConverter : IValueConverter
{
    public object? Convert(object value, System.Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string path || string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;   // don't lock the file
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.DecodePixelWidth = 160;                    // downscale: only a thumbnail is needed
            bmp.UriSource = new System.Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    public object ConvertBack(object value, System.Type targetType, object parameter, CultureInfo culture)
        => throw new System.NotSupportedException();
}
