using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using WinSW.Gui.Localization;
using WinSW.Gui.Services;

namespace WinSW.Gui.Controls
{
    /// <summary>
    /// What was received and sent over a stretch of time, as two lines against one scale of bytes a
    /// second. The point under the mouse, or picked with the arrow keys, is read out beside it.
    /// </summary>
    /// <remarks>
    /// Drawn by hand: it is two lines, a grid and a box of text, and a chart library would be several
    /// megabytes of the one file this console is. <see cref="TrafficChartLayout"/> says where things go.
    /// </remarks>
    public sealed class TrafficChart : FrameworkElement
    {
        public static readonly DependencyProperty DataProperty = Register<TrafficChartData?>(nameof(Data), null);
        public static readonly DependencyProperty ReceiveBrushProperty = Register<Brush>(nameof(ReceiveBrush), Brushes.SteelBlue);
        public static readonly DependencyProperty SendBrushProperty = Register<Brush>(nameof(SendBrush), Brushes.Coral);
        public static readonly DependencyProperty GridBrushProperty = Register<Brush>(nameof(GridBrush), Brushes.Gray);
        public static readonly DependencyProperty SurfaceProperty = Register<Brush>(nameof(Surface), Brushes.White);
        public static readonly DependencyProperty LabelBrushProperty = Register<Brush>(nameof(LabelBrush), Brushes.Gray);
        public static readonly DependencyProperty TextBrushProperty = Register<Brush>(nameof(TextBrush), Brushes.Black);

        private const double FontSize = 11;
        private const double FillOpacity = 0.1;

        /// <summary>The point read out: from where it is, since the data is replaced under the mouse every few seconds.</summary>
        private DateTime? marked;

        public TrafficChart()
        {
            this.Focusable = true;
            this.FocusVisualStyle = null;
            this.SnapsToDevicePixels = true;
        }

        public TrafficChartData? Data
        {
            get => (TrafficChartData?)this.GetValue(DataProperty);
            set => this.SetValue(DataProperty, value);
        }

        public Brush ReceiveBrush
        {
            get => (Brush)this.GetValue(ReceiveBrushProperty);
            set => this.SetValue(ReceiveBrushProperty, value);
        }

        public Brush SendBrush
        {
            get => (Brush)this.GetValue(SendBrushProperty);
            set => this.SetValue(SendBrushProperty, value);
        }

        public Brush GridBrush
        {
            get => (Brush)this.GetValue(GridBrushProperty);
            set => this.SetValue(GridBrushProperty, value);
        }

        /// <summary>What the chart lies on: the box of text is filled with it, and points are set off by it.</summary>
        public Brush Surface
        {
            get => (Brush)this.GetValue(SurfaceProperty);
            set => this.SetValue(SurfaceProperty, value);
        }

        public Brush LabelBrush
        {
            get => (Brush)this.GetValue(LabelBrushProperty);
            set => this.SetValue(LabelBrushProperty, value);
        }

        public Brush TextBrush
        {
            get => (Brush)this.GetValue(TextBrushProperty);
            set => this.SetValue(TextBrushProperty, value);
        }

        /// <summary>Without one the chart would not be there for a screen reader, nor its name and help text.</summary>
        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

