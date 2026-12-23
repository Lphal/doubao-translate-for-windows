using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using DoubaoTranslate.Native;
using DoubaoTranslateCore;

namespace DoubaoTranslate;

/// <summary>设置窗口，对应 Mac 版的 SettingsView。</summary>
public partial class SettingsWindow : Window
{
    private readonly AppModel model = AppModel.Shared;

    private bool syncing;

    public SettingsWindow()
    {
        InitializeComponent();
        DataContext = model;

        foreach (var option in GlobalShortcutOptionExtensions.AllCases)
        {
            shortcutBox.Items.Add(new ComboBoxItem { Content = option.DisplayName(), Tag = option });
        }
        richTextBox.Items.Add(new ComboBoxItem { Content = "不保留", Tag = RichTextMode.None });
        richTextBox.Items.Add(new ComboBoxItem { Content = "简单保留", Tag = RichTextMode.Simple });
        richTextBox.Items.Add(new ComboBoxItem { Content = "增强保留", Tag = RichTextMode.Enhanced });

        model.PropertyChanged += OnModelPropertyChanged;
        RefreshAll();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.SelectionTranslationEnabled):
                syncing = true;
                selectionToggle.IsChecked = model.SelectionTranslationEnabled;
                syncing = false;
                break;
            case nameof(AppModel.RichTextMode):
                syncing = true;
                SelectRichTextMode(model.RichTextMode);
                syncing = false;
                break;
            case nameof(AppModel.ShortcutOption):
                syncing = true;
                SelectShortcut(model.ShortcutOption);
                syncing = false;
                break;
            case nameof(AppModel.SelectionResultMaxLines):
            case nameof(AppModel.MainInputMaxLines):
            case nameof(AppModel.MainOutputMaxLines):
                RefreshLineLabels();
                break;
            case nameof(AppModel.SelectionBlacklist):
                RefreshBlacklist();
                break;
            case nameof(AppModel.AccountStatusLabel):
                RefreshAccount();
                break;
            case nameof(AppModel.ServiceDisplayName):
            case nameof(AppModel.TargetDisplayName):
                RefreshTranslation();
                break;
        }
    }

    private void RefreshAll()
    {
        syncing = true;
        selectionToggle.IsChecked = model.SelectionTranslationEnabled;
        SelectRichTextMode(model.RichTextMode);
        SelectShortcut(model.ShortcutOption);
        syncing = false;
        RefreshLineLabels();
        RefreshBlacklist();
        RefreshAccount();
        RefreshTranslation();
        versionLabel.Text = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";
    }

    private void SelectShortcut(GlobalShortcutOption option)
    {
        foreach (var item in shortcutBox.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is GlobalShortcutOption tagged && tagged == option)
            {
                shortcutBox.SelectedItem = item;
                return;
            }
        }
    }

    private void SelectRichTextMode(RichTextMode mode)
    {
        richTextBox.SelectedItem = richTextBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag is RichTextMode value && value == mode);
    }

    private void RefreshLineLabels()
    {
        selectionLinesLabel.Text = $"{model.SelectionResultMaxLines} 行";
        inputLinesLabel.Text = $"{model.MainInputMaxLines} 行";
        outputLinesLabel.Text = $"{model.MainOutputMaxLines} 行";
    }

    private void RefreshAccount()
    {
        accountStatusLabel.Text = model.AccountStatusLabel;
        accountButton.Content = model.IsSignedIn ? "退出登录" : "登录";
    }

    private void RefreshTranslation()
    {
        serviceLabel.Text = model.ServiceDisplayName;
        targetLanguageLabel.Text = model.TargetDisplayName;
    }

    private void RefreshBlacklist()
    {
        blacklistPanel.Children.Clear();
        blacklistEmptyLabel.Visibility = model.SelectionBlacklist.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var app in model.SelectionBlacklist)
        {
            var icon = new Image
            {
                Source = AppIcons.ForExecutable(ResolveExecutablePath(app.ProcessName)),
                Width = 18,
                Height = 18,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var name = new TextBlock { Text = app.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
            var identifier = new TextBlock
            {
                Text = app.ProcessName,
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(name);
            text.Children.Add(identifier);

            var remove = new Button
            {
                Style = (Style)FindResource("HeaderIconButtonStyle"),
                ToolTip = "从黑名单移除",
                Content = Icons.Glyph(Icons.Cancel, 10),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };

            var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(icon);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);

            var processName = app.ProcessName;
            remove.Click += (_, _) => model.RemoveBlacklistedApp(processName);
            blacklistPanel.Children.Add(row);
        }
    }

    /// <summary>黑名单只存可执行文件名；能找到对应进程时取它的真实路径以显示图标。</summary>
    private static string? ResolveExecutablePath(string processName)
    {
        var baseName = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? processName[..^4]
            : processName;
        try
        {
            foreach (var process in Process.GetProcessesByName(baseName))
            {
                using (process)
                {
                    try
                    {
                        var path = process.MainModule?.FileName;
                        if (!string.IsNullOrEmpty(path))
                        {
                            return path;
                        }
                    }
                    catch (Win32Exception)
                    {
                        // 进程受保护时读不到路径，继续看下一个。
                    }
                    catch (InvalidOperationException)
                    {
                    }
                }
            }
        }
        catch (Win32Exception)
        {
        }
        return null;
    }

    private void OnSelectionToggleChanged(object sender, RoutedEventArgs e)
    {
        if (!syncing)
        {
            model.SetSelectionTranslationEnabled(selectionToggle.IsChecked == true);
        }
    }

    private void OnRichTextModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && richTextBox.SelectedItem is ComboBoxItem { Tag: RichTextMode mode }) model.SetRichTextMode(mode);
    }

    private void OnShortcutChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!syncing && shortcutBox.SelectedItem is ComboBoxItem { Tag: GlobalShortcutOption option })
        {
            model.UpdateShortcut(option);
        }
    }

    private void OnLinesMinusClicked(object sender, RoutedEventArgs e) => ChangeLines((string)((Button)sender).Tag, -1);

    private void OnLinesPlusClicked(object sender, RoutedEventArgs e) => ChangeLines((string)((Button)sender).Tag, 1);

    private void ChangeLines(string target, int delta)
    {
        switch (target)
        {
            case "selection":
                model.UpdateSelectionResultMaxLines(model.SelectionResultMaxLines + delta);
                break;
            case "input":
                model.UpdateMainInputMaxLines(model.MainInputMaxLines + delta);
                break;
            case "output":
                model.UpdateMainOutputMaxLines(model.MainOutputMaxLines + delta);
                break;
        }
    }

    private void OnAddBlacklistClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择要加入黑名单的程序",
            Filter = "程序 (*.exe)|*.exe|所有文件 (*.*)|*.*",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Multiselect = false,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var path = dialog.FileName;
        var fallbackName = Path.GetFileNameWithoutExtension(path);
        var name = fallbackName;
        try
        {
            var description = FileVersionInfo.GetVersionInfo(path).FileDescription;
            if (!string.IsNullOrWhiteSpace(description))
            {
                name = description.Trim();
            }
        }
        catch (Exception error) when (error is Win32Exception or IOException)
        {
        }
        model.AddBlacklistedApp(Path.GetFileName(path), name);
    }

    private async void OnAccountClicked(object sender, RoutedEventArgs e)
    {
        if (model.IsSignedIn)
        {
            await model.LogoutAsync();
        }
        else
        {
            model.ShowLogin();
        }
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e) => WindowSupport.ClampToWorkArea(this);

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        model.PropertyChanged -= OnModelPropertyChanged;
    }
}
