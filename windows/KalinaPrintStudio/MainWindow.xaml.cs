using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace KalinaPrintStudio
{
    public partial class MainWindow : Window
    {
        public static readonly RoutedCommand OpenCmd = new(), NewCmd = new(), PrintCmd = new(), LogCmd = new();
        public static readonly IValueConverter Not = new FuncConverter(v => v is bool b ? !b : v);
        public static readonly IValueConverter ZeroVis = new FuncConverter(v => v is int i && i == 0 ? Visibility.Visible : Visibility.Collapsed);
        public static readonly IMultiValueConverter NoDateVis = new FuncMultiConverter(v =>
            v.Length == 2 && v[0] is true && v[1] is false ? Visibility.Visible : Visibility.Collapsed);

        AppState S => AppState.Shared;

        public MainWindow()
        {
            InitializeComponent();
            DataContext = S;
            CommandBindings.Add(new CommandBinding(OpenCmd, (_, _) => OpenImage()));
            CommandBindings.Add(new CommandBinding(NewCmd, (_, _) => S.NewPrint()));
            CommandBindings.Add(new CommandBinding(PrintCmd, (_, _) => S.StartPrint(false)));
            CommandBindings.Add(new CommandBinding(LogCmd, (_, _) => S.Tab = AppTab.Log));
            Drop += OnDrop;
            S.ThemeChanged += ApplyTheme;
            S.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is null or nameof(AppState.GamutTip)) UpdateIntentButton();
            };
            // Scroll after the list has taken in the new line. Touching it inside CollectionChanged throws
            // "ItemsControl is inconsistent with its items source", and that error reached print jobs through LogLine.
            S.Activity.CollectionChanged += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                try { if (LogList.Items.Count > 0) LogList.ScrollIntoView(LogList.Items[^1]); } catch { }
            });
            SourceInitialized += (_, _) => ApplyTheme();
            UpdateIntentButton();
        }

        void ApplyTheme()
        {
            bool safe = S.IsSafelight;
            Theme.Apply(safe);
            ThemeIcon.Text = safe ? "" : "";   // moon / sun
            foreach (var mi in ThemeMenu.Items.OfType<MenuItem>().Where(m => m.Tag is string))
                mi.IsChecked = (string)mi.Tag == S.Theme.ToString();
            DarkTitleBar(safe ? 0x150C0B : 0x0E1011u);
        }

        // Dark title bar in the theme's background color (Windows 11), so the window reads as one dark surface like the Mac app.
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        void DarkTitleBar(uint rgb)
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            int on = 1;
            DwmSetWindowAttribute(h, 20, ref on, 4);    // DWMWA_USE_IMMERSIVE_DARK_MODE
            int bgr = (int)(((rgb & 0xFF) << 16) | (rgb & 0xFF00) | ((rgb >> 16) & 0xFF));
            DwmSetWindowAttribute(h, 35, ref bgr, 4);   // DWMWA_CAPTION_COLOR
        }

        public void BringToFront()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Topmost = true; Topmost = false;
            Focus();
        }

        void UpdateIntentButton()
        {
            var t = S.GamutTip;
            if (t?.Suggest is Intent i)
            {
                UseIntentButton.Content = "Use " + Labels.Of(i);
                UseIntentButton.Visibility = Visibility.Visible;
            }
            else UseIntentButton.Visibility = Visibility.Collapsed;
        }

        void OpenImage()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Images (*.tif;*.tiff;*.jpg;*.jpeg;*.png;*.psd;*.psb)|*.tif;*.tiff;*.jpg;*.jpeg;*.png;*.psd;*.psb",
                Title = "Open image"
            };
            if (dlg.ShowDialog(this) == true) { S.Tab = AppTab.Print; S.Load(dlg.FileName); }
        }

        void OnDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                S.Tab = AppTab.Print;
                S.Load(files[0]);
            }
        }

        void NewPrint_Click(object s, RoutedEventArgs e) => S.NewPrint();
        void Theme_Click(object s, RoutedEventArgs e)
        {
            ThemeMenu.PlacementTarget = ThemeButton;
            ThemeMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            ThemeMenu.IsOpen = true;
        }
        void ThemeItem_Click(object s, RoutedEventArgs e)
        {
            if (s is MenuItem mi && Enum.TryParse<ThemeChoice>((string)mi.Tag, out var t)) S.Theme = t;
            ApplyTheme();
        }
        void ShowLog_Click(object s, RoutedEventArgs e) => S.Tab = AppTab.Log;
        void BackToPrint_Click(object s, RoutedEventArgs e) => S.Tab = AppTab.Print;
        void CopyLog_Click(object s, RoutedEventArgs e) { try { Clipboard.SetText(string.Join("\n", S.Activity)); } catch { } }
        void ClearLog_Click(object s, RoutedEventArgs e) => S.Activity.Clear();
        void EditPapers_Click(object s, RoutedEventArgs e) => new PapersWindow { Owner = this }.ShowDialog();
        void UseIntent_Click(object s, RoutedEventArgs e) => S.UseSuggestedIntent();
        void ShowWhere_Click(object s, RoutedEventArgs e) => S.ShowGamut = true;
        void AutoFit_Click(object s, RoutedEventArgs e) => S.FitColorsToPaper();
        void ResetTone_Click(object s, RoutedEventArgs e) => S.ResetTone();
        void CopiesDown_Click(object s, RoutedEventArgs e) => S.Copies--;
        void CopiesUp_Click(object s, RoutedEventArgs e) => S.Copies++;
        void Print_Click(object s, RoutedEventArgs e) => S.StartPrint(false);
        void PreviewPdf_Click(object s, RoutedEventArgs e) => S.StartPrint(true);
        void CancelJobs_Click(object s, RoutedEventArgs e) => S.CancelAllJobs();
        void RefreshPrinter_Click(object s, RoutedEventArgs e) { AutoDriver.Reset(); S.RefreshPrinter(); S.RefreshInk(); }
        void CheckInk_Click(object s, RoutedEventArgs e) { Keyboard.ClearFocus(); FocusManager.SetFocusedElement(this, this); S.RefreshInk(search: true); }
        void DriverSettings_Click(object s, RoutedEventArgs e) => S.EditDriverSettings(new WindowInteropHelper(this).Handle);
    }

    public sealed class FuncConverter : IValueConverter
    {
        readonly Func<object?, object?> f;
        public FuncConverter(Func<object?, object?> f) { this.f = f; }
        public object? Convert(object? value, Type t, object? p, CultureInfo c) => f(value);
        public object? ConvertBack(object? value, Type t, object? p, CultureInfo c) => f(value);
    }

    public sealed class FuncMultiConverter : IMultiValueConverter
    {
        readonly Func<object[], object> f;
        public FuncMultiConverter(Func<object[], object> f) { this.f = f; }
        public object Convert(object[] values, Type t, object? p, CultureInfo c) => f(values);
        public object[] ConvertBack(object value, Type[] t, object? p, CultureInfo c) => throw new NotSupportedException();
    }

    /// <summary>Papers list editor (PapersSheet in ContentView.swift).</summary>
    public sealed class PapersWindow : Window
    {
        public PapersWindow()
        {
            var s = AppState.Shared;
            Title = "Papers";
            Width = 780; Height = 560;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "Panel");
            var root = new DockPanel { Margin = new Thickness(16) };

            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = "Papers", FontWeight = FontWeights.Bold });
            var note = new TextBlock
            {
                Text = "Printer profiles found in the Windows color folder and the app's Profiles folder. Untick the ones you never use. " +
                       "Moab, Red River, Hahnemühle and Canson profiles are recognised by name, for any printer.",
                Margin = new Thickness(0, 6, 0, 10)
            };
            note.SetResourceReference(StyleProperty, "Caption");
            head.Children.Add(note);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var status = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), TextWrapping = TextWrapping.Wrap, MaxWidth = 210 };
            status.SetResourceReference(StyleProperty, "Caption");
            var openFolder = new Button { Content = "Open profiles folder", Margin = new Thickness(0, 0, 8, 0) };
            openFolder.Click += (_, _) =>
            {
                var folder = ProfileScanner.AppProfilesFolder;
                Directory.CreateDirectory(folder);
                try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = false }); }
                catch (Exception ex) { status.Text = "Couldn't open File Explorer: " + ex.Message + ". The folder is " + folder; }
            };
            var rescan = new Button { Content = "Rescan", Margin = new Thickness(0, 0, 8, 0) };
            var done = new Button { Content = "Done", IsDefault = true };
            done.SetResourceReference(StyleProperty, "Prominent");
            done.Padding = new Thickness(16, 4, 16, 4); done.FontSize = 13;
            done.Click += (_, _) => Close();
            buttons.Children.Add(status); buttons.Children.Add(openFolder); buttons.Children.Add(rescan); buttons.Children.Add(done);
            var checkAll = new Button { Content = "Check all", Margin = new Thickness(0, 0, 8, 0) };
            var uncheckAll = new Button { Content = "Uncheck all" };
            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(checkAll); left.Children.Add(uncheckAll);
            var bar = new DockPanel { Margin = new Thickness(0, 10, 0, 0), LastChildFill = true };
            DockPanel.SetDock(left, Dock.Left);
            bar.Children.Add(left);
            buttons.Margin = new Thickness(0);
            bar.Children.Add(buttons);
            DockPanel.SetDock(bar, Dock.Bottom);
            root.Children.Add(bar);

            var list = new StackPanel();
            void Fill()
            {
                list.Children.Clear();
                string? lastBrand = null;
                foreach (var p in s.Papers.OrderBy(p => p.Brand == "" ? "zzz" : p.Brand).ThenBy(p => p.Name))
                {
                    var brand = p.Brand == "" ? "Other" : p.Brand;
                    if (brand != lastBrand)
                    {
                        var h = new TextBlock { Text = brand.ToUpperInvariant(), Margin = new Thickness(0, lastBrand == null ? 0 : 12, 0, 6) };
                        h.SetResourceReference(StyleProperty, "SectionTitle");
                        list.Children.Add(h);
                        lastBrand = brand;
                    }
                    var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var cb = new CheckBox { IsChecked = !p.Hidden, VerticalAlignment = VerticalAlignment.Center };
                    var id = p.Id;
                    cb.Checked += (_, _) => s.SetHidden(id, false);
                    cb.Unchecked += (_, _) => s.SetHidden(id, true);
                    row.Children.Add(cb);
                    var name = new TextBlock { Text = p.Name, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = p.Path };
                    Grid.SetColumn(name, 1); row.Children.Add(name);
                    var hint = new TextBlock
                    {
                        Text = PaperCatalog.MediaHint(p.Id, p.Name),
                        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap
                    };
                    hint.SetResourceReference(StyleProperty, "Caption");
                    Grid.SetColumn(hint, 2); row.Children.Add(hint);
                    list.Children.Add(row);
                }
                if (s.Papers.Count == 0)
                {
                    var t = new TextBlock { Text = "No RGB printer profiles found yet. Add your paper profiles to the profiles folder, then press Rescan." };
                    t.SetResourceReference(StyleProperty, "Caption");
                    list.Children.Add(t);
                }
            }
            checkAll.Click += (_, _) =>
            {
                s.SetHiddenMany(s.Papers.Select(p => p.Id).ToList(), false); Fill();
                status.Text = $"All {s.Papers.Count} papers are in the paper list.";
            };
            uncheckAll.Click += (_, _) =>
            {
                s.SetHiddenMany(s.Papers.Select(p => p.Id).ToList(), true); Fill();
                status.Text = "All papers unticked. Tick the ones you use.";
            };
            rescan.Click += (_, _) =>
            {
                int before = s.Papers.Count;
                s.RebuildPapers(); Fill();
                int added = s.Papers.Count - before;
                status.Text = $"Found {s.Papers.Count} paper profiles" + (added > 0 ? $", {added} new." : added < 0 ? $", {-added} fewer." : ", no new ones.") ;
            };
            Fill();
            var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var frame = new Border { Child = scroll, Padding = new Thickness(10), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
            frame.SetResourceReference(Border.BackgroundProperty, "Bg");
            frame.SetResourceReference(Border.BorderBrushProperty, "Line");
            root.Children.Add(frame);
            Content = root;
        }
    }
}