        protected override void OnRender(DrawingContext drawing)
        {
            // Transparent rather than nothing, so that the mouse is felt between the lines.
            drawing.DrawRectangle(Brushes.Transparent, null, new Rect(this.RenderSize));

            if (this.Layout() is not { } layout || this.Data is not { } data)
            {
                return;
            }

            var grid = Frozen(new Pen(this.GridBrush, 1));
            foreach (var tick in layout.RateTicks)
            {
                double y = Math.Round(tick.Position) + 0.5;
                drawing.DrawLine(grid, new Point(layout.Left, y), new Point(layout.Right, y));
                var label = this.Text(tick.Text, this.LabelBrush);
                drawing.DrawText(label, new Point(layout.Left - 8 - label.Width, y - (label.Height / 2)));
            }

            foreach (var tick in layout.TimeTicks)
            {
                var label = this.Text(tick.Text, this.LabelBrush);
                drawing.DrawText(label, new Point(tick.Position - (label.Width / 2), layout.Bottom + 5));
            }

            this.DrawSeries(drawing, layout, data, this.ReceiveBrush, point => point.ReceiveRate);
            this.DrawSeries(drawing, layout, data, this.SendBrush, point => point.SendRate);

            if (this.IsKeyboardFocused)
            {
                drawing.DrawRoundedRectangle(null, Frozen(new Pen(this.LabelBrush, 1) { DashStyle = DashStyles.Dot }), new Rect(0.5, 0.5, this.RenderSize.Width - 1, this.RenderSize.Height - 1), 4, 4);
            }

            if (this.marked is { } at && layout.IndexAt(layout.X(at)) is var index && index >= 0)
            {
                this.DrawMark(drawing, layout, data.Points[index]);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (this.Layout() is { } layout)
            {
                this.Mark(layout.IndexAt(e.GetPosition(this).X));
            }
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            this.Mark(-1);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            this.Focus();
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnGotKeyboardFocus(e);
            this.InvalidateVisual();
        }

        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
        {
            base.OnLostKeyboardFocus(e);
            this.Mark(-1);
            this.InvalidateVisual();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || this.Layout() is not { } layout)
            {
                return;
            }

            int current = this.marked is { } at ? layout.IndexAt(layout.X(at)) : -1;
            switch (e.Key)
            {
                case Key.Left:
                    this.Mark(current < 0 ? layout.IndexAt(layout.Right) : layout.Next(current, -1));
                    break;
                case Key.Right:
                    this.Mark(current < 0 ? layout.IndexAt(layout.Left) : layout.Next(current, 1));
                    break;
                case Key.Home:
                    this.Mark(layout.IndexAt(layout.Left));
                    break;
                case Key.End:
                    this.Mark(layout.IndexAt(layout.Right));
                    break;
                case Key.Escape when this.marked != null:
                    this.Mark(-1);
                    break;
                default:
                    return;
            }

            e.Handled = true;
        }

        private static DependencyProperty Register<T>(string name, T value) =>
            DependencyProperty.Register(name, typeof(T), typeof(TrafficChart), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));

        private static Pen Frozen(Pen pen)
        {
            if (pen.CanFreeze)
            {
                pen.Freeze();
            }

            return pen;
        }

        private TrafficChartLayout? Layout() =>
            this.Data is { } data && this.RenderSize.Width > TrafficChartLayout.LeftMargin + TrafficChartLayout.RightMargin
                ? TrafficChartLayout.Of(data, this.RenderSize.Width, this.RenderSize.Height, TimeZoneInfo.Local)
                : null;

        private void Mark(int index)
        {
            var at = index >= 0 ? this.Data?.Points[index].Middle : null;
            if (at != this.marked)
            {
                this.marked = at;
                this.InvalidateVisual();
            }
        }

