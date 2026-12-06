using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ProAtmos.Desktop;

internal sealed class LayoutPreview : Control
{
    public static readonly StyledProperty<StudioLayout> LayoutProperty =
        AvaloniaProperty.Register<LayoutPreview, StudioLayout>(nameof(Layout));

    private static readonly IBrush Frame = Brush.Parse("#171B1D");
    private static readonly IBrush Pane = Brush.Parse("#252A2D");
    private static readonly IBrush ControlFill = Brush.Parse("#3D464C");
    private static readonly IBrush TextLine = Brush.Parse("#A2AFB2");
    private static readonly IBrush Accent = Brush.Parse("#A7E9C0");
    private static readonly Pen Outline = new(Brush.Parse("#596469"), 1);
    private static readonly Pen GridLine = new(Brush.Parse("#273135"), 1);
    private static readonly Pen Curve = new(Accent, 1.5);

    static LayoutPreview() => AffectsRender<LayoutPreview>(LayoutProperty);

    public StudioLayout Layout
    {
        get => GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        double scale = Math.Min(Bounds.Width / 250, Bounds.Height / 135);
        if (scale <= 0)
            return;
        double offsetX = (Bounds.Width - 250 * scale) / 2;
        double offsetY = (Bounds.Height - 135 * scale) / 2;
        Point PointAt(double x, double y) => new(offsetX + x * scale, offsetY + y * scale);
        void Box(IBrush brush, double x, double y, double w, double h, Pen? border = null) =>
            context.DrawRectangle(brush, border, new Rect(PointAt(x, y), new Size(w * scale, h * scale)), 2, 2);

        Box(Frame, 1, 1, 248, 133, Outline);
        Box(Pane, 3, 3, 244, 18);
        Box(Pane, 3, 118, 244, 14);
        Box(TextLine, 10, 124, 66, 2);
        Box(ControlFill, 210, 121, 30, 7);
        bool wide = Layout == StudioLayout.New;
        Box(ControlFill, wide ? 10 : 224, 8, 15, 8);
        Box(ControlFill, wide ? 30 : 40, 8, wide ? 85 : 128, 8);
        Box(Accent, wide ? 122 : 174, 8, 32, 8);
        Box(TextLine, wide ? 33 : 44, 11, 51, 2);

        if (wide)
        {
            Box(ControlFill, 10, 25, 117, 8);
            Box(TextLine, 14, 28, 62, 2);
            Box(ControlFill, 194, 25, 46, 8);
            for (int i = 0; i < 5; i++)
                Box(ControlFill, 10 + i * 47, 97, 40, 6);
            Box(ControlFill, 10, 107, 60, 6);
            Box(ControlFill, 76, 107, 105, 6);
        }
        else
        {
            Box(Pane, 188, 21, 59, 97);
            for (int i = 0; i < 6; i++)
                Box(ControlFill, 194, 30 + i * 12, 46, 7);
            Box(TextLine, 10, 102, 52, 2);
            Box(ControlFill, 10, 110, 169, 3);
        }

        double top = wide ? 38 : 28;
        double width = wide ? 230 : 168;
        double height = wide ? 53 : 68;
        Box(Frame, 10, top, width, height, Outline);
        for (int i = 1; i < 8; i++)
            context.DrawLine(GridLine, PointAt(10 + i * width / 8, top), PointAt(10 + i * width / 8, top + height));
        for (int i = 1; i < 4; i++)
            context.DrawLine(GridLine, PointAt(10, top + i * height / 4), PointAt(10 + width, top + i * height / 4));
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(PointAt(10, top + height * 0.66), false);
            path.CubicBezierTo(PointAt(10 + width * 0.18, top + height * 0.66),
                PointAt(10 + width * 0.20, top + height * 0.40), PointAt(10 + width * 0.35, top + height * 0.43));
            path.CubicBezierTo(PointAt(10 + width * 0.56, top + height * 0.45),
                PointAt(10 + width * 0.59, top + height * 0.65), PointAt(10 + width * 0.72, top + height * 0.50));
            path.CubicBezierTo(PointAt(10 + width * 0.83, top + height * 0.33),
                PointAt(10 + width * 0.93, top + height * 0.42), PointAt(10 + width, top + height * 0.45));
            path.EndFigure(false);
        }
        context.DrawGeometry(null, Curve, shape);
        context.DrawEllipse(Accent, null, PointAt(10 + width * 0.35, top + height * 0.43), 2.5 * scale, 2.5 * scale);
        context.DrawEllipse(Accent, null, PointAt(10 + width * 0.72, top + height * 0.50), 2.5 * scale, 2.5 * scale);
    }
}
