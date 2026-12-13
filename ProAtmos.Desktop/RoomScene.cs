using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using ProAtmos.Direct;

namespace ProAtmos.Desktop;

internal sealed class RoomScene : Control
{
    private static readonly IBrush Ink = Brush.Parse("#53E2CF");
    private static readonly Pen GridPen = new(Brush.Parse("#415F77"), 1);
    private static readonly Pen ActivePen = new(Ink, 2.4);
    private static readonly Pen Ray = new(Brush.Parse("#829FB5"), 1, new DashStyle([4, 5], 0));
    private static readonly Pen Listener = new(Brush.Parse("#EEF6FF"), 2);
    private int depth;
    private RoomStyle style;
    private IPointer? pointer;
    internal event Action<int>? Changed;

    internal void Update(int next, RoomStyle room)
    {
        if (depth == next && style == room) return;
        depth = next;
        style = room;
        InvalidateVisual();
    }

    private Point Center => new(Bounds.Width / 2, Bounds.Height - 14);
    private double Radius => Math.Max(1, Math.Min(Center.X - 12, Center.Y - 17));
    private double Stretch => Math.Clamp((Center.X - 12) / Radius, 1, 1.65);

    public override void Render(DrawingContext dc)
    {
        if (Bounds.Width < 80 || Bounds.Height < 84) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(Bounds.Size));
        var origin = Center;
        double r = Radius;
        double x = Stretch * r;
        Point At(double radius, double angle) => new(origin.X + x * radius * Math.Sin(angle),
            origin.Y - r * radius * Math.Cos(angle));
        void Arc(double radius, Pen pen)
        {
            var path = new StreamGeometry();
            using (var ctx = path.Open())
            {
                ctx.BeginFigure(At(radius, -Math.PI / 2), false);
                ctx.ArcTo(At(radius, Math.PI / 2), new Size(x * radius, r * radius), 0,
                    false, SweepDirection.Clockwise);
                ctx.EndFigure(false);
            }
            dc.DrawGeometry(null, pen, path);
        }
        for (int n = 0; n <= 5; n++) Arc(.3 + .14 * n, GridPen);
        for (int n = -12; n <= 12; n++)
            dc.DrawLine(GridPen, At(.99, n * Math.PI / 24), At(n % 3 == 0 ? 1.046 : 1.012, n * Math.PI / 24));
        double current = .30 + .007 * depth;
        Arc(current, ActivePen);
        dc.DrawEllipse(Brushes.White, null, At(current, .38), 5, 5);
        double scale = Math.Min(1, r / 145);
        foreach (int side in new[] { -1, 1 })
        {
            dc.DrawLine(GridPen, new(origin.X + side * 41 * scale, origin.Y), At(1.02, side * Math.PI / 2));
            double a = side * (style == RoomStyle.Wide ? 1.08 : .78);
            var speaker = At(.62, a);
            dc.DrawLine(Ray, At(.21, a), speaker);
            dc.DrawEllipse(Ink, null, speaker, 4.5, 4.5);
            var label = new FormattedText(side < 0 ? "L" : "R", System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, Typeface.Default, 13, Brushes.White);
            dc.DrawText(label, speaker + new Vector(side * 16 - label.Width / 2, -label.Height / 2));
        }
        using (dc.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y)))
        {
            dc.DrawEllipse(null, Listener, new(0, -21), 11, 13);
            dc.DrawGeometry(null, Listener, Geometry.Parse("M-17,-20 A17,17 0 0 1 17,-20 M-17,-24 H-14 V-14 H-17 Q-20,-19 -17,-24 M17,-24 H14 V-14 H17 Q20,-19 17,-24 M-23,1 Q-22,-7 0,-7 Q22,-7 23,1"));
        }
    }

    private void Adjust(Point point)
    {
        var offset = point - Center;
        double radial = Math.Sqrt(Math.Pow(offset.X / Stretch, 2) + offset.Y * offset.Y) / Radius;
        Changed?.Invoke((int)Math.Round(Math.Clamp((radial - .3) / .007, 0, 100)));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        pointer = e.Pointer;
        pointer.Capture(this);
        Adjust(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (pointer == e.Pointer) Adjust(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (pointer == e.Pointer) pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => pointer = null;
}
