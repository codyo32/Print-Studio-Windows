using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace KalinaPrintStudio
{
    /// <summary>
    /// One segment of a segmented picker. Unlike a plain RadioButton it never unchecks its neighbours itself:
    /// each segment's IsChecked is bound to the model, so the model alone decides which one is on.
    /// </summary>
    public sealed class Seg : RadioButton
    {
        protected override void OnChecked(RoutedEventArgs e) => RaiseEvent(e);
    }

    /// <summary>A label on the left and a small switch on the right (switchRow in ContentView.swift).</summary>
    public sealed class SwitchRow : Grid
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(SwitchRow),
            new PropertyMetadata("", (d, e) =>
            {
                var r = (SwitchRow)d;
                r.label.Text = (string)e.NewValue;
                System.Windows.Automation.AutomationProperties.SetName(r.sw, (string)e.NewValue);
            }));
        public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(nameof(IsOn), typeof(bool), typeof(SwitchRow),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public bool IsOn { get => (bool)GetValue(IsOnProperty); set => SetValue(IsOnProperty, value); }

        readonly TextBlock label = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        readonly CheckBox sw = new CheckBox { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };

        public SwitchRow()
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Background = Brushes.Transparent;
            Children.Add(label);
            sw.SetResourceReference(StyleProperty, "Switch");
            sw.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new Binding(nameof(IsOn)) { Source = this, Mode = BindingMode.TwoWay });
            SetColumn(sw, 1);
            Children.Add(sw);
            MouseLeftButtonUp += (_, e) => { if (e.OriginalSource == label || e.OriginalSource == this) IsOn = !IsOn; };
        }
    }

    /// <summary>One -50...50 tone slider: name and value on top, the slider full width below.</summary>
    public sealed class ToneSlider : StackPanel
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(ToneSlider),
            new PropertyMetadata("", (d, e) => ((ToneSlider)d).title.Text = (string)e.NewValue));
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(double), typeof(ToneSlider),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, e) => ((ToneSlider)d).Update()));

        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

        readonly TextBlock title = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock val = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        readonly Button reset = new Button();

        public ToneSlider()
        {
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(title);
            Grid.SetColumn(val, 1); top.Children.Add(val);
            reset.SetResourceReference(StyleProperty, "Plain");
            reset.Content = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 12 };
            reset.Click += (_, _) => Value = 0;
            Grid.SetColumn(reset, 2); top.Children.Add(reset);
            Children.Add(top);

            var slider = new Slider { Minimum = Tone.Min, Maximum = Tone.Max, SmallChange = 1, LargeChange = 5, IsSnapToTickEnabled = true, TickFrequency = 1, Margin = new Thickness(0, 2, 0, 0) };
            slider.SetBinding(System.Windows.Controls.Primitives.RangeBase.ValueProperty, new Binding(nameof(Value)) { Source = this, Mode = BindingMode.TwoWay });
            Children.Add(slider);
            Update();
        }

        void Update()
        {
            int v = (int)Math.Round(Value);
            val.Text = v.ToString("+0;-0;+0");
            val.SetResourceReference(TextBlock.ForegroundProperty, v == 0 ? "Fg2" : "Fg");
            reset.IsEnabled = v != 0;
            reset.ToolTip = $"Reset {Title.ToLowerInvariant()}";
        }
    }

    /// <summary>The rounded level bar on the Printer tab (inkRow in StatsView.swift).</summary>
    public sealed class InkBar : FrameworkElement
    {
        public static readonly DependencyProperty FractionProperty = DependencyProperty.Register(nameof(Fraction), typeof(double), typeof(InkBar),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush), typeof(InkBar),
            new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));
        public double Fraction { get => (double)GetValue(FractionProperty); set => SetValue(FractionProperty, value); }
        public Brush Fill { get => (Brush)GetValue(FillProperty); set => SetValue(FillProperty, value); }

        static readonly Brush Track = Freeze(new SolidColorBrush(Color.FromArgb(0x33, 0x99, 0x99, 0x99)));
        static readonly Pen Edge = FreezePen(new Pen(new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)), 1));
        static Brush Freeze(Brush b) { b.Freeze(); return b; }
        static Pen FreezePen(Pen p) { p.Freeze(); return p; }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight, r = h / 2;
            dc.DrawRoundedRectangle(Track, null, new Rect(0, 0, w, h), r, r);
            double fw = w * Math.Clamp(Fraction, 0, 1);
            if (fw > 0.5) dc.DrawRoundedRectangle(Fill, Edge, new Rect(0.5, 0.5, Math.Max(h - 1, fw - 1), h - 1), r, r);
        }
    }

    /// <summary>A titled list of counts with thin bars (breakdown in StatsView.swift).</summary>
    public sealed class Breakdown : StackPanel
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(Breakdown),
            new PropertyMetadata("", (d, _) => ((Breakdown)d).Build()));
        public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(nameof(Rows), typeof(System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>>), typeof(Breakdown),
            new PropertyMetadata(null, (d, _) => ((Breakdown)d).Build()));
        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>>? Rows { get => (System.Collections.Generic.List<System.Collections.Generic.KeyValuePair<string, int>>?)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }

        void Build()
        {
            Children.Clear();
            var title = new TextBlock { Text = Title, Margin = new Thickness(0, 0, 0, 8) };
            title.SetResourceReference(StyleProperty, "SectionTitle");
            Children.Add(title);
            var rows = Rows;
            if (rows == null || rows.Count == 0)
            {
                var none = new TextBlock { Text = "Nothing yet" };
                none.SetResourceReference(StyleProperty, "Caption");
                Children.Add(none);
                return;
            }
            int max = Math.Max(1, System.Linq.Enumerable.Max(rows, r => r.Value));
            foreach (var r in rows)
            {
                var line = new Grid { Margin = new Thickness(0, 0, 0, 2) };
                var name = new TextBlock { Text = r.Key, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 30, 0) };
                name.SetResourceReference(StyleProperty, "Caption");
                name.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                var count = new TextBlock { Text = r.Value.ToString(), HorizontalAlignment = HorizontalAlignment.Right };
                count.SetResourceReference(StyleProperty, "Caption");
                count.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
                line.Children.Add(name); line.Children.Add(count);
                Children.Add(line);
                var bar = new BarRow { Fraction = (double)r.Value / max, Height = 4, Margin = new Thickness(0, 0, 0, 8) };
                Children.Add(bar);
            }
        }

        sealed class BarRow : FrameworkElement
        {
            public double Fraction;
            protected override void OnRender(DrawingContext dc)
            {
                var accent = (TryFindResource("Accent") as SolidColorBrush)?.Color ?? Colors.OrangeRed;
                var b = new SolidColorBrush(Color.FromArgb(0xB3, accent.R, accent.G, accent.B));
                double w = ActualWidth * Math.Clamp(Fraction, 0, 1), h = ActualHeight;
                if (w > 0) dc.DrawRoundedRectangle(b, null, new Rect(0, 0, Math.Max(h, w), h), h / 2, h / 2);
            }
        }
    }
}
