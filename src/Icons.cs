using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace CodexUsage
{
    public static class Icons
    {
        private static Viewbox MakePathIcon(string[] paths, Brush stroke, double size, double strokeWidth = 1.9)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            foreach (var d in paths)
            {
                var p = new Path
                {
                    Data = Geometry.Parse(d),
                    Stroke = stroke,
                    StrokeThickness = strokeWidth,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round
                };
                canvas.Children.Add(p);
            }
            return new Viewbox
            {
                Width = size,
                Height = size,
                Child = canvas,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
        }

        public static UIElement BrandMark(double size = 28)
        {
            var outer = new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(Math.Round(size * 0.27)),
                Background = ThemePalette.Brush("#171920"),
                BorderBrush = ThemePalette.Brush("#2F3542"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(Math.Round(size * 0.19)),
                VerticalAlignment = VerticalAlignment.Center
            };

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            double barH = Math.Max(2.5, Math.Round(size * 0.115, 1));
            double gap = Math.Max(2.0, Math.Round(size * 0.085, 1));
            var trackBg = ThemePalette.Brush("#272C36");

            stack.Children.Add(MakeMiniBar(0.84, ThemePalette.Brush("#34C77B"), trackBg, barH, 0));
            stack.Children.Add(MakeMiniBar(0.62, ThemePalette.Brush("#60A5FA"), trackBg, barH, gap));
            stack.Children.Add(MakeMiniBar(0.40, ThemePalette.Brush("#F59E0B"), trackBg, barH, gap));

            outer.Child = stack;
            return outer;
        }

        private static Grid MakeMiniBar(double ratio, Brush fill, Brush track, double h, double topMargin)
        {
            var g = new Grid { Height = h, Margin = new Thickness(0, topMargin, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0 - ratio, GridUnitType.Star) });

            var t = new Border { Background = track, CornerRadius = new CornerRadius(h / 2.0) };
            Grid.SetColumnSpan(t, 2);
            g.Children.Add(t);

            var f = new Border { Background = fill, CornerRadius = new CornerRadius(h / 2.0) };
            Grid.SetColumn(f, 0);
            g.Children.Add(f);
            return g;
        }

        public static UIElement Eye(Brush brush, double size = 14)
        {
            return MakePathIcon(new[]
            {
                "M2 12 C4.5 7 8 5 12 5 C16 5 19.5 7 22 12 C19.5 17 16 19 12 19 C8 19 4.5 17 2 12 Z",
                "M12 9 A3 3 0 1 0 12 15 A3 3 0 1 0 12 9"
            }, brush, size);
        }

        public static UIElement EyeOff(Brush brush, double size = 14)
        {
            return MakePathIcon(new[]
            {
                "M3 3 L21 21",
                "M10.6 10.6 A2.5 2.5 0 0 0 13.4 13.4",
                "M9.9 5.2 C10.6 5.07 11.3 5 12 5 C16 5 19.5 7 22 12 C21.2 13.6 20.1 15 18.8 16.1",
                "M6.6 6.6 C4.7 7.9 3.1 9.7 2 12 C4.5 17 8 19 12 19 C13.5 19 15 18.7 16.3 18.1"
            }, brush, size);
        }

        public static UIElement ListView(Brush brush, double size = 14)
        {
            return MakePathIcon(new[]
            {
                "M8 6 L20 6",
                "M8 12 L20 12",
                "M8 18 L20 18",
                "M4 6 L4.01 6",
                "M4 12 L4.01 12",
                "M4 18 L4.01 18"
            }, brush, size, 2.0);
        }

        public static UIElement GridView(Brush brush, double size = 14)
        {
            return MakePathIcon(new[]
            {
                "M3 3 L10 3 L10 10 L3 10 Z",
                "M14 3 L21 3 L21 10 L14 10 Z",
                "M3 14 L10 14 L10 21 L3 21 Z",
                "M14 14 L21 14 L21 21 L14 21 Z"
            }, brush, size, 1.8);
        }

        public static UIElement Refresh(Brush brush, double size = 14)
        {
            return MakePathIcon(new[]
            {
                "M20 11 A8 8 0 0 0 6.3 5.3 L4 7.6",
                "M4 4 L4 7.6 L7.6 7.6",
                "M4 13 A8 8 0 0 0 17.7 18.7 L20 16.4",
                "M20 20 L20 16.4 L16.4 16.4"
            }, brush, size, 1.9);
        }

        public static UIElement Plus(Brush brush, double size = 13)
        {
            return MakePathIcon(new[]
            {
                "M12 5 L12 19",
                "M5 12 L19 12"
            }, brush, size, 2.2);
        }

        public static UIElement Settings(Brush brush, double size = 15)
        {
            return MakePathIcon(new[]
            {
                "M12 9 A3 3 0 1 0 12 15 A3 3 0 1 0 12 9",
                "M19.4 15 A1.65 1.65 0 0 0 19.73 16.82 L19.79 16.88 A2 2 0 1 1 16.96 19.71 L16.9 19.65 A1.65 1.65 0 0 0 15.08 19.32 A1.65 1.65 0 0 0 14.08 20.83 L14.08 21 A2 2 0 1 1 10.08 21 L10.08 20.91 A1.65 1.65 0 0 0 9 19.4 A1.65 1.65 0 0 0 7.18 19.73 L7.12 19.79 A2 2 0 1 1 4.29 16.96 L4.35 16.9 A1.65 1.65 0 0 0 4.68 15.08 A1.65 1.65 0 0 0 3.17 14.08 L3 14.08 A2 2 0 1 1 3 10.08 L3.09 10.08 A1.65 1.65 0 0 0 4.6 9 A1.65 1.65 0 0 0 4.27 7.18 L4.21 7.12 A2 2 0 1 1 7.04 4.29 L7.1 4.35 A1.65 1.65 0 0 0 8.92 4.68 L9 4.68 A1.65 1.65 0 0 0 10 3.17 L10 3 A2 2 0 1 1 14 3 L14 3.09 A1.65 1.65 0 0 0 15 4.6 A1.65 1.65 0 0 0 16.82 4.27 L16.88 4.21 A2 2 0 1 1 19.71 7.04 L19.65 7.1 A1.65 1.65 0 0 0 19.32 8.92 L19.32 9 A1.65 1.65 0 0 0 20.83 10 L21 10 A2 2 0 1 1 21 14 L20.91 14 A1.65 1.65 0 0 0 19.4 15 Z"
            }, brush, size, 1.7);
        }

        public static UIElement Sparkles(Brush brush, double size = 13)
        {
            return MakePathIcon(new[]
            {
                "M12 3 L13.8 8.8 L19.5 10.5 L13.8 12.2 L12 18 L10.2 12.2 L4.5 10.5 L10.2 8.8 Z",
                "M19 3 L19.6 4.8 L21.4 5.4 L19.6 6 L19 7.8 L18.4 6 L16.6 5.4 L18.4 4.8 Z"
            }, brush, size, 1.7);
        }

        public static UIElement Clock(Brush brush, double size = 13)
        {
            return MakePathIcon(new[]
            {
                "M12 3 A9 9 0 1 0 12 21 A9 9 0 1 0 12 3",
                "M12 7 L12 12 L15.5 14"
            }, brush, size, 1.9);
        }

        public static UIElement SwitchArrows(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M16 3 L20 7 L16 11",
                "M20 7 L4 7",
                "M8 21 L4 17 L8 13",
                "M4 17 L20 17"
            }, brush, size, 2.0);
        }

        public static UIElement Check(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M20 6 L9 17 L4 12"
            }, brush, size, 2.3);
        }

        public static UIElement ChevronDown(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M6 9 L12 15 L18 9"
            }, brush, size, 2.1);
        }

        public static UIElement ChevronRight(Brush brush, double size = 13)
        {
            return MakePathIcon(new[]
            {
                "M9 6 L15 12 L9 18"
            }, brush, size, 2.0);
        }

        public static UIElement Zap(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M13 2 L4 14 L11 14 L10 22 L20 10 L13 10 Z"
            }, brush, size, 1.9);
        }

        public static UIElement Download(Brush brush, double size = 13)
        {
            return MakePathIcon(new[]
            {
                "M21 15 L21 19 A2 2 0 0 1 19 21 L5 21 A2 2 0 0 1 3 19 L3 15",
                "M7 10 L12 15 L17 10",
                "M12 15 L12 3"
            }, brush, size, 1.9);
        }

        public static UIElement ArrowLeft(Brush brush, double size = 14)
        {
            return MakePathIcon(new[]
            {
                "M19 12 L5 12",
                "M11 6 L5 12 L11 18"
            }, brush, size, 2.0);
        }

        public static UIElement ArrowUp(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M12 19 L12 5",
                "M6 11 L12 5 L18 11"
            }, brush, size, 2.0);
        }

        public static UIElement ArrowDown(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M12 5 L12 19",
                "M6 13 L12 19 L18 13"
            }, brush, size, 2.0);
        }

        public static UIElement ExternalLink(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M15 3 L21 3 L21 9",
                "M10 14 L21 3",
                "M18 13 L18 19 A2 2 0 0 1 16 21 L5 21 A2 2 0 0 1 3 19 L3 8 A2 2 0 0 1 5 6 L11 6"
            }, brush, size, 1.9);
        }

        public static UIElement Terminal(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M4 17 L10 11 L4 5",
                "M12 19 L20 19"
            }, brush, size, 2.0);
        }

        public static UIElement Edit(Brush brush, double size = 12)
        {
            return MakePathIcon(new[]
            {
                "M11 4 L4 4 A2 2 0 0 0 2 6 L2 20 A2 2 0 0 0 4 22 L18 22 A2 2 0 0 0 20 20 L20 13",
                "M18.5 2.5 A2.12 2.12 0 0 1 21.5 5.5 L12 15 L8 16 L9 12 Z"
            }, brush, size, 1.9);
        }
    }
}
