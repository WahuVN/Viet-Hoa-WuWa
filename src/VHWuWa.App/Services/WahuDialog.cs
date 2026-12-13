using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VHWuWa.App.Services;

/// <summary>Shared localized modal; preserves MessageBoxResult contracts.</summary>
internal static class WahuDialog
{
    public static MessageBoxResult Show(string message, string title,
        MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.None,
        MessageBoxResult defaultResult = MessageBoxResult.None,
        string? acceptText = null, string? declineText = null)
    {
        var app = Application.Current;
        if (app == null)
            return MessageBox.Show(message, title, buttons, image, defaultResult);
        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => Show(message, title, buttons, image,
                defaultResult, acceptText, declineText));

        var owner = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
                    ?? app.MainWindow;
        if (owner is { IsVisible: false }) owner = null;
        var workArea = SystemParameters.WorkArea;
        var safeResult = buttons switch
        {
            MessageBoxButton.YesNo => MessageBoxResult.No,
            MessageBoxButton.YesNoCancel or MessageBoxButton.OKCancel => MessageBoxResult.Cancel,
            _ => MessageBoxResult.OK
        };
        var result = safeResult;
        var dialog = new Window
        {
            Title = title, Width = Math.Min(610, Math.Max(300, workArea.Width - 48)),
            MaxHeight = Math.Max(280, workArea.Height - 64),
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen
        };
        if (owner != null) dialog.Owner = owner;
        dialog.SetResourceReference(Window.BackgroundProperty, "Wahu.WindowBackground");
        dialog.SetResourceReference(Control.FontFamilyProperty, "WahuAppFontFamily");
        var frame = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(24) };
        frame.SetResourceReference(Border.BackgroundProperty, "Wahu.WindowBackground");
        frame.SetResourceReference(Border.BorderBrushProperty, "Wahu.Border");
        var panel = new Grid();
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        string heading = title.StartsWith("VHWuWa — ", StringComparison.Ordinal)
            ? title["VHWuWa — ".Length..] : title;
        string status = image == MessageBoxImage.Error ? "KHÔNG THỂ HOÀN TẤT"
            : image == MessageBoxImage.Warning ? "LƯU Ý"
            : buttons != MessageBoxButton.OK ? "XÁC NHẬN" : "THÔNG BÁO";
        var header = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        var eyebrow = new TextBlock { Text = status, FontSize = 12, FontWeight = FontWeights.SemiBold };
        eyebrow.SetResourceReference(TextBlock.ForegroundProperty, "Wahu.Muted");
        header.Children.Add(eyebrow);
        var headingText = new TextBlock
        {
            Text = heading, FontSize = 24, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0)
        };
        headingText.SetResourceReference(TextBlock.FontFamilyProperty, "WahuHeadingFontFamily");
        headingText.SetResourceReference(TextBlock.ForegroundProperty, "Wahu.Text");
        header.Children.Add(headingText);
        panel.Children.Add(header);

        var body = new TextBlock
        {
            Text = message, FontSize = 14, TextWrapping = TextWrapping.Wrap,
            LineHeight = 21, Padding = new Thickness(0, 0, 9, 0)
        };
        body.SetResourceReference(TextBlock.ForegroundProperty, "Wahu.Text");
        var scroll = new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(100, Math.Min(410, workArea.Height - 245)),
            Focusable = false
        };
        Grid.SetRow(scroll, 1);
        panel.Children.Add(scroll);

        var footer = new WrapPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0)
        };
        Button AddButton(string label, MessageBoxResult value, bool primary)
        {
            var button = new Button
            {
                MinWidth = 105, MinHeight = 39,
                Margin = new Thickness(8, 4, 0, 0), Padding = new Thickness(14, 8, 14, 8),
                IsDefault = defaultResult == MessageBoxResult.None ? value == safeResult : value == defaultResult
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, "WahuStandardButtonStyle");
            if (primary)
            {
                button.SetResourceReference(Control.BackgroundProperty, "Wahu.Primary");
                button.Foreground = new SolidColorBrush(Color.FromRgb(23, 35, 60));
            }
            var labelBlock = new TextBlock { Text = label, FontWeight = FontWeights.Medium };
            labelBlock.SetBinding(TextBlock.ForegroundProperty,
                new System.Windows.Data.Binding(nameof(Control.Foreground)) { Source = button });
            button.Content = labelBlock;
            System.Windows.Automation.AutomationProperties.SetName(button, label);
            button.Click += (_, _) => { result = value; dialog.Close(); };
            footer.Children.Add(button);
            return button;
        }
        if (buttons is MessageBoxButton.OKCancel or MessageBoxButton.YesNoCancel)
            AddButton("Hủy", MessageBoxResult.Cancel, false);
        if (buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel)
            AddButton(declineText ?? "Không", MessageBoxResult.No, false);
        AddButton(acceptText ?? (buttons == MessageBoxButton.OK ? "Đóng" :
            buttons == MessageBoxButton.OKCancel ? "Tiếp tục" : "Đồng ý"),
            buttons is MessageBoxButton.OK or MessageBoxButton.OKCancel ? MessageBoxResult.OK : MessageBoxResult.Yes, true);

        dialog.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            result = safeResult;
            e.Handled = true;
            dialog.Close();
        };
        Grid.SetRow(footer, 2);
        panel.Children.Add(footer);
        frame.Child = panel;
        dialog.Content = frame;
        dialog.ShowDialog();
        return result;
    }
}
