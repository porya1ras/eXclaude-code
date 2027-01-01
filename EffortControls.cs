using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace StudioBridge
{
    /// <summary>A control at the end of a menu row. Its value can change while the menu stays open.</summary>
    internal abstract class RowControl : Canvas
    {
        protected const double ThumbSize = 14;
        protected const double Inset = 2;
        private static readonly Duration Slide = new Duration(TimeSpan.FromMilliseconds(150));
        private bool shown;

        protected RowControl(double width)
        {
            Width = width;
            Height = ThumbSize + 2 * Inset;
            VerticalAlignment = VerticalAlignment.Center;
        }

        /// <summary>Shows the value as it is now.</summary>
        internal void Refresh()
        {
            Draw();
            shown = true;
        }

        /// <summary>Moves the value with the arrow keys. Returns false if the control has no steps.</summary>
        internal virtual bool Step(int by) => false;

        protected abstract void Draw();

        /// <summary>Moves a part to its place: at once when the control appears, and smoothly after that.</summary>
        protected void Move(UIElement part, DependencyProperty property, double to)
        {
            if (shown) part.BeginAnimation(property, new DoubleAnimation(to, Slide));
            else part.SetValue(property, to);
        }

        protected Border Bar(double width, string color)
        {
            var bar = new Border { Width = width, Height = Height, CornerRadius = new CornerRadius(Height / 2) };
            bar.SetResourceReference(Border.BackgroundProperty, color);
            Children.Add(bar);
            return bar;
        }

        protected Ellipse Dot(double size, string color)
        {
            var dot = new Ellipse { Width = size, Height = size };
            dot.SetResourceReference(Shape.FillProperty, color);
            SetTop(dot, (Height - size) / 2);
            Children.Add(dot);
            return dot;
        }
    }

    /// <summary>The effort slider: a track with one notch per level. Click or drag to set the level.</summary>
    internal sealed class LevelSlider : RowControl
    {
        private const double NotchSize = 4;
        private readonly IReadOnlyList<string> levels;
        private readonly Func<string> current;
        private readonly Action<string> pick;
        private readonly Border fill;
        private readonly List<Ellipse> notches = new List<Ellipse>();
        private readonly Ellipse thumb;
        private int picked;

        internal LevelSlider(IReadOnlyList<string> levels, Func<string> current, Action<string> pick) : base(76)
        {
            this.levels = levels;
            this.current = current;
            this.pick = pick;
            Cursor = Cursors.Hand;
            ToolTip = "Click or drag to set effort level";
            Bar(Width, "Sb.Track");
            fill = Bar(0, "Sb.Effort");
            for (int index = 0; index < levels.Count; index++)
            {
                var notch = Dot(NotchSize, "Sb.Muted");
                SetLeft(notch, Place(index) + (ThumbSize - NotchSize) / 2);
                notches.Add(notch);
            }
            thumb = Dot(ThumbSize, "Sb.Muted");
            thumb.Fill = Brushes.White;
            Refresh();
        }

        // A level that is not in the list is drawn as the first one.
        private int Index
        {
            get
            {
                string level = current();
                for (int index = 0; index < levels.Count; index++) if (levels[index] == level) return index;
                return -1;
            }
        }

        private double Place(int index) => Inset + (levels.Count < 2 ? 0 : (Width - ThumbSize - 2 * Inset) * index / (levels.Count - 1));

        protected override void Draw()
        {
            int at = Math.Max(0, Index);
            Move(fill, WidthProperty, Place(at) + ThumbSize + Inset);
            Move(thumb, LeftProperty, Place(at));
            for (int index = 0; index < notches.Count; index++)
            {
                if (index < at) notches[index].Fill = Brushes.White;
                else notches[index].SetResourceReference(Shape.FillProperty, "Sb.Muted");
                notches[index].Opacity = index < at ? 0.55 : 0.4;
            }
        }

        internal override bool Step(int by)
        {
            int next = Index < 0 ? 0 : Index + by;
            if (next >= 0 && next < levels.Count) pick(levels[next]);
            return true;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            e.Handled = true;
            picked = -1;
            CaptureMouse();
            PickAt(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (IsMouseCaptured) PickAt(e);
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            e.Handled = true;
            ReleaseMouseCapture();
        }

        private void PickAt(MouseEventArgs e)
        {
            double part = Math.Max(0, Math.Min(1, e.GetPosition(this).X / Width));
            int index = (int)Math.Floor(part * (levels.Count - 1) + 0.5);
            if (index == picked) return;
            picked = index;
            pick(levels[index]);
        }
    }

    /// <summary>Shows whether something is on. The row that holds it does the switching.</summary>
    internal sealed class SwitchView : RowControl
    {
        private readonly Func<bool> isOn;
        private readonly Border track;
        private readonly Ellipse thumb;

        internal SwitchView(Func<bool> isOn) : base(32)
        {
            this.isOn = isOn;
            track = Bar(Width, "Sb.Track");
            thumb = Dot(ThumbSize, "Sb.Muted");
            thumb.RenderTransformOrigin = new Point(0.5, 0.5);
            Refresh();
        }

        protected override void Draw()
        {
            bool on = isOn();
            track.SetResourceReference(Border.BackgroundProperty, on ? "Sb.Ultracode" : "Sb.Track");
            if (on) thumb.Fill = Brushes.White;
            else thumb.SetResourceReference(Shape.FillProperty, "Sb.Muted");
            thumb.RenderTransform = on ? Transform.Identity : new ScaleTransform(0.8, 0.8);
            Move(thumb, LeftProperty, on ? Width - ThumbSize - Inset : Inset);
        }
    }
}
