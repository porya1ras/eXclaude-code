using System.Collections.Generic;
using System.Windows;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace StudioBridge
{
    /// <summary>Line icons on a 16-pixel grid. They take the text color of the control that holds them.</summary>
    internal static class Icons
    {
        private static readonly Dictionary<string, string> Paths = new Dictionary<string, string>
        {
            ["plus"] = "M8,3 V13 M3,8 H13",
            ["send"] = "M8,13 V3.5 M3.8,7.5 L8,3.3 L12.2,7.5",
            ["stop"] = "M4.5,4.5 H11.5 V11.5 H4.5 Z",
            ["slash"] = "M4,2.5 H12 A1.5,1.5 0 0 1 13.5,4 V12 A1.5,1.5 0 0 1 12,13.5 H4 A1.5,1.5 0 0 1 2.5,12 V4 A1.5,1.5 0 0 1 4,2.5 Z M9.5,5 L6.5,11",
            ["history"] = "M3.2,5.2 A5.6,5.6 0 1 1 2.5,8.6 M2.8,2.6 V5.4 H5.6 M8,5.2 V8.2 L10,9.4",
            ["clock"] = "M8,2.3 A5.7,5.7 0 1 1 7.99,2.3 Z M8,4.9 V8.1 L10.1,9.3",
            ["expand"] = "M2.5,6 V4 A1.5,1.5 0 0 1 4,2.5 H6 M10,2.5 H12 A1.5,1.5 0 0 1 13.5,4 V6 M13.5,10 V12 A1.5,1.5 0 0 1 12,13.5 H10 M6,13.5 H4 A1.5,1.5 0 0 1 2.5,12 V10",
            ["bookmark"] = "M3.5,3.6 A1.4,1.4 0 0 1 4.9,2.2 H11.1 A1.4,1.4 0 0 1 12.5,3.6 V14 L8,10.8 L3.5,14 Z",
            ["bookmarked"] = "M3.5,3.6 A1.4,1.4 0 0 1 4.9,2.2 H11.1 A1.4,1.4 0 0 1 12.5,3.6 V14 L8,10.8 L3.5,14 Z",
            ["copy"] = "M3.8,2.5 H8.7 A1.3,1.3 0 0 1 10,3.8 V8.7 A1.3,1.3 0 0 1 8.7,10 H3.8 A1.3,1.3 0 0 1 2.5,8.7 V3.8 A1.3,1.3 0 0 1 3.8,2.5 Z M10,6 H12.2 A1.3,1.3 0 0 1 13.5,7.3 V12.2 A1.3,1.3 0 0 1 12.2,13.5 H7.3 A1.3,1.3 0 0 1 6,12.2 V10",
            ["mic"] = "M8,2 A2.2,2.2 0 0 1 10.2,4.2 V7.3 A2.2,2.2 0 0 1 5.8,7.3 V4.2 A2.2,2.2 0 0 1 8,2 Z M3.6,7.4 A4.4,4.4 0 0 0 12.4,7.4 M8,11.8 V14",
            ["back"] = "M9.7,4.5 L6.2,8 L9.7,11.5",
            ["agents"] = "M3.8,2.6 A1.7,1.7 0 1 1 3.79,2.6 Z M12.2,10 A1.7,1.7 0 1 1 12.19,10 Z M5.5,4.3 H10 A1.9,1.9 0 0 1 10,8.1 H6 A1.9,1.9 0 0 0 6,11.9 H10.5",
            ["down"] = "M4.5,6.3 L8,9.8 L11.5,6.3",
            ["right"] = "M6.3,4.5 L9.8,8 L6.3,11.5",
            ["check"] = "M3.5,8.5 L6.5,11.5 L12.5,4.8",
            ["close"] = "M4.5,4.5 L11.5,11.5 M11.5,4.5 L4.5,11.5",
            ["file"] = "M4,2.5 H9 L12,5.5 V13.5 H4 Z M9,2.5 V5.5 H12",
            ["code"] = "M5.5,4.5 L2,8 L5.5,11.5 M10.5,4.5 L14,8 L10.5,11.5",
            ["hidden"] = "M2,8 C4,4.8 6,3.8 8,3.8 C10,3.8 12,4.8 14,8 C12,11.2 10,12.2 8,12.2 C6,12.2 4,11.2 2,8 Z M3,13 L13,3",
            ["image"] = "M2.5,3.5 H13.5 V12.5 H2.5 Z M3,11.5 L6.3,8 L8.6,10.3 L10.3,8.8 L13,11.5 M10.5,6 h0.1",
            ["ask"] = "M8,2.5 L13,4.5 V8 C13,11 11,12.8 8,13.8 C5,12.8 3,11 3,8 V4.5 Z",
            ["edit"] = "M10.8,2.8 L13.2,5.2 L5.6,12.8 L2.8,13.2 L3.2,10.4 Z",
            ["write"] = "M8.8,4.8 L11.2,7.2 L5,13.4 L2.3,13.7 L2.6,11 Z M12.3,1.6 C12.5,3 13,3.5 14.4,3.7 C13,3.9 12.5,4.4 12.3,5.8 C12.1,4.4 11.6,3.9 10.2,3.7 C11.6,3.5 12.1,3 12.3,1.6 Z",
            ["plan"] = "M6.5,4 H13.5 M6.5,8 H13.5 M6.5,12 H13.5 M2.8,4 h0.6 M2.8,8 h0.6 M2.8,12 h0.6",
            ["auto"] = "M8,2.3 A5.7,5.7 0 1 1 7.99,2.3 Z M5.7,10.6 L8,5.2 L10.3,10.6 M6.5,8.9 H9.5",
            ["effort"] = "M1,8 H2 M2,5.5 H4.2 V10.5 H2 Z M4.2,4 H6.5 V12 H4.2 Z M6.5,8 H9.5 M9.5,4 H11.8 V12 H9.5 Z M11.8,5.5 H14 V10.5 H11.8 Z M14,8 H15",
            ["ultracode"] = "M10.39,9.58 a4,4 0 0 1 -3.89,4.92 v-3.2 m3.89,-1.72 a9.99,9.99 0 0 0 4.11,-8.08 A9.99,9.99 0 0 0 6.42,5.61 m3.97,3.97 a9.95,9.95 0 0 1 -3.89,1.72 m-0.08,-5.69 a4,4 0 0 0 -4.92,3.89 h3.2 m1.72,-3.89 a9.95,9.95 0 0 0 -1.72,3.89 m1.8,1.8 c-0.07,0.01 -0.14,0.03 -0.21,0.04 a10.06,10.06 0 0 1 -1.63,-1.63 a9.93,9.93 0 0 1 0.04,-0.21 m-1.49,1.59 a3,3 0 0 0 -1.17,2.87 a3,3 0 0 0 2.87,-1.17 M11,6 a1,1 0 1 1 -2,0 a1,1 0 0 1 2,0 Z",
            ["warning"] = "M8,2.8 L14,13 H2 Z M8,6.5 V9.5 M8,11.2 v0.1",
            ["diff"] = "M2.5,3 H7 V13 H2.5 Z M9,3 H13.5 V13 H9 Z",
            ["search"] = "M7,2.8 A4.2,4.2 0 1 1 6.99,2.8 Z M10.2,10.2 L13.5,13.5",
            ["model"] = "M4.5,4.5 H11.5 V11.5 H4.5 Z M6.5,2.5 V4.5 M9.5,2.5 V4.5 M6.5,11.5 V13.5 M9.5,11.5 V13.5 M2.5,6.5 H4.5 M2.5,9.5 H4.5 M11.5,6.5 H13.5 M11.5,9.5 H13.5",
            ["cloud"] = "M4.6,12.5 A2.8,2.8 0 0 1 4.4,6.9 A3.8,3.8 0 0 1 11.7,7.2 A2.7,2.7 0 0 1 11.4,12.5 Z",
            ["computer"] = "M2.5,3.5 H13.5 V10.5 H2.5 Z M8,10.5 V13.3 M5.5,13.3 H10.5",
            ["usage"] = "M3,13 V8.5 M8,13 V3 M13,13 V6",
            ["leave"] = "M6.5,2.8 H3.8 A1,1 0 0 0 2.8,3.8 V12.2 A1,1 0 0 0 3.8,13.2 H6.5 M10,5 L13,8 L10,11 M13,8 H6.5",
            ["person"] = "M8,2.8 A2.6,2.6 0 1 1 7.99,2.8 Z M3,13.5 C3.4,10.6 5.4,9.6 8,9.6 C10.6,9.6 12.6,10.6 13,13.5"
        };

        internal static FrameworkElement Create(string name, double size = 16)
        {
            var shape = new Path
            {
                Data = Geometry.Parse(Paths[name]), StrokeThickness = 1.25,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            };
            var color = new Binding { Path = new PropertyPath(TextElement.ForegroundProperty), RelativeSource = RelativeSource.Self };
            shape.SetBinding(Shape.StrokeProperty, color);
            if (name == "stop" || name == "bookmarked") shape.SetBinding(Shape.FillProperty, color);
            var canvas = new System.Windows.Controls.Canvas { Width = 16, Height = 16 };
            canvas.Children.Add(shape);
            return new System.Windows.Controls.Viewbox { Width = size, Height = size, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
        }
    }
}
