using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Soyka;

/// <summary>Небольшое окно для создания и правки заметки к странице.</summary>
public sealed class NoteEditWindow : Window
{
    private readonly TextBox _titleBox;
    private readonly TextBox _bodyBox;

    public string NoteTitle => _titleBox.Text.Trim();
    public string NoteBody => _bodyBox.Text.Trim();

    public NoteEditWindow(string url, string title = "", string body = "", long id = 0)
    {
        Title = id > 0 ? "Заметка" : "Новая заметка";
        Width = 540;
        Height = 440;
        MinWidth = 360;
        MinHeight = 280;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF3, 0xF3));
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 13;
        Foreground = new SolidColorBrush(Color.FromRgb(0x1B, 0x1B, 0x1F));
        ShowInTaskbar = false;

        var panel = new StackPanel { Margin = new Thickness(18) };

        panel.Children.Add(new TextBlock
        {
            Text = "ЗАГОЛОВОК",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x90, 0x99)),
            Margin = new Thickness(2, 0, 0, 6),
        });

        _titleBox = new TextBox
        {
            Text = title,
            Padding = new Thickness(8, 6, 8, 6),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0xDA, 0xE0)),
            BorderThickness = new Thickness(1),
            Background = Brushes.White,
        };
        panel.Children.Add(_titleBox);

        if (!string.IsNullOrWhiteSpace(url))
        {
            panel.Children.Add(new TextBlock
            {
                Text = url,
                Foreground = new SolidColorBrush(Color.FromRgb(0x5F, 0x63, 0x68)),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(2, 6, 0, 0),
                ToolTip = url,
            });
        }

        panel.Children.Add(new TextBlock
        {
            Text = "ЗАМЕТКА",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromRgb(0x8B, 0x90, 0x99)),
            Margin = new Thickness(2, 14, 0, 6),
        });

        _bodyBox = new TextBox
        {
            Text = body,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MinHeight = 170,
            Padding = new Thickness(8, 6, 8, 6),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0xDA, 0xE0)),
            BorderThickness = new Thickness(1),
            Background = Brushes.White,
        };
        panel.Children.Add(_bodyBox);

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
            Content = "Сохранить",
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
            _titleBox.Focus();
            _titleBox.SelectAll();
        };
    }
}
