using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.Windows.Input;
using System.Threading.Tasks;

namespace TernSetup
{
    internal enum Operation { Install, Repair, Remove }

    internal sealed class Wizard
    {
        internal readonly Window Window;
        internal Operation Mode;
        internal bool Accepted, DeleteData, Busy;
        internal bool StartMenu = true, Desktop;
        internal string Folder;
        readonly StackPanel body, actions, steps;
        readonly Button cancel;
        readonly Action begin;
        bool license, launch = true;
        internal volatile bool CancelRequested;
        ProgressBar progress;
        TextBlock status;
        const string Ink = "#13253d", Teal = "#00796d", Red = "#b42b39", Muted = "#506178";

        static Stream Asset(string name) { return typeof(Wizard).Assembly.GetManifestResourceStream(name); }
        static BitmapImage ImageSource(string name)
        {
            using (var stream = Asset(name))
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
        }

        internal Wizard(string folder, Action start)
        {
            Folder = folder;
            begin = start;
            using (var stream = Asset("Wizard.xaml")) Window = (Window)XamlReader.Load(stream);
            var area = SystemParameters.WorkArea;
            double scale = Math.Min(1, Math.Min(area.Width / 860, area.Height / 568));
            Window.Width *= scale;
            Window.Height *= scale;
            Window.Icon = ImageSource("tern.png");
            Find<Image>("Logo").Source = Window.Icon;
            Find<Image>("Coast").Source = ImageSource("coast.png");
            body = Find<StackPanel>("Body");
            steps = Find<StackPanel>("Steps");
            actions = Find<StackPanel>("Actions");
            cancel = Find<Button>("Cancel");
            cancel.Click += delegate {
                if (!Busy) Window.Close();
                else if (MessageBox.Show(Window, "Cancel setup and roll back changes?", "Tern Setup",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                {
                    CancelRequested = true;
                    cancel.IsEnabled = false;
                }
            };
            Find<Button>("Dismiss").Click += delegate { Window.Close(); };
            Window.Closing += (s,e) => e.Cancel = Busy;
            Window.KeyDown += (s,e) => { if (e.Key == Key.Escape) Window.Close(); };
            Window.MouseLeftButtonDown += (s,e) => { if (e.GetPosition(Window).Y < 45) Window.DragMove(); };
        }

        T Find<T>(string name) where T : class { return (T)Window.FindName(name); }
        static Brush Color(string color) { return (Brush)new BrushConverter().ConvertFromString(color); }
        static TextBlock Text(string text, int size = 15, string color = Ink, bool bold = false)
        {
            return new TextBlock { Text = text, FontSize = size, Foreground = Color(color),
                TextWrapping = TextWrapping.Wrap, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        }

        static Button Command(string title, Action run, string fill = null)
        {
            var button = new Button { Content = title };
            if (fill != null)
            {
                button.Background = button.BorderBrush = Color(fill);
                button.Foreground = Brushes.White;
                button.MinWidth = 119;
            }
            button.Click += delegate { run(); };
            return button;
        }

        Button Next(string title, Action run, string fill = Teal)
        {
            var button = Command(title, run, fill);
            actions.Children.Add(button);
            return button;
        }

        void Page(Operation mode, int current, string title, string description)
        {
            Mode = mode;
            body.Children.Clear();
            actions.Children.Clear();
            steps.Children.Clear();
            Find<ScrollViewer>("Scroll").ScrollToTop();
            cancel.Visibility = Accepted ? Visibility.Collapsed : Visibility.Visible;
            Find<Button>("Dismiss").Visibility = Busy ? Visibility.Collapsed : Visibility.Visible;
            string[] labels = mode == Operation.Install ? new[] { "License", "Options", "Review", "Install" }
                : mode == Operation.Remove ? new[] { "Data", "Uninstall", "Finish" } : new[] { "Manage", "Review", "Apply" };
            for (int i = 1; i <= labels.Length; i++)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 44 };
                var digit = Text(i < current ? "✓" : i.ToString(), 13, i == current ? Ink : i < current ? "#52e0cc" : "White", true);
                digit.HorizontalAlignment = HorizontalAlignment.Center;
                digit.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(new Border { Width = 25, Height = 25, CornerRadius = new CornerRadius(13),
                    Background = i == current ? Color("#44ddca") : Brushes.Transparent,
                    BorderBrush = Color(i <= current ? "#44ddca" : "#718398"), BorderThickness = new Thickness(1), Child = digit });
                var name = Text(labels[i-1], 14, i == current ? "White" : "#c0ccda", i == current);
                name.Margin = new Thickness(13,0,0,0);
                name.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(name);
                steps.Children.Add(row);
            }
            body.Children.Add(Text(mode == Operation.Install ? "TERN SETUP" : mode == Operation.Remove ? "UNINSTALL TERN" : "TERN MAINTENANCE", 12, Teal, true));
            var heading = Text(title, 32, Ink, true);
            heading.Margin = new Thickness(0,8,0,9);
            body.Children.Add(heading);
            var detail = Text(description, 15, Muted);
            detail.Margin = new Thickness(0,0,0,18);
            body.Children.Add(detail);
        }

        Border Card(string title, string detail, UIElement right = null, bool success = false)
        {
            var panel = new DockPanel();
            if (right != null)
            {
                var radio = right as RadioButton;
                if (radio != null)
                {
                    radio.VerticalAlignment = VerticalAlignment.Center;
                    radio.Margin = new Thickness(0,0,14,0);
                    radio.LayoutTransform = new ScaleTransform(1.2,1.2);
                }
                DockPanel.SetDock(right, radio == null ? Dock.Right : Dock.Left);
                panel.Children.Add(right);
            }
            var content = new StackPanel();
            content.Children.Add(Text(title, 15, Ink, true));
            var note = Text(detail, 14, Muted);
            note.Margin = new Thickness(0,4,0,0);
            content.Children.Add(note);
            panel.Children.Add(content);
            var card = new Border { Child = panel, Padding = new Thickness(17,14,17,14), CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0,5,0,5), BorderThickness = new Thickness(1),
                BorderBrush = Color(success ? Teal : "#d6dfe7"), Background = Color(success ? "#f0fbf9" : "White") };
            body.Children.Add(card);
            return card;
        }

