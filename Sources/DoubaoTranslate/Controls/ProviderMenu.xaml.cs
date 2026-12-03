using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using DoubaoTranslateCore;

namespace DoubaoTranslate.Controls;

/// <summary>翻译服务下拉菜单，对应 Mac 版的 ProviderMenu。</summary>
public partial class ProviderMenu : UserControl
{
    private readonly AppModel model = AppModel.Shared;

    private readonly List<(TranslationService Service, TextBlock Check)> rows = new();

    public ProviderMenu()
    {
        InitializeComponent();
        DataContext = model;

        foreach (var service in TranslationServiceExtensions.AllCases)
        {
            var check = Icons.Glyph(Icons.CheckMark, 11);
            check.Visibility = Visibility.Collapsed;
            check.Margin = new Thickness(4, 0, 0, 0);

            var badge = new ProviderBadge
            {
                Service = service,
                Width = 16,
                Height = 16,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var name = new TextBlock
            {
                Text = service.DisplayName(),
                FontSize = 13,
                Foreground = (Brush)FindResource("TextPrimaryBrush"),
                Margin = new Thickness(7, 0, 4, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var layout = new Grid();
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.Children.Add(badge);
            Grid.SetColumn(name, 1);
            layout.Children.Add(name);
            Grid.SetColumn(check, 2);
            layout.Children.Add(check);

            var row = new Button
            {
                Style = (Style)FindResource("ProviderMenuRowStyle"),
                Content = layout,
            };
            var target = service;
            row.Click += (_, _) =>
            {
                model.SelectService(target);
                popup.IsOpen = false;
            };
            rowsPanel.Children.Add(row);
            rows.Add((service, check));
        }

        model.PropertyChanged += OnModelPropertyChanged;
        UpdateSelection();
    }

    private void OnToggleChanged(object sender, RoutedEventArgs e)
    {
        popup.IsOpen = toggle.IsChecked == true;
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        toggle.IsChecked = false;
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.ServiceDisplayName))
        {
            UpdateSelection();
        }
    }

    private void UpdateSelection()
    {
        badge.Service = model.Service;
        nameLabel.Text = model.ServiceDisplayName;
        foreach (var (service, check) in rows)
        {
            check.Visibility = service == model.Service ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
