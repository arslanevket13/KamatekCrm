using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KamatekCrm.Converters;
using Microsoft.Win32;

namespace KamatekCrm.Components;

public partial class LogoUploadControl : UserControl
{
    private static readonly string[] AllowedExtensions = { ".png", ".jpg", ".jpeg", ".webp" };

    public static readonly DependencyProperty LogoPathProperty = DependencyProperty.Register(
        nameof(LogoPath), typeof(string), typeof(LogoUploadControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnVisualStatePropertyChanged));

    public static readonly DependencyProperty FallbackLogoPathProperty = DependencyProperty.Register(
        nameof(FallbackLogoPath), typeof(string), typeof(LogoUploadControl),
        new PropertyMetadata(null, OnVisualStatePropertyChanged));

    public static readonly DependencyProperty DisplayNameProperty = DependencyProperty.Register(
        nameof(DisplayName), typeof(string), typeof(LogoUploadControl),
        new PropertyMetadata(null, OnVisualStatePropertyChanged));

    public static readonly DependencyProperty InheritedBadgeTextProperty = DependencyProperty.Register(
        nameof(InheritedBadgeText), typeof(string), typeof(LogoUploadControl),
        new PropertyMetadata("Marka logosu", OnVisualStatePropertyChanged));

    public static readonly DependencyProperty PreviewSizeProperty = DependencyProperty.Register(
        nameof(PreviewSize), typeof(double), typeof(LogoUploadControl),
        new PropertyMetadata(52d));

    public static readonly DependencyProperty TitleTextProperty = DependencyProperty.Register(
        nameof(TitleText), typeof(string), typeof(LogoUploadControl),
        new PropertyMetadata("Logo"));

    public static readonly DependencyProperty SubtitleTextProperty = DependencyProperty.Register(
        nameof(SubtitleText), typeof(string), typeof(LogoUploadControl),
        new PropertyMetadata("Sürükle-bırak veya seç (.png, .jpg, .webp)"));

    public static readonly DependencyProperty FileSelectedCommandProperty = DependencyProperty.Register(
        nameof(FileSelectedCommand), typeof(ICommand), typeof(LogoUploadControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty RemoveCommandProperty = DependencyProperty.Register(
        nameof(RemoveCommand), typeof(ICommand), typeof(LogoUploadControl),
        new PropertyMetadata(null));

    private static readonly DependencyPropertyKey EffectivePreviewImagePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectivePreviewImage), typeof(BitmapImage), typeof(LogoUploadControl),
        new PropertyMetadata(null));

