using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Soyka;

/// <summary>Небольшое окно для ввода одной строки (например, имени рабочего пространства).</summary>
public sealed class TextPromptWindow : Window
{
    private readonly TextBox _box;

    public string Value => _box.Text.Trim();

    public TextPromptWindow(string title, string label, string initial = "", string confirm = "Сохранить")
    {
        Title = title;
        Width = 420;
        Height = 190;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3));
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        Foreground = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x90, 0x99)),
            Margin = new Thickness(2, 0, 0, 6),
        });

        _box = new TextBox
        {
            Text = initial,
            Padding = new Thickness(8, 6, 8, 6),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0xDA, 0xE0)),
            BorderThickness = new Thickness(1),
            Background = Brushes.White,
            MaxLength = 60,
        };
        panel.Children.Add(_box);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
        };

        var cancel = new Button
        {
            Content = "Отмена",
            Padding = new Thickness(16, 7, 16, 7),
            IsCancel = true,
            Background = new SolidColorBrush(Color.FromRgb(0xF2, 0xF3, 0xF5)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0xDA, 0xE0)),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        cancel.Click += (_, _) => DialogResult = false;

        var save = new Button
        {
            Content = confirm,
            Padding = new Thickness(16, 7, 16, 7),
            Margin = new Thickness(8, 0, 0, 0),
            IsDefault = true,
            Background = new SolidColorBrush(Color.FromRgb(0xE7, 0xF0, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xB6, 0xCE, 0xFA)),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand,
        };
        save.Click += (_, _) => DialogResult = true;

        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        panel.Children.Add(buttons);

        Content = panel;
        Loaded += (_, _) =>
        {
            _box.Focus();
            _box.SelectAll();
        };
    }
}
