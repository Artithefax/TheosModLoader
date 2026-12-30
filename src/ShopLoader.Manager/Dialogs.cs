using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ShopLoader.Manager
{
    /// <summary>Kleine Fenster für Rückfragen (Avalonia bringt keine MessageBox mit).</summary>
    public static class Dialogs
    {
        private static Window Frame(string title, out StackPanel body, out StackPanel buttons)
        {
            var w = new Window
            {
                Title = title, Width = 480, SizeToContent = SizeToContent.Height, CanResize = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = new SolidColorBrush(Color.Parse("#1E2230")),
            };
            body = new StackPanel { Spacing = 10, Margin = new Thickness(20, 18, 20, 8) };
            buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 8, 20, 18) };
            var root = new StackPanel();
            root.Children.Add(body);
            root.Children.Add(buttons);
            w.Content = root;
            return w;
        }

        private static TextBlock Text(string s) => new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap };

        public static async Task<bool> Confirm(Window owner, string title, string message, string yes = "Ja", string no = "Abbrechen")
        {
            var w = Frame(title, out var body, out var buttons);
            body.Children.Add(Text(message));
            bool result = false;
            var b1 = new Button { Content = yes, Classes = { "accent" } };
            var b2 = new Button { Content = no };
            b1.Click += (_, _) => { result = true; w.Close(); };
            b2.Click += (_, _) => w.Close();
            buttons.Children.Add(b1);
            buttons.Children.Add(b2);
            await w.ShowDialog(owner);
            return result;
        }

        public static async Task Info(Window owner, string title, string message)
        {
            var w = Frame(title, out var body, out var buttons);
            body.Children.Add(Text(message));
            var ok = new Button { Content = "OK", Classes = { "accent" } };
            ok.Click += (_, _) => w.Close();
            buttons.Children.Add(ok);
            await w.ShowDialog(owner);
        }

        public static async Task<string> Ask(Window owner, string title, string message, string value = "")
        {
            var w = Frame(title, out var body, out var buttons);
            body.Children.Add(Text(message));
            var box = new TextBox { Text = value };
            body.Children.Add(box);
            string result = null;
            var ok = new Button { Content = "OK", Classes = { "accent" } };
            var cancel = new Button { Content = "Abbrechen" };
            ok.Click += (_, _) => { result = box.Text?.Trim(); w.Close(); };
            cancel.Click += (_, _) => w.Close();
            box.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Enter) { result = box.Text?.Trim(); w.Close(); } };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            w.Opened += (_, _) => box.Focus();
            await w.ShowDialog(owner);
            return string.IsNullOrWhiteSpace(result) ? null : result;
        }
    }
}
