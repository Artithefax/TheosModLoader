using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using ShopLoader.Manager.Core;

namespace ShopLoader.Manager
{
    /// <summary>Einstellungen einer Mod bearbeiten (BepInEx .cfg oder ShopLoader config.json), im Code aufgebaut.</summary>
    public sealed class ConfigWindow : Window
    {
        private readonly List<ConfigFile> _files;
        private readonly TextBlock _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#E0A84A")) };
        public bool Saved { get; private set; }

        public ConfigWindow(string modName, List<ConfigFile> files, bool gameRunning)
        {
            _files = files;
            Title = "Einstellungen: " + modName;
            Width = 760; Height = 640; MinWidth = 560; MinHeight = 400;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = new SolidColorBrush(Color.Parse("#161925"));

            var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
            var head = new StackPanel { Margin = new Thickness(18, 14, 18, 6), Spacing = 4 };
            head.Children.Add(new TextBlock { Text = modName, FontSize = 18, FontWeight = FontWeight.SemiBold });
            head.Children.Add(new TextBlock
            {
                Text = (gameRunning ? "Das Spiel läuft gerade. " : "") + "Änderungen gelten beim nächsten Spielstart. Vor dem Speichern wird die alte Datei als .bak gesichert.",
                Classes = { "muted" }, TextWrapping = TextWrapping.Wrap, FontSize = 12,
            });
            grid.Children.Add(head);

            Control content;
            if (files.Count == 1) content = Page(files[0]);
            else
            {
                var tabs = new TabControl();
                foreach (var f in files) tabs.Items.Add(new TabItem { Header = f.Title, Content = Page(f) });
                content = tabs;
            }
            Grid.SetRow(content, 1);
            grid.Children.Add(content);

            var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(18, 8, 18, 14) };
            bottom.Children.Add(_status);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var open = new Button { Content = "Datei öffnen" };
            open.Click += (_, _) =>
            {
                foreach (var f in files) try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(f.Path) { UseShellExecute = true }); } catch { }
            };
            var save = new Button { Content = "Speichern", Classes = { "accent" } };
            save.Click += (_, _) => Save();
            var cancel = new Button { Content = "Schließen" };
            cancel.Click += (_, _) => Close();
            buttons.Children.Add(open); buttons.Children.Add(save); buttons.Children.Add(cancel);
            Grid.SetColumn(buttons, 1);
            bottom.Children.Add(buttons);
            Grid.SetRow(bottom, 2);
            grid.Children.Add(bottom);
            Content = grid;
        }

        private void Save()
        {
            var errors = _files.SelectMany(f => f.Values).Where(v => v.Changed).Select(ConfigFile.Validate).Where(e => e != null).ToList();
            if (errors.Count > 0) { _status.Text = string.Join("\n", errors); return; }
            int n = _files.Sum(f => f.Values.Count(v => v.Changed));
            try
            {
                foreach (var f in _files) f.Save();
                Saved = n > 0;
                _status.Foreground = new SolidColorBrush(Color.Parse("#6FCF97"));
                _status.Text = n == 0 ? "Nichts geändert." : $"{n} Einstellung(en) gespeichert.";
            }
            catch (Exception ex)
            {
                _status.Text = "Speichern fehlgeschlagen: " + ex.Message;
            }
        }

        private static Control Page(ConfigFile f)
        {
            var stack = new StackPanel { Spacing = 6, Margin = new Thickness(18, 4, 18, 12) };
            if (f.Values.Count == 0) stack.Children.Add(new TextBlock { Text = "Diese Datei enthält keine Einstellungen.", Classes = { "muted" } });
            foreach (var section in f.Values.GroupBy(v => v.Section))
            {
                if (!string.IsNullOrEmpty(section.Key))
                    stack.Children.Add(new TextBlock { Text = section.Key, FontSize = 15, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 2), Foreground = new SolidColorBrush(Color.Parse("#7FB8FF")) });
                foreach (var v in section) stack.Children.Add(Row(v));
            }
            return new ScrollViewer { Content = stack };
        }

        private static Control Row(ConfigValue v)
        {
            var card = new Border { Background = new SolidColorBrush(Color.Parse("#1E2230")), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 8) };
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,260") };
            var left = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = v.Key, FontWeight = FontWeight.SemiBold });
            if (!string.IsNullOrWhiteSpace(v.Description)) left.Children.Add(new TextBlock { Text = v.Description, Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var extra = new List<string>();
            if (!string.IsNullOrEmpty(v.Default)) extra.Add("Standard: " + v.Default);
            if (!string.IsNullOrEmpty(v.Range)) extra.Add("Bereich: " + v.Range);
            if (extra.Count > 0) left.Children.Add(new TextBlock { Text = string.Join("   ", extra), Classes = { "muted" }, FontSize = 11 });
            g.Children.Add(left);

            Control editor;
            switch (v.Kind)
            {
                case ConfigValueKind.Bool:
                    var cb = new ToggleSwitch { IsChecked = v.Value == "true", OnContent = "an", OffContent = "aus", HorizontalAlignment = HorizontalAlignment.Right };
                    cb.IsCheckedChanged += (_, _) => v.Value = cb.IsChecked == true ? "true" : "false";
                    editor = cb;
                    break;
                case ConfigValueKind.Choice when v.Type == null || !v.Type.Contains("Flags"):
                    var combo = new ComboBox { ItemsSource = v.Choices, SelectedItem = v.Choices.Contains(v.Value) ? v.Value : null, HorizontalAlignment = HorizontalAlignment.Stretch };
                    combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string s) v.Value = s; };
                    editor = combo;
                    break;
                default:
                    var tb = new TextBox { Text = v.Value };
                    tb.TextChanged += (_, _) => v.Value = tb.Text?.Trim() ?? "";
                    if (v.Kind == ConfigValueKind.Choice) ToolTip.SetTip(tb, "Mehrere Werte mit Komma trennen: " + string.Join(", ", v.Choices));
                    editor = tb;
                    break;
            }
            editor.VerticalAlignment = VerticalAlignment.Center;
            editor.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(editor, 1);
            g.Children.Add(editor);
            card.Child = g;
            return card;
        }
    }
}