        void Check(string title, bool value, Action<bool> update)
        {
            var check = new CheckBox { Content = title, IsChecked = value, Margin = new Thickness(0,14,0,4),
                VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(7,0,0,0) };
            check.Checked += delegate { update(true); };
            check.Unchecked += delegate { update(false); };
            body.Children.Add(check);
        }

        internal void License()
        {
            Page(Operation.Install, 1, "Install Tern", "Write, preview and organize Markdown notes. Review the MIT license to install Tern for your Windows account.");
            using (var reader = new StreamReader(Asset("LICENSE")))
                body.Children.Add(new TextBox { Text = reader.ReadToEnd(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 212, Padding = new Thickness(12), FontSize = 14 });
            var next = Next("Continue", Options);
            next.IsEnabled = license;
            Check("I accept the MIT license terms.", license, v => next.IsEnabled = license = v);
        }

        internal void Options()
        {
            Page(Operation.Install, 2, "Make Tern yours", "Choose where to install Tern and how to open it.");
            body.Children.Add(Text("Installation folder", 15, Ink, true));
            var row = new DockPanel { Margin = new Thickness(0,10,0,18) };
            var folder = new TextBox { Text = Folder, IsReadOnly = true, VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(9), FontSize = 14, ToolTip = Folder };
            var browse = Command("Browse…", delegate {
                using (var picker = new System.Windows.Forms.FolderBrowserDialog { Description = "Choose the Tern installation folder", SelectedPath = Folder })
                {
                    if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                    string path = picker.SelectedPath;
                    if (Path.GetPathRoot(path) == path || path.StartsWith(@"\\") || path.Contains(";"))
                    {
                        MessageBox.Show(Window, "Choose a local subfolder without semicolons.");
                        return;
                    }
                    folder.ToolTip = folder.Text = Folder = path;
                }
            });
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(folder);
            body.Children.Add(row);
            body.Children.Add(Text("Shortcuts", 15, Ink, true));
            Check("Add to the Start menu", StartMenu, v => StartMenu = v);
            Check("Add to the desktop", Desktop, v => Desktop = v);
            body.Children.Add(Text("\n“Open with Tern” will be available for Markdown files. Your default app stays the same.", 14, Muted));
            Next("Back", License, null);
            Next("Review", Review);
        }

        internal void Review()
        {
            Page(Operation.Install, 3, "Ready to install", "Check your choices before installing Tern.");
            Card("Installation folder", Folder);
            Card("Shortcuts", StartMenu ? Desktop ? "Start menu and desktop" : "Start menu only" : Desktop ? "Desktop only" : "None");
            Card("Markdown files", "Add “Open with Tern” and keep your current default app.");
            Next("Back", Options, null);
            Next("Install", Start);
        }

        internal void Manage()
        {
            Page(Operation.Repair, 1, "Manage Tern", "Choose what you want to do with this installation.");
            Card("Repair Tern", "Restore missing or damaged application files. Keep your settings and AI connections.", Command("Repair", Repair));
            Card("Uninstall Tern", "Remove the app and decide whether to delete your local Tern data.", Command("Uninstall", Remove));
        }

        internal void Repair()
        {
            Page(Operation.Repair, 2, "Repair Tern?", "Setup will restore installed files and shortcuts.");
            Card("Your data stays in place", "Settings, metadata, recovery copies and saved AI connections will be kept.");
            body.Children.Add(Text("\nSave your work and close Tern before continuing.", 14, Muted));
            Next("Back", Manage, null);
            Next("Repair", Start);
        }

        internal void Remove()
        {
            DeleteData = false;
            Page(Operation.Remove, 1, "Delete all Tern data too?", "Tern and its shortcuts will be removed from this Windows account. Choose what happens to your data on this PC.");
            var keep = new RadioButton { GroupName = "Data", IsChecked = true };
            var erase = new RadioButton { GroupName = "Data" };
            System.Windows.Automation.AutomationProperties.SetName(keep, "Keep my data");
            System.Windows.Automation.AutomationProperties.SetName(erase, "Delete all local Tern data");
            var a = Card("No, keep my data", "Use my settings and connections again if I reinstall Tern.", keep, true);
            var b = Card("Yes, delete all local Tern data", "Remove settings, local metadata, history, indexes, caches, recovery copies, AI connections and saved credentials.", erase);
            body.Children.Add(Text("\nSaved documents, workspace files and online accounts stay intact.", 14, Muted));
            var warning = Text("\nThis cannot be undone. Save any unsaved drafts before continuing.", 14, Red, true);
            warning.Visibility = Visibility.Collapsed;
            body.Children.Add(warning);
            var button = Next("Uninstall", Start);
            a.MouseLeftButtonUp += delegate { keep.IsChecked = true; };
            b.MouseLeftButtonUp += delegate { erase.IsChecked = true; };
            RoutedEventHandler change = delegate {
                DeleteData = erase.IsChecked == true;
                a.Background = Color(DeleteData ? "White" : "#f0fbf9");
                a.BorderBrush = Color(DeleteData ? "#d6dfe7" : Teal);
                b.Background = Color(DeleteData ? "#fff6f5" : "White");
                b.BorderBrush = Color(DeleteData ? Red : "#d6dfe7");
                warning.Visibility = DeleteData ? Visibility.Visible : Visibility.Collapsed;
                button.Content = DeleteData ? "Uninstall and delete data" : "Uninstall";
                button.Background = button.BorderBrush = Color(DeleteData ? Red : Teal);
            };
            keep.Checked += change;
            erase.Checked += change;
        }

        void Start()
        {
            if (Busy || (Mode == Operation.Install && !license)) return;
            if (Mode == Operation.Remove && DeleteData && Cleanup.Running())
            {
                MessageBox.Show(Window, "Save your work and close all Tern windows before removing data.");
                return;
            }
            Accepted = Busy = true;
            Page(Mode, Mode == Operation.Install ? 4 : Mode == Operation.Remove ? 2 : 3,
                Mode == Operation.Install ? "Installing Tern" : Mode == Operation.Remove ? "Removing Tern" : "Repairing Tern",
                "Please wait while Windows Installer applies your changes.");
            status = Text("Preparing…", 15, Ink, true);
            progress = new ProgressBar { Height = 10, IsIndeterminate = true, Foreground = Color(Teal), Margin = new Thickness(0,12,0,0) };
            body.Children.Add(status);
            body.Children.Add(progress);
            if (Mode == Operation.Install) cancel.Visibility = Visibility.Visible;
            begin();
        }

        internal void Update(string action, double percent)
        {
            if (action != null) status.Text = action;
            progress.IsIndeterminate = percent < 0;
            if (percent >= 0) progress.Value = percent;
        }

        internal async void Finish(bool ok)
        {
            if (ok && Mode == Operation.Remove && DeleteData)
            {
                Busy = true;
                Page(Mode, 2, "Removing Tern data", "Checking local data and saved AI credentials…");
                body.Children.Add(new ProgressBar { Height = 10, IsIndeterminate = true, Foreground = Color(Teal) });
                string error = await Task.Run(() => Cleanup.Run());
                if (error != null)
                {
                    Busy = false;
                    Page(Mode, 3, "Some data remains", "Tern was uninstalled, but cleanup could not be verified.");
                    Card("Check these items", error);
                    Next("Close", Window.Close, null);
                    Next("Retry cleanup", () => Finish(true));
                    return;
                }
            }
            Busy = false;
            if (!ok)
            {
                Page(Mode, 0, "Setup did not finish", "Windows Installer could not confirm completion. Your Tern data was not deleted.");
                Next("Close", Window.Close);
                return;
            }
            if (Mode == Operation.Install)
            {
                Page(Mode, 5, "Tern is ready", "Start writing or open an existing Markdown file.");
                Card("✓   Tern was installed successfully.", Folder, null, true);
                Check("Launch Tern when I finish", launch, v => launch = v);
                Next("Finish", delegate {
                    if (launch)
                    {
                        try { Process.Start(new ProcessStartInfo(Path.Combine(Folder, "Tern.exe")) { UseShellExecute = false, WorkingDirectory = Folder }); }
                        catch (Exception) { MessageBox.Show(Window, "Open Tern from its installation folder."); }
                    }
                    Window.Close();
                });
            }
            else
            {
                Page(Mode, 4, Mode == Operation.Repair ? "Tern was repaired" : "Tern was uninstalled", "Setup has finished for this Windows account.");
                Card(Mode == Operation.Remove && DeleteData ? "✓   Local Tern data and AI credentials were deleted." : "✓   Your Tern data was kept.",
                    "Your saved documents and workspace files were left untouched.", null, true);
                Next("Close", Window.Close);
            }
        }
    }
}
