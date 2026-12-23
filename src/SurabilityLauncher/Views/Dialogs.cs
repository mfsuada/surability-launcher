using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace SurabilityLauncher.Views;

/// <summary>Small code-built dialogs (confirm with details, info, text prompt).</summary>
public static class Dialogs
{
    private static Window Shell(string title, double width) => new()
    {
        Title = title,
        Width = width,
        SizeToContent = SizeToContent.Height,
        MaxHeight = 760,
        CanResize = true,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        ShowInTaskbar = false,
        Icon = null,
    };

    public static async Task<bool> ConfirmAsync(Window owner, string title, string message, string? details, string okText, string? cancelText, bool danger,
        bool cancelIsDefault)
    {
        var win = Shell(title, details == null ? 480 : 760);
        var result = false;
        var ok = new Button { Content = okText, MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add(danger ? "danger" : "accent");
        if (danger) ok.Background = new SolidColorBrush(Color.Parse("#B42318"));
        ok.Click += (_, _) => { result = true; win.Close(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (cancelText != null)
        {
            var cancel = new Button { Content = cancelText, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = true };
            cancel.Click += (_, _) => win.Close();
            if (cancelIsDefault)
            {
                cancel.IsDefault = true;
                cancel.Classes.Add("accent");
                win.Opened += (_, _) => cancel.Focus();
            }
            buttons.Children.Add(cancel);
        }
        buttons.Children.Add(ok);

        var panel = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        buttons.Margin = new Thickness(0, 14, 0, 0);
        panel.Children.Add(buttons);
        var msg = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        DockPanel.SetDock(msg, Dock.Top);
        panel.Children.Add(msg);
        if (details != null)
        {
            var text = new SelectableTextBlock { Text = details, TextWrapping = TextWrapping.Wrap };
            text.Classes.Add("mono");
            panel.Children.Add(new Border
            {
                Margin = new Thickness(0, 10, 0, 0),
                Background = new SolidColorBrush(Color.Parse("#11151F")),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Child = new ScrollViewer { Content = text, MaxHeight = 520 },
            });
        }
        win.Content = panel;
        await win.ShowDialog(owner);
        return result;
    }

    /// <summary>The first button is the accent one, the last one is the cancel button (Esc).</summary>
    public static async Task<int> ChoiceAsync(Window owner, string title, string message, string? details, IReadOnlyList<string> buttons)
    {
        var win = Shell(title, details == null ? 520 : 760);
        var result = -1;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        for (var i = 0; i < buttons.Count; i++)
        {
            var index = i;
            var b = new Button { Content = buttons[i], MinWidth = 100, HorizontalContentAlignment = HorizontalAlignment.Center, IsCancel = i == buttons.Count - 1 };
            if (i == 0) b.Classes.Add("accent");
            b.Click += (_, _) => { result = index; win.Close(); };
            row.Children.Add(b);
        }
        var panel = new DockPanel { Margin = new Thickness(18) };
        DockPanel.SetDock(row, Dock.Bottom);
        panel.Children.Add(row);
        var msg = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14 };
        DockPanel.SetDock(msg, Dock.Top);
        panel.Children.Add(msg);
        if (details != null)
        {
            var text = new SelectableTextBlock { Text = details, TextWrapping = TextWrapping.Wrap };
            text.Classes.Add("mono");
            panel.Children.Add(new Border
            {
                Margin = new Thickness(0, 10, 0, 0),
                Background = new SolidColorBrush(Color.Parse("#11151F")),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10),
                Child = new ScrollViewer { Content = text, MaxHeight = 360 },
            });
        }
        win.Content = panel;
        await win.ShowDialog(owner);
        return result;
    }

    public static async Task<string?> PromptAsync(Window owner, string title, string message, string initial, bool secret)
    {
        var win = Shell(title, 520);
        string? result = null;
        var box = new TextBox { Text = initial, PasswordChar = secret ? '•' : default, Margin = new Thickness(0, 10, 0, 0) };
        var ok = new Button { Content = "OK", MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        ok.Click += (_, _) => { result = box.Text; win.Close(); };
        var cancel = new Button { Content = "Batal", MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => win.Close();
        win.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap },
                box,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 14, 0, 0), Children = { cancel, ok },
                },
            },
        };
        win.Opened += (_, _) => box.Focus();
        await win.ShowDialog(owner);
        return result;
    }
}