    public static readonly DependencyProperty EffectivePreviewImageProperty = EffectivePreviewImagePropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey MonogramTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(MonogramText), typeof(string), typeof(LogoUploadControl),
        new PropertyMetadata("?"));

    public static readonly DependencyProperty MonogramTextProperty = MonogramTextPropertyKey.DependencyProperty;

    public string? LogoPath
    {
        get => (string?)GetValue(LogoPathProperty);
        set => SetValue(LogoPathProperty, value);
    }

    public string? FallbackLogoPath
    {
        get => (string?)GetValue(FallbackLogoPathProperty);
        set => SetValue(FallbackLogoPathProperty, value);
    }

    public string? DisplayName
    {
        get => (string?)GetValue(DisplayNameProperty);
        set => SetValue(DisplayNameProperty, value);
    }

    public string? InheritedBadgeText
    {
        get => (string?)GetValue(InheritedBadgeTextProperty);
        set => SetValue(InheritedBadgeTextProperty, value);
    }

    public double PreviewSize
    {
        get => (double)GetValue(PreviewSizeProperty);
        set => SetValue(PreviewSizeProperty, value);
    }

    public string TitleText
    {
        get => (string)GetValue(TitleTextProperty);
        set => SetValue(TitleTextProperty, value);
    }

    public string SubtitleText
    {
        get => (string)GetValue(SubtitleTextProperty);
        set => SetValue(SubtitleTextProperty, value);
    }

    public ICommand? FileSelectedCommand
    {
        get => (ICommand?)GetValue(FileSelectedCommandProperty);
        set => SetValue(FileSelectedCommandProperty, value);
    }

    public ICommand? RemoveCommand
    {
        get => (ICommand?)GetValue(RemoveCommandProperty);
        set => SetValue(RemoveCommandProperty, value);
    }

    public BitmapImage? EffectivePreviewImage
    {
        get => (BitmapImage?)GetValue(EffectivePreviewImageProperty);
        private set => SetValue(EffectivePreviewImagePropertyKey, value);
    }

    public string MonogramText
    {
        get => (string)GetValue(MonogramTextProperty);
        private set => SetValue(MonogramTextPropertyKey, value);
    }

    public LogoUploadControl()
    {
        InitializeComponent();
        RefreshPreview();
    }

    private static void OnVisualStatePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LogoUploadControl control)
        {
            control.RefreshPreview();
        }
    }

    private void RefreshPreview()
    {
        MonogramText = MonogramConverter.BuildMonogram(DisplayName);

        var ownImage = LogoPathToImageSourceConverter.LoadBitmap(LogoPath, 128);
        var fallbackImage = ownImage is null ? LogoPathToImageSourceConverter.LoadBitmap(FallbackLogoPath, 128) : null;

        EffectivePreviewImage = ownImage ?? fallbackImage;

        if (MonogramTextBlock is not null)
        {
            MonogramTextBlock.Visibility = EffectivePreviewImage is null ? Visibility.Visible : Visibility.Collapsed;
        }

        if (RemoveButton is not null)
        {
            RemoveButton.Visibility = !string.IsNullOrWhiteSpace(LogoPath) ? Visibility.Visible : Visibility.Collapsed;
        }

        if (InheritedBadge is not null)
        {
            var isInherited = string.IsNullOrWhiteSpace(LogoPath) && fallbackImage is not null && !string.IsNullOrWhiteSpace(InheritedBadgeText);
            InheritedBadge.Visibility = isInherited ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OnDropZoneClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && FindParentButton(dep) is not null)
            return;

        OpenFilePicker();
    }

    private void OnBrowseButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        OpenFilePicker();
    }

    private void OnRemoveButtonClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (RemoveCommand is not null && RemoveCommand.CanExecute(null))
        {
            RemoveCommand.Execute(null);
        }
        else
        {
            LogoPath = null;
        }
    }

    private void OpenFilePicker()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Logo Görseli Seç",
            Filter = "Logo Görselleri (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName))
        {
            DeliverSelectedFile(dialog.FileName);
        }
    }

    private void OnControlDragOver(object sender, DragEventArgs e)
    {
        var file = ExtractValidImageFile(e.Data);
        if (file is not null)
        {
            e.Effects = DragDropEffects.Copy;
            DropZoneBorder.SetResourceReference(Border.BorderBrushProperty, "ThemePrimary");
            DropZoneBorder.BorderThickness = new Thickness(1.5);
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnControlDragLeave(object sender, DragEventArgs e)
    {
        ResetDropHighlight();
    }

    private void OnControlDrop(object sender, DragEventArgs e)
    {
        ResetDropHighlight();
        var file = ExtractValidImageFile(e.Data);
        if (file is not null)
        {
            DeliverSelectedFile(file);
        }
        e.Handled = true;
    }

    private void ResetDropHighlight()
    {
        DropZoneBorder.SetResourceReference(Border.BorderBrushProperty, "DsDividerBrush");
        DropZoneBorder.BorderThickness = new Thickness(1);
    }

    private void DeliverSelectedFile(string filePath)
    {
        if (FileSelectedCommand is not null && FileSelectedCommand.CanExecute(filePath))
        {
            FileSelectedCommand.Execute(filePath);
        }
        else
        {
            LogoPath = filePath;
        }
    }

    private static string? ExtractValidImageFile(IDataObject data)
    {
        if (!data.GetDataPresent(DataFormats.FileDrop))
            return null;

        if (data.GetData(DataFormats.FileDrop) is not string[] files || files.Length == 0)
            return null;

        foreach (var file in files)
        {
            if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
                continue;
            var ext = Path.GetExtension(file);
            if (AllowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                return file;
        }

        return null;
    }

    private static Button? FindParentButton(DependencyObject current)
    {
        while (current is not null)
        {
            if (current is Button btn)
                return btn;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