        private void DrawSeries(DrawingContext drawing, TrafficChartLayout layout, TrafficChartData data, Brush brush, Func<TrafficPoint, double> rate)
        {
            var line = Frozen(new Pen(brush, 2) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

            foreach (var (first, last) in layout.Runs)
            {
                var places = new List<Point>();
                for (int i = first; i <= last; i++)
                {
                    places.Add(new Point(layout.X(data.Points[i].Middle), layout.Y(rate(data.Points[i]))));
                }

                if (places.Count == 1)
                {
                    // On its own between two gaps, and no line to be seen in.
                    drawing.DrawEllipse(brush, null, places[0], 2.5, 2.5);
                    continue;
                }

                var area = new StreamGeometry();
                using (var path = area.Open())
                {
                    path.BeginFigure(new Point(places[0].X, layout.Bottom), isFilled: true, isClosed: true);
                    path.PolyLineTo(places, isStroked: false, isSmoothJoin: false);
                    path.LineTo(new Point(places[^1].X, layout.Bottom), isStroked: false, isSmoothJoin: false);
                }

                area.Freeze();
                drawing.PushOpacity(FillOpacity);
                drawing.DrawGeometry(brush, null, area);
                drawing.Pop();

                var stroke = new StreamGeometry();
                using (var path = stroke.Open())
                {
                    path.BeginFigure(places[0], isFilled: false, isClosed: false);
                    path.PolyLineTo(places.GetRange(1, places.Count - 1), isStroked: true, isSmoothJoin: true);
                }

                stroke.Freeze();
                drawing.DrawGeometry(null, line, stroke);
            }
        }

        /// <summary>The line through the point, a dot on each series, and the box that says what they are.</summary>
        private void DrawMark(DrawingContext drawing, TrafficChartLayout layout, TrafficPoint point)
        {
            double x = Math.Round(layout.X(point.Middle)) + 0.5;
            drawing.DrawLine(Frozen(new Pen(this.LabelBrush, 1)), new Point(x, layout.Top), new Point(x, layout.Bottom));

            var ring = Frozen(new Pen(this.Surface, 2));
            drawing.DrawEllipse(this.ReceiveBrush, ring, new Point(x, layout.Y(point.ReceiveRate)), 5, 5);
            drawing.DrawEllipse(this.SendBrush, ring, new Point(x, layout.Y(point.SendRate)), 5, 5);

            var time = this.Text(TimeText(point), this.LabelBrush);
            var rows = new[]
            {
                (Brush: this.ReceiveBrush, Value: this.Text(TrafficText.Rate(point.ReceiveRate), this.TextBrush, bold: true), Name: this.Text(Localizer.Get("M.Traffic.Receive"), this.LabelBrush)),
                (Brush: this.SendBrush, Value: this.Text(TrafficText.Rate(point.SendRate), this.TextBrush, bold: true), Name: this.Text(Localizer.Get("M.Traffic.Send"), this.LabelBrush)),
            };

            const double Padding = 10;
            const double Swatch = 12;
            const double Gap = 8;
            double values = Math.Max(rows[0].Value.Width, rows[1].Value.Width);
            double names = Math.Max(rows[0].Name.Width, rows[1].Name.Width);
            double rowHeight = time.Height + 4;
            double width = (2 * Padding) + Math.Max(time.Width, Swatch + Gap + values + Gap + names);
            double height = (2 * Padding) + time.Height + (2 * rowHeight);

            // Beside the line, on whichever side there is room.
            double left = x + 12 + width <= this.RenderSize.Width ? x + 12 : Math.Max(0, x - 12 - width);
            drawing.DrawRoundedRectangle(this.Surface, Frozen(new Pen(this.GridBrush, 1)), new Rect(Math.Round(left) + 0.5, 4.5, width, height), 6, 6);

            double y = 4.5 + Padding;
            drawing.DrawText(time, new Point(left + Padding, y));
            y += time.Height + 4;
            foreach (var row in rows)
            {
                drawing.DrawRectangle(row.Brush, null, new Rect(left + Padding, y + (time.Height / 2) - 1, Swatch, 2));
                drawing.DrawText(row.Value, new Point(left + Padding + Swatch + Gap, y));
                drawing.DrawText(row.Name, new Point(left + Padding + Swatch + Gap + values + Gap, y));
                y += rowHeight;
            }
        }

        /// <summary>The stretch the point stands for, "12-24 09:15 – 09:30"; to the second when it is one reading.</summary>
        private static string TimeText(TrafficPoint point)
        {
            var from = point.From.ToLocalTime();
            var to = point.To.ToLocalTime();
            if (to - from < TimeSpan.FromMinutes(1))
            {
                return to.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            }

            string end = to.Date == from.Date ? "HH:mm" : "MM-dd HH:mm";
            return from.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) + " – " + to.ToString(end, CultureInfo.InvariantCulture);
        }

        private FormattedText Text(string text, Brush brush, bool bold = false)
        {
            var typeface = new Typeface(TextElement.GetFontFamily(this), FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
            return new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
    }
}
