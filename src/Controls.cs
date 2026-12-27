using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Raqib
{
    static class Draw
    {
        public static DependencyProperty Prop<TOwner, T>(string name, T value)
        {
            return DependencyProperty.Register(name, typeof(T), typeof(TOwner),
                new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
        }
    }

    /// A switch that asks instead of flipping: the answer moves it. Screen readers flip a switch without a
    /// click, so the request is raised here, where the mouse, the keyboard and they all pass.
    public class Switch : System.Windows.Controls.Primitives.ToggleButton
    {
        public static readonly RoutedEvent AskedEvent = EventManager.RegisterRoutedEvent(
            "Asked", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(Switch));
        protected override void OnToggle() { RaiseEvent(new RoutedEventArgs(AskedEvent, this)); }
    }

    /// How much of the whole one item is.
    public class ShareBar : FrameworkElement
    {
        public static readonly DependencyProperty ValueProperty = Draw.Prop<ShareBar, double>("Value", 0);
        public static readonly DependencyProperty FillProperty = Draw.Prop<ShareBar, Brush>("Fill", null);
        public static readonly DependencyProperty TrackProperty = Draw.Prop<ShareBar, Brush>("Track", null);
        public double Value { get { return (double)GetValue(ValueProperty); } set { SetValue(ValueProperty, value); } }
        public Brush Fill { get { return (Brush)GetValue(FillProperty); } set { SetValue(FillProperty, value); } }
        public Brush Track { get { return (Brush)GetValue(TrackProperty); } set { SetValue(TrackProperty, value); } }

        protected override void OnRender(DrawingContext c)
        {
            double w = ActualWidth, h = ActualHeight, r = h / 2;
            c.DrawRoundedRectangle(Track, null, new Rect(0, 0, w, h), r, r);
            var v = Math.Max(0, Math.Min(1, Value));
            if (v <= 0) return;
            c.PushClip(new RectangleGeometry(new Rect(0, 0, w, h), r, r));
            c.DrawRoundedRectangle(Fill, null, new Rect(0, 0, Math.Max(3, w * v), h), r, r);
            c.Pop();
        }
    }

    public class DayValue
    {
        public DateTime Day;
        public long Bytes;
        public bool Selected;
        public bool Unknown;
    }

    /// One bar a day. The day pointed at says its amount; a click picks it.
    public class DayBars : FrameworkElement
    {
        public static readonly DependencyProperty ItemsProperty = Draw.Prop<DayBars, IList<DayValue>>("Items", null);
        public static readonly DependencyProperty FillProperty = Draw.Prop<DayBars, Brush>("Fill", null);
        public static readonly DependencyProperty DimProperty = Draw.Prop<DayBars, Brush>("Dim", null);
        public static readonly DependencyProperty LabelProperty = Draw.Prop<DayBars, Brush>("Label", null);
        public IList<DayValue> Items { get { return (IList<DayValue>)GetValue(ItemsProperty); } set { SetValue(ItemsProperty, value); } }
        public Brush Fill { get { return (Brush)GetValue(FillProperty); } set { SetValue(FillProperty, value); } }
        public Brush Dim { get { return (Brush)GetValue(DimProperty); } set { SetValue(DimProperty, value); } }
        public Brush Label { get { return (Brush)GetValue(LabelProperty); } set { SetValue(LabelProperty, value); } }
        public bool CanPick { get; set; }
        public event Action<DateTime> Picked;

        public static readonly string[] Names = { "الأحد", "الإثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };
        readonly ToolTip tip = new ToolTip { Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        int over = -1;

        public DayBars()
        {
            ToolTipService.SetInitialShowDelay(this, 0);
            ToolTipService.SetBetweenShowDelay(this, 0);
        }

        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            Focusable = CanPick;
            if (CanPick) Cursor = Cursors.Hand;
        }

        int At(double x) { return Items == null || Items.Count == 0 ? -1 : Math.Max(0, Math.Min(Items.Count - 1, (int)(x / ActualWidth * Items.Count))); }

        public static string Amount(DayValue v) { return v.Unknown ? "لم تُقرأ بعد" : Say.Bytes(v.Bytes); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = At(e.GetPosition(this).X);
            if (i == over || i < 0) return;
            over = i;
            tip.PlacementTarget = this;
            tip.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
            tip.VerticalOffset = -34;
            tip.HorizontalOffset = 0;
            tip.Content = Names[(int)Items[i].Day.DayOfWeek] + "  " + Amount(Items[i]);
            ToolTip = tip;
            tip.IsOpen = true;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            over = -1;
            tip.IsOpen = false;
            InvalidateVisual();
        }

        void Pick(int i)
        {
            if (CanPick && Picked != null && i >= 0 && i < Items.Count) Picked(Items[i].Day);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { Pick(At(e.GetPosition(this).X)); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!CanPick || Items == null) return;
            // Right to left: the left arrow moves toward today.
            int step = e.Key == Key.Left ? 1 : e.Key == Key.Right ? -1 : 0;
            if (step == 0) return;
            int now = Items.ToList().FindIndex(v => v.Selected);
            Pick(now < 0 ? Items.Count - 1 : now + step);
            e.Handled = true;
        }

        protected override void OnRender(DrawingContext c)
        {
            c.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight));
            if (Items == null || Items.Count == 0) return;
            const double text = 24;
            double slot = ActualWidth / Items.Count, plot = ActualHeight - text;
            double bar = Math.Min(24, slot - 8);
            long top = Math.Max(1, Items.Max(v => v.Bytes));
            var face = new Typeface(new FontFamily("pack://application:,,,/fonts/#IBM Plex Sans Arabic"),
                FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var bold = new Typeface(face.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            for (int i = 0; i < Items.Count; i++)
            {
                var v = Items[i];
                double h = v.Bytes == 0 ? 2 : Math.Max(4, plot * v.Bytes / top), x = i * slot + (slot - bar) / 2, y = plot - h;
                var strong = v.Selected || i == over || !CanPick;
                if (h > 4)
                {
                    var g = new StreamGeometry();
                    using (var s = g.Open())
                    {
                        s.BeginFigure(new Point(x, plot), true, true);
                        s.LineTo(new Point(x, y + 4), false, false);
                        s.ArcTo(new Point(x + 4, y), new Size(4, 4), 0, false, SweepDirection.Clockwise, false, false);
                        s.LineTo(new Point(x + bar - 4, y), false, false);
                        s.ArcTo(new Point(x + bar, y + 4), new Size(4, 4), 0, false, SweepDirection.Clockwise, false, false);
                        s.LineTo(new Point(x + bar, plot), false, false);
                    }
                    c.DrawGeometry(strong ? Fill : Dim, null, g);
                }
                else c.DrawRectangle(strong ? Fill : Dim, null, new Rect(x, y, bar, h));
#pragma warning disable 618
                var t = new FormattedText(v.Day == DateTime.Today ? "اليوم" : Names[(int)v.Day.DayOfWeek].Substring(2),
                    CultureInfo.GetCultureInfo("ar"), FlowDirection.RightToLeft, v.Selected ? bold : face, 11, Label);
#pragma warning restore 618
                t.TextAlignment = TextAlignment.Center;
                c.PushOpacity(strong || v.Selected ? 1 : .8);
                // A right-to-left window mirrors its drawings; mirror the words back.
                double mid = i * slot + slot / 2;
                bool flip = FlowDirection == FlowDirection.RightToLeft;
                if (flip) c.PushTransform(new ScaleTransform(-1, 1, mid, 0));
                c.DrawText(t, new Point(mid, plot + 6));
                if (flip) c.Pop();
                c.Pop();
            }
            if (IsKeyboardFocused)
                c.DrawRoundedRectangle(null, new Pen(Fill, 2), new Rect(-4, -4, ActualWidth + 8, ActualHeight + 8), 8, 8);
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) { InvalidateVisual(); }
    }

    /// The speed over the last minute.
    public class Spark : FrameworkElement
    {
        public static readonly DependencyProperty StrokeProperty = Draw.Prop<Spark, Brush>("Stroke", null);
        public Brush Stroke { get { return (Brush)GetValue(StrokeProperty); } set { SetValue(StrokeProperty, value); } }
        const int Seconds = 60;
        readonly Queue<double> values = new Queue<double>();

        public void Push(double v)
        {
            values.Enqueue(v);
            if (values.Count > Seconds) values.Dequeue();
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext c)
        {
            if (values.Count < 2) return;
            // A floor keeps background chatter from looking like a peak.
            double top = Math.Max(20000, values.Max()), step = ActualWidth / (Seconds - 1), h = ActualHeight - 2;
            int first = Seconds - values.Count;
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                int i = first;
                foreach (var v in values)
                {
                    var p = new Point(i * step, 1 + h - h * v / top);
                    if (i == first) s.BeginFigure(p, false, false); else s.LineTo(p, true, true);
                    i++;
                }
            }
            c.DrawGeometry(null, new Pen(Stroke, 2) { LineJoin = PenLineJoin.Round }, g);
        }
    }
}
