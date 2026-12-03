using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DoubaoTranslateCore;

namespace DoubaoTranslate.Controls;

/// <summary>源语言 → 目标语言选择栏，对应 Mac 版的 LanguageSelectionBar。</summary>
public partial class LanguageSelectionBar : UserControl
{
    private readonly AppModel model = AppModel.Shared;

    public LanguageSelectionBar()
    {
        InitializeComponent();
        DataContext = model;
        model.PropertyChanged += OnModelPropertyChanged;
        UpdateLabels();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.SourceDisplayName) or nameof(AppModel.TargetDisplayName) or
            nameof(AppModel.SourceLanguageCode))
        {
            UpdateLabels();
        }
    }

    private void UpdateLabels()
    {
        sourceLabel.Text = model.SourceDisplayName;
        sourceSubtitle.Visibility = model.SourceLanguageCode is null ? Visibility.Visible : Visibility.Collapsed;
        targetLabel.Text = model.TargetDisplayName;
    }

    private void OnSourceClicked(object sender, RoutedEventArgs e)
    {
        var menu = CreateMenu();
        menu.Items.Add(CreateCheckItem("自动检测", model.SourceLanguageCode is null, () => model.SelectSourceLanguage(null)));
        menu.Items.Add(new Separator());
        foreach (var language in model.Languages)
        {
            var code = language.Code;
            menu.Items.Add(CreateCheckItem(
                language.DetailLabel,
                model.SourceLanguageCode == code,
                () => model.SelectSourceLanguage(code)));
        }
        Show(menu, sourceButton);
    }

    private void OnTargetClicked(object sender, RoutedEventArgs e)
    {
        var menu = CreateMenu();
        foreach (var language in model.Languages)
        {
            var code = language.Code;
            menu.Items.Add(CreateCheckItem(
                language.DetailLabel,
                model.TargetLanguageCode == code,
                () => model.SelectTargetLanguage(code)));
        }
        Show(menu, targetButton);
    }

    private ContextMenu CreateMenu()
    {
        var menu = new ContextMenu
        {
            Style = (Style)FindResource("AppContextMenuStyle"),
            MaxHeight = 460,
            Placement = PlacementMode.Bottom,
        };
        return menu;
    }

    private MenuItem CreateCheckItem(string title, bool isSelected, Action onClick)
    {
        var check = Icons.Glyph(Icons.CheckMark, 11);
        check.Visibility = isSelected ? Visibility.Visible : Visibility.Hidden;
        var label = new TextBlock { Text = title, Margin = new Thickness(6, 0, 0, 0) };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(check);
        header.Children.Add(label);
        var item = new MenuItem
        {
            Header = header,
            Style = (Style)FindResource("AppMenuItemStyle"),
        };
        item.Click += (_, _) => onClick();
        return item;
    }

    private static void Show(ContextMenu menu, UIElement target)
    {
        menu.PlacementTarget = target;
        menu.IsOpen = true;
    }
}
