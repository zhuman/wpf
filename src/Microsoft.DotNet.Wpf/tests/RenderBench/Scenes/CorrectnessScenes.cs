using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using WpfRenderBench.Interop;
using WpfRenderBench.Shaders;
using WpfRenderBench.Tests;

namespace WpfRenderBench.Scenes
{
    public sealed record VisualSceneDefinition(
        string Name,
        string Description,
        int Width,
        int Height,
        Func<FrameworkElement> BuildContent,
        bool IsLayeredTransparentWindow = false);

    public static class CorrectnessScenes
    {
        public static IReadOnlyList<VisualSceneDefinition> GetAll() => new[]
        {
            new VisualSceneDefinition("01_BasicShapesAndBrushes", "Solid, Linear/Radial gradients (Pad/Reflect/Repeat), stroke caps/joins/dashes, EvenOdd vs Nonzero, Aliased vs AA", 800, 600, BuildBasicShapesAndBrushes),
            new VisualSceneDefinition("02_ComplexPathsAndClipping", "Nested Bezier PathGeometry clips, CombinedGeometry booleans, OpacityMask, nested group Opacity", 800, 600, BuildComplexPathsAndClipping),
            new VisualSceneDefinition("03_TextAndClearType", "ClearType (opaque & ClearTypeHint transparent), Grayscale, Aliased, rotated text, multilingual & Color Emoji", 800, 600, BuildTextAndClearType),
            new VisualSceneDefinition("04_TransformsAndTileBrushes", "MatrixTransform, VisualBrush (FlipXY), DrawingBrush, ImageBrush (Nearest vs HighQuality), BitmapCache", 800, 600, BuildTransformsAndTileBrushes),
            new VisualSceneDefinition("05_EffectsAndCustomShaders", "BlurEffect, DropShadowEffect, compiled ps_2_0 InvertTintEffect & ps_3_0 WaveDistortEffect", 800, 600, BuildEffectsAndCustomShaders),
            new VisualSceneDefinition("06_Viewport3DAndLights", "PerspectiveCamera, lit MeshGeometry3D sphere & cube, Ambient/Directional/Point lights, Viewport2DVisual3D", 800, 600, BuildViewport3DAndLights),
            new VisualSceneDefinition("07_AllowsTransparencyLayered", "Per-pixel alpha AllowsTransparency=True rounded translucent card & drop shadow over backdrop", 800, 600, BuildAllowsTransparencyLayered, IsLayeredTransparentWindow: true),
            new VisualSceneDefinition("08_SubpixelGridAndEdgeCases", "1px SnapsToDevicePixels gridlines, GuidelineSet, subpixel arcs, concentric thin ellipses, degenerate caps", 800, 600, BuildSubpixelGridAndEdgeCases),
            new VisualSceneDefinition("09_GraphicsSurfaceImageInterop", "Live GPU GraphicsSurfaceImage v2: D3D12 FlipChainZeroCopy, D3D11.4 Shared Fence, 4x MSAA + Straight Alpha, HDR FP16 + 10-bit", 800, 600, BuildGraphicsSurfaceImageInterop),
            new VisualSceneDefinition("10_WucStage2SandwichAndLayered", "Stage 2 WUC Sandwich: WPF backdrop < SwapChainSurfaceHost + CompositionVisualHost + Custom WUC Visual < Lazy WPF translucent overlay", 800, 600, BuildWucStage2Sandwich),
        };

        private static FrameworkElement BuildBasicShapesAndBrushes()
        {
            var canvas = new Canvas { Width = 800, Height = 600, Background = new SolidColorBrush(Color.FromRgb(245, 247, 250)) };

            // Row 1: Gradient spread modes (Pad, Reflect, Repeat) + RadialGradient
            GradientSpreadMethod[] spreads = { GradientSpreadMethod.Pad, GradientSpreadMethod.Reflect, GradientSpreadMethod.Repeat };
            for (int i = 0; i < 3; i++)
            {
                var lg = new LinearGradientBrush
                {
                    StartPoint = new Point(0.2, 0.2),
                    EndPoint = new Point(0.6, 0.6),
                    SpreadMethod = spreads[i],
                };
                lg.GradientStops.Add(new GradientStop(Color.FromRgb(30, 100, 220), 0.0));
                lg.GradientStops.Add(new GradientStop(Color.FromRgb(240, 195, 40), 0.5));
                lg.GradientStops.Add(new GradientStop(Color.FromRgb(210, 45, 90), 1.0));

                var rect = new Rectangle { Width = 170, Height = 110, RadiusX = 14, RadiusY = 14, Fill = lg, Stroke = Brushes.Black, StrokeThickness = 2 };
                Canvas.SetLeft(rect, 20 + i * 190);
                Canvas.SetTop(rect, 20);
                canvas.Children.Add(rect);
            }

            var radial = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.3, 0.3),
                RadiusX = 0.55,
                RadiusY = 0.55,
            };
            radial.GradientStops.Add(new GradientStop(Colors.White, 0.0));
            radial.GradientStops.Add(new GradientStop(Color.FromRgb(40, 180, 150), 0.55));
            radial.GradientStops.Add(new GradientStop(Color.FromRgb(15, 50, 90), 1.0));
            var orb = new Ellipse { Width = 170, Height = 110, Fill = radial, Stroke = Brushes.DarkSlateGray, StrokeThickness = 2 };
            Canvas.SetLeft(orb, 590);
            Canvas.SetTop(orb, 20);
            canvas.Children.Add(orb);

            // Row 2: EvenOdd vs Nonzero self-intersecting stars + Stroke caps/joins/dashes
            var starEo = new Path
            {
                Data = GeometryHitTestSuite.CreateFivePointStar(new Point(110, 240), 80, FillRule.EvenOdd),
                Fill = new SolidColorBrush(Color.FromRgb(230, 90, 60)),
                Stroke = Brushes.MidnightBlue,
                StrokeThickness = 3.5,
                StrokeLineJoin = PenLineJoin.Miter,
            };
            var starNz = new Path
            {
                Data = GeometryHitTestSuite.CreateFivePointStar(new Point(290, 240), 80, FillRule.Nonzero),
                Fill = new SolidColorBrush(Color.FromRgb(60, 150, 230)),
                Stroke = Brushes.MidnightBlue,
                StrokeThickness = 3.5,
                StrokeLineJoin = PenLineJoin.Round,
            };
            canvas.Children.Add(starEo);
            canvas.Children.Add(starNz);

            // Stroke caps & dashes
            PenLineCap[] caps = { PenLineCap.Flat, PenLineCap.Round, PenLineCap.Square, PenLineCap.Triangle };
            for (int i = 0; i < caps.Length; i++)
            {
                var line = new Line
                {
                    X1 = 410, Y1 = 175 + i * 38,
                    X2 = 760, Y2 = 175 + i * 38,
                    Stroke = new SolidColorBrush(Color.FromRgb((byte)(40 + i * 50), 70, (byte)(200 - i * 35))),
                    StrokeThickness = 14,
                    StrokeStartLineCap = caps[i],
                    StrokeEndLineCap = caps[i],
                    StrokeDashCap = caps[i],
                    StrokeDashArray = i % 2 == 1 ? new DoubleCollection { 3.0, 1.8, 0.6, 1.8 } : null,
                };
                canvas.Children.Add(line);
            }

            // Row 3: AntiAliased vs Aliased diagonal thin lines & smooth Bezier fan
            var aaCanvas = new Canvas { Width = 360, Height = 200, Background = Brushes.White };
            RenderOptions.SetEdgeMode(aaCanvas, EdgeMode.Unspecified);
            var aliasedCanvas = new Canvas { Width = 360, Height = 200, Background = Brushes.White };
            RenderOptions.SetEdgeMode(aliasedCanvas, EdgeMode.Aliased);

            for (int i = 0; i < 18; i++)
            {
                double angle = i * 5.0 * Math.PI / 180.0;
                double x2 = 20 + 320 * Math.Cos(angle);
                double y2 = 180 - 165 * Math.Sin(angle);
                aaCanvas.Children.Add(new Line { X1 = 20, Y1 = 180, X2 = x2, Y2 = y2, Stroke = Brushes.DarkBlue, StrokeThickness = 1.25 });
                aliasedCanvas.Children.Add(new Line { X1 = 20, Y1 = 180, X2 = x2, Y2 = y2, Stroke = Brushes.DarkRed, StrokeThickness = 1.25 });
            }

            Canvas.SetLeft(aaCanvas, 20);
            Canvas.SetTop(aaCanvas, 365);
            Canvas.SetLeft(aliasedCanvas, 410);
            Canvas.SetTop(aliasedCanvas, 365);
            canvas.Children.Add(aaCanvas);
            canvas.Children.Add(aliasedCanvas);

            return canvas;
        }

        private static FrameworkElement BuildComplexPathsAndClipping()
        {
            var canvas = new Canvas { Width = 800, Height = 600, Background = new SolidColorBrush(Color.FromRgb(28, 32, 42)) };

            // 1. Nested Bezier PathGeometry Clip
            var clippedHost = new Canvas
            {
                Width = 340,
                Height = 240,
                Clip = Geometry.Parse("M 170,10 C 310,10 340,120 260,210 C 180,250 60,220 20,140 C -10,60 60,10 170,10 Z"),
            };
            for (int i = 0; i < 12; i++)
            {
                var stripe = new Rectangle
                {
                    Width = 360,
                    Height = 16,
                    Fill = i % 2 == 0 ? Brushes.DeepSkyBlue : Brushes.Orange,
                };
                Canvas.SetLeft(stripe, -10);
                Canvas.SetTop(stripe, i * 20);
                clippedHost.Children.Add(stripe);
            }
            // Inner nested ellipse clip
            var innerClip = new Border
            {
                Width = 180,
                Height = 120,
                Background = Brushes.MediumVioletRed,
                Clip = new EllipseGeometry(new Point(90, 60), 85, 52),
                Child = new TextBlock
                {
                    Text = "NESTED CLIP",
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.Bold,
                    FontSize = 20,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };
            Canvas.SetLeft(innerClip, 80);
            Canvas.SetTop(innerClip, 60);
            clippedHost.Children.Add(innerClip);
            Canvas.SetLeft(clippedHost, 30);
            Canvas.SetTop(clippedHost, 30);
            canvas.Children.Add(clippedHost);

            // 2. CombinedGeometry (Union, Intersect, Xor, Exclude)
            GeometryCombineMode[] modes =
            {
                GeometryCombineMode.Union,
                GeometryCombineMode.Intersect,
                GeometryCombineMode.Xor,
                GeometryCombineMode.Exclude,
            };
            for (int i = 0; i < modes.Length; i++)
            {
                var combined = new CombinedGeometry(
                    modes[i],
                    new EllipseGeometry(new Point(45, 55), 38, 38),
                    new EllipseGeometry(new Point(82, 55), 38, 38));
                var path = new Path
                {
                    Data = combined,
                    Fill = new SolidColorBrush(Color.FromRgb((byte)(80 + i * 45), (byte)(210 - i * 30), 220)),
                    Stroke = Brushes.White,
                    StrokeThickness = 2,
                };
                Canvas.SetLeft(path, 410 + (i % 2) * 185);
                Canvas.SetTop(path, 25 + (i / 2) * 125);
                canvas.Children.Add(path);
            }

            // 3. OpacityMask (radial alpha gradient over checkerboard + stripes)
            var maskTarget = new Canvas { Width = 340, Height = 240, Background = Brushes.Gold };
            for (int gx = 0; gx < 17; gx++)
            {
                for (int gy = 0; gy < 12; gy++)
                {
                    if ((gx + gy) % 2 == 0)
                    {
                        var sq = new Rectangle { Width = 20, Height = 20, Fill = Brushes.Crimson };
                        Canvas.SetLeft(sq, gx * 20);
                        Canvas.SetTop(sq, gy * 20);
                        maskTarget.Children.Add(sq);
                    }
                }
            }
            var alphaMask = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.5),
                RadiusX = 0.5,
                RadiusY = 0.5,
            };
            alphaMask.GradientStops.Add(new GradientStop(Color.FromArgb(255, 0, 0, 0), 0.0));
            alphaMask.GradientStops.Add(new GradientStop(Color.FromArgb(180, 0, 0, 0), 0.55));
            alphaMask.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0));
            maskTarget.OpacityMask = alphaMask;
            Canvas.SetLeft(maskTarget, 30);
            Canvas.SetTop(maskTarget, 320);
            canvas.Children.Add(maskTarget);

            // 4. Nested Group Opacity (tests true layer compositing vs buggy per-shape alpha!)
            var groupLayer = new Canvas { Width = 340, Height = 240, Opacity = 0.55 };
            var c1 = new Ellipse { Width = 150, Height = 150, Fill = Brushes.Red };
            var c2 = new Ellipse { Width = 150, Height = 150, Fill = Brushes.Lime };
            var c3 = new Ellipse { Width = 150, Height = 150, Fill = Brushes.DodgerBlue };
            Canvas.SetLeft(c1, 30); Canvas.SetTop(c1, 20);
            Canvas.SetLeft(c2, 110); Canvas.SetTop(c2, 20);
            Canvas.SetLeft(c3, 70); Canvas.SetTop(c3, 80);
            groupLayer.Children.Add(c1);
            groupLayer.Children.Add(c2);
            groupLayer.Children.Add(c3);
            Canvas.SetLeft(groupLayer, 420);
            Canvas.SetTop(groupLayer, 320);
            canvas.Children.Add(groupLayer);

            return canvas;
        }

        private static FrameworkElement BuildTextAndClearType()
        {
            var root = new StackPanel { Width = 800, Height = 600, Background = Brushes.White };

            // 1. Opaque ClearType
            var ctOpaque = new Border { Background = Brushes.White, Padding = new Thickness(16, 10, 16, 10) };
            TextOptions.SetTextRenderingMode(ctOpaque, TextRenderingMode.ClearType);
            ctOpaque.Child = new TextBlock
            {
                Text = "ClearType Opaque: The quick brown fox jumps over 0123456789 (Segoe UI 16pt / AVA Wa To)",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 16,
                Foreground = Brushes.Black,
            };
            root.Children.Add(ctOpaque);

            // 2. Dark background ClearType + Consolas code
            var ctDark = new Border { Background = new SolidColorBrush(Color.FromRgb(20, 24, 32)), Padding = new Thickness(16, 10, 16, 10) };
            TextOptions.SetTextRenderingMode(ctDark, TextRenderingMode.ClearType);
            ctDark.Child = new TextBlock
            {
                Text = "Dark ClearType (Consolas 14pt): ID3D12Device::CreateCommittedResource(&heapProps, 0x0);",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromRgb(220, 235, 255)),
            };
            root.Children.Add(ctDark);

            // 3. Grayscale & Aliased comparison
            var modeRow = new Grid { Height = 95, Background = new SolidColorBrush(Color.FromRgb(242, 244, 248)) };
            modeRow.ColumnDefinitions.Add(new ColumnDefinition());
            modeRow.ColumnDefinitions.Add(new ColumnDefinition());

            var grayBlock = new TextBlock
            {
                Text = "Grayscale AA\nGeorgia 22pt Italic\nSubpixel Kerning: WAVE",
                FontFamily = new FontFamily("Georgia"),
                FontStyle = FontStyles.Italic,
                FontSize = 20,
                Margin = new Thickness(16, 8, 8, 8),
            };
            TextOptions.SetTextRenderingMode(grayBlock, TextRenderingMode.Grayscale);
            Grid.SetColumn(grayBlock, 0);

            var aliasedBlock = new TextBlock
            {
                Text = "Aliased Text\nSegoe UI 14pt Display\nSharp Pixel Grid 12345",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 14,
                Margin = new Thickness(16, 12, 8, 8),
            };
            TextOptions.SetTextRenderingMode(aliasedBlock, TextRenderingMode.Aliased);
            TextOptions.SetTextFormattingMode(aliasedBlock, TextFormattingMode.Display);
            Grid.SetColumn(aliasedBlock, 1);

            modeRow.Children.Add(grayBlock);
            modeRow.Children.Add(aliasedBlock);
            root.Children.Add(modeRow);

            // 4. ClearTypeHint inside Opacity layer + Rotated text + Gradient Fill text
            var layerHost = new Canvas { Width = 800, Height = 210, Background = new SolidColorBrush(Color.FromRgb(250, 246, 235)) };
            var semiLayer = new Border
            {
                Width = 350,
                Height = 140,
                Opacity = 0.85,
                Background = new SolidColorBrush(Color.FromArgb(220, 230, 242, 255)),
                BorderBrush = Brushes.SteelBlue,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
            };
            RenderOptions.SetClearTypeHint(semiLayer, ClearTypeHint.Enabled);
            semiLayer.Child = new TextBlock
            {
                Text = "ClearTypeHint=Enabled inside Opacity=0.85 layer.\nMultiline text wrapping check with crisp subpixel glyphs.",
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 15,
            };
            Canvas.SetLeft(semiLayer, 20);
            Canvas.SetTop(semiLayer, 25);
            layerHost.Children.Add(semiLayer);

            var rotatedText = new TextBlock
            {
                Text = "Rotated 16° Gradient Text",
                FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.Bold,
                FontSize = 26,
                Foreground = new LinearGradientBrush(Colors.DarkViolet, Colors.Crimson, 0),
                RenderTransform = new RotateTransform(-16),
            };
            Canvas.SetLeft(rotatedText, 410);
            Canvas.SetTop(rotatedText, 120);
            layerHost.Children.Add(rotatedText);
            root.Children.Add(layerHost);

            // 5. Multilingual + Color Emoji (COLR/SVG DirectWrite color glyph test)
            var multiBorder = new Border { Background = new SolidColorBrush(Color.FromRgb(245, 248, 252)), Padding = new Thickness(16, 12, 16, 12) };
            multiBorder.Child = new StackPanel
            {
                Children =
                {
                    new TextBlock
                    {
                        Text = "Multilingual: 日本語テスト • 한국어 렌더링 • العربية RTL • Ελληνικά • Кириллица",
                        FontFamily = new FontFamily("Segoe UI"),
                        FontSize = 16,
                        Margin = new Thickness(0, 0, 0, 8),
                    },
                    new TextBlock
                    {
                        Text = "Color Emoji (COLR/SVG): 🎨 🚀 ✨ 🔥 🪟 🎯 🌈 🧩",
                        FontFamily = new FontFamily("Segoe UI Emoji"),
                        FontSize = 28,
                    }
                }
            };
            root.Children.Add(multiBorder);

            return root;
        }

        private static FrameworkElement BuildTransformsAndTileBrushes()
        {
            var canvas = new Canvas { Width = 800, Height = 600, Background = new SolidColorBrush(Color.FromRgb(238, 242, 246)) };

            // 1. Procedural crisp 32x32 test bitmap for NearestNeighbor vs HighQuality ImageBrush
            var testBmp = CreateProceduralTestBitmap(32, 32);

            var nearestRect = new Rectangle
            {
                Width = 170,
                Height = 170,
                Fill = new ImageBrush(testBmp) { Stretch = Stretch.Fill },
                Stroke = Brushes.Black,
                StrokeThickness = 1.5,
            };
            RenderOptions.SetBitmapScalingMode(nearestRect, BitmapScalingMode.NearestNeighbor);
            Canvas.SetLeft(nearestRect, 25);
            Canvas.SetTop(nearestRect, 25);

            var highQualityRect = new Rectangle
            {
                Width = 170,
                Height = 170,
                Fill = new ImageBrush(testBmp) { Stretch = Stretch.Fill },
                Stroke = Brushes.Black,
                StrokeThickness = 1.5,
            };
            RenderOptions.SetBitmapScalingMode(highQualityRect, BitmapScalingMode.HighQuality);
            Canvas.SetLeft(highQualityRect, 215);
            Canvas.SetTop(highQualityRect, 25);

            canvas.Children.Add(nearestRect);
            canvas.Children.Add(highQualityRect);

            // 2. VisualBrush with TileMode.FlipXY
            var tileVisual = new Border
            {
                Width = 48,
                Height = 48,
                Background = new LinearGradientBrush(Colors.Teal, Colors.Gold, 45),
                CornerRadius = new CornerRadius(10, 2, 10, 2),
                BorderBrush = Brushes.Navy,
                BorderThickness = new Thickness(2),
                Child = new TextBlock { Text = "WPF", FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
            var visualBrush = new VisualBrush(tileVisual)
            {
                TileMode = TileMode.FlipXY,
                Viewport = new Rect(0, 0, 56, 56),
                ViewportUnits = BrushMappingMode.Absolute,
            };
            var vbRect = new Rectangle { Width = 350, Height = 170, Fill = visualBrush, Stroke = Brushes.DarkSlateGray, StrokeThickness = 2 };
            Canvas.SetLeft(vbRect, 420);
            Canvas.SetTop(vbRect, 25);
            canvas.Children.Add(vbRect);

            // 3. DrawingBrush tiled pattern
            var dg = new DrawingGroup();
            dg.Children.Add(new GeometryDrawing(Brushes.Lavender, null, new RectangleGeometry(new Rect(0, 0, 40, 40))));
            dg.Children.Add(new GeometryDrawing(Brushes.SlateBlue, new Pen(Brushes.Indigo, 1.5), new EllipseGeometry(new Point(20, 20), 12, 12)));
            var drawingBrush = new DrawingBrush(dg)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 40, 40),
                ViewportUnits = BrushMappingMode.Absolute,
            };
            var dbRect = new Rectangle { Width = 360, Height = 160, Fill = drawingBrush, Stroke = Brushes.Indigo, StrokeThickness = 2 };
            Canvas.SetLeft(dbRect, 25);
            Canvas.SetTop(dbRect, 230);
            canvas.Children.Add(dbRect);

            // 4. Skew + Rotate MatrixTransform & BitmapCache (RenderAtScale = 0.5 vs 2.0)
            var cachedCardLow = CreateSampleCard("BitmapCache 0.5x", Colors.Coral);
            cachedCardLow.CacheMode = new BitmapCache { RenderAtScale = 0.5 };
            cachedCardLow.RenderTransform = new MatrixTransform(1.0, 0.12, -0.18, 1.0, 0, 0);
            Canvas.SetLeft(cachedCardLow, 430);
            Canvas.SetTop(cachedCardLow, 235);

            var cachedCardHigh = CreateSampleCard("BitmapCache 2.0x", Colors.MediumSeaGreen);
            cachedCardHigh.CacheMode = new BitmapCache { RenderAtScale = 2.0 };
            cachedCardHigh.RenderTransform = new RotateTransform(-6, 150, 50);
            Canvas.SetLeft(cachedCardHigh, 430);
            Canvas.SetTop(cachedCardHigh, 420);

            var skewTextCard = CreateSampleCard("MatrixTransform", Colors.CornflowerBlue);
            skewTextCard.RenderTransform = new MatrixTransform(1.05, -0.08, 0.22, 0.95, 0, 0);
            Canvas.SetLeft(skewTextCard, 35);
            Canvas.SetTop(skewTextCard, 430);

            canvas.Children.Add(cachedCardLow);
            canvas.Children.Add(cachedCardHigh);
            canvas.Children.Add(skewTextCard);

            return canvas;
        }

        private static FrameworkElement BuildEffectsAndCustomShaders()
        {
            var canvas = new Canvas { Width = 800, Height = 600, Background = new SolidColorBrush(Color.FromRgb(240, 243, 248)) };

            // 1. BlurEffect
            var blurCard = CreateSampleCard("BlurEffect (r=10)", Colors.RoyalBlue);
            blurCard.Effect = new BlurEffect { Radius = 10, KernelType = KernelType.Gaussian };
            Canvas.SetLeft(blurCard, 35);
            Canvas.SetTop(blurCard, 35);
            canvas.Children.Add(blurCard);

            // 2. DropShadowEffect
            var shadowCard = CreateSampleCard("DropShadowEffect", Colors.DarkOrange);
            shadowCard.Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(20, 30, 60),
                BlurRadius = 18,
                ShadowDepth = 10,
                Direction = 315,
                Opacity = 0.75,
            };
            Canvas.SetLeft(shadowCard, 420);
            Canvas.SetTop(shadowCard, 35);
            canvas.Children.Add(shadowCard);

            // 3. Compiled ps_2_0 ShaderEffect (InvertTintEffect)
            var ps2Card = CreateColorfulTarget("Compiled ps_2_0 ShaderEffect");
            ps2Card.Effect = new InvertTintEffect
            {
                TintColor = Color.FromRgb(255, 225, 160),
                Strength = 0.9,
            };
            Canvas.SetLeft(ps2Card, 35);
            Canvas.SetTop(ps2Card, 290);
            canvas.Children.Add(ps2Card);

            // 4. Compiled ps_3_0 ShaderEffect (WaveDistortEffect)
            var ps3Card = CreateColorfulTarget("Compiled ps_3_0 ShaderEffect");
            ps3Card.Effect = new WaveDistortEffect
            {
                Phase = 1.2,
                Amplitude = 0.018,
                Frequency = 22.0,
                ChromaticShift = 0.006,
            };
            Canvas.SetLeft(ps3Card, 420);
            Canvas.SetTop(ps3Card, 290);
            canvas.Children.Add(ps3Card);

            return canvas;
        }

        private static FrameworkElement BuildViewport3DAndLights()
        {
            var grid = new Grid { Width = 800, Height = 600, Background = new LinearGradientBrush(Color.FromRgb(18, 22, 34), Color.FromRgb(42, 52, 74), 90) };

            var vp = new Viewport3D
            {
                Camera = new PerspectiveCamera
                {
                    Position = new Point3D(0, 1.4, 5.2),
                    LookDirection = new Vector3D(0, -0.25, -1),
                    UpDirection = new Vector3D(0, 1, 0),
                    FieldOfView = 45,
                }
            };

            var sceneGroup = new Model3DGroup();
            sceneGroup.Children.Add(new AmbientLight(Color.FromRgb(45, 50, 65)));
            sceneGroup.Children.Add(new DirectionalLight(Color.FromRgb(235, 240, 255), new Vector3D(-0.7, -0.8, -0.6)));
            sceneGroup.Children.Add(new PointLight(Color.FromRgb(255, 160, 80), new Point3D(2.5, 2.0, 2.0)));

            // Sphere with Diffuse + Specular materials
            var sphereMat = new MaterialGroup();
            sphereMat.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(45, 135, 235))));
            sphereMat.Children.Add(new SpecularMaterial(Brushes.White, 48.0));
            var sphereModel = new GeometryModel3D(CreateSphereMesh(24, 32, 1.15), sphereMat)
            {
                Transform = new TranslateTransform3D(-1.35, 0.1, 0.0),
            };
            sceneGroup.Children.Add(sphereModel);

            // Textured Cube intersecting slightly in Z with sphere
            var cubeMat = new MaterialGroup();
            cubeMat.Children.Add(new DiffuseMaterial(new ImageBrush(CreateProceduralTestBitmap(64, 64))));
            cubeMat.Children.Add(new EmissiveMaterial(new SolidColorBrush(Color.FromRgb(25, 15, 35))));
            var cubeTransform = new Transform3DGroup();
            cubeTransform.Children.Add(new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(0.4, 1, 0.2), 34)));
            cubeTransform.Children.Add(new TranslateTransform3D(1.05, 0.0, 0.25));
            sceneGroup.Children.Add(new GeometryModel3D(CreateCubeMesh(1.45), cubeMat) { Transform = cubeTransform });

            vp.Children.Add(new ModelVisual3D { Content = sceneGroup });

            // Viewport2DVisual3D hosting 2D XAML on a tilted 3D plane
            var planeMesh = new MeshGeometry3D
            {
                Positions = new Point3DCollection
                {
                    new Point3D(-1.1, 0.55, 0), new Point3D(1.1, 0.55, 0),
                    new Point3D(1.1, -0.55, 0), new Point3D(-1.1, -0.55, 0),
                },
                TextureCoordinates = new PointCollection
                {
                    new Point(0, 0), new Point(1, 0),
                    new Point(1, 1), new Point(0, 1),
                },
                TriangleIndices = new Int32Collection { 0, 3, 2, 0, 2, 1 },
            };
            var vp2dMat = new DiffuseMaterial(Brushes.White);
            Viewport2DVisual3D.SetIsVisualHostMaterial(vp2dMat, true);
            var vp2d = new Viewport2DVisual3D
            {
                Geometry = planeMesh,
                Material = vp2dMat,
                Visual = CreateSampleCard("2D-on-3D XAML", Colors.MediumPurple),
                Transform = new Transform3DGroup
                {
                    Children =
                    {
                        new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1, 0.2, 0), -20)),
                        new TranslateTransform3D(0, -1.15, 1.1),
                    }
                }
            };
            vp.Children.Add(vp2d);

            grid.Children.Add(vp);
            return grid;
        }

        private static FrameworkElement BuildAllowsTransparencyLayered()
        {
            var root = new Grid { Width = 800, Height = 600, Background = Brushes.Transparent };

            // Outer translucent rounded window frame with drop shadow & cut-out transparent corners
            var glassCard = new Border
            {
                Width = 640,
                Height = 440,
                CornerRadius = new CornerRadius(32),
                BorderBrush = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
                BorderThickness = new Thickness(2),
                Background = new LinearGradientBrush(
                    Color.FromArgb(215, 28, 38, 62),
                    Color.FromArgb(160, 75, 42, 110),
                    45),
                Effect = new DropShadowEffect
                {
                    BlurRadius = 28,
                    ShadowDepth = 12,
                    Opacity = 0.65,
                    Color = Colors.Black,
                },
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "AllowsTransparency Per-Pixel Alpha",
                            FontSize = 28,
                            FontWeight = FontWeights.SemiBold,
                            Foreground = Brushes.White,
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = "Premultiplied alpha corners, translucent glass gradient & shadow",
                            FontSize = 15,
                            Foreground = new SolidColorBrush(Color.FromArgb(220, 220, 235, 255)),
                            Margin = new Thickness(0, 10, 0, 20),
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                        new Ellipse
                        {
                            Width = 140,
                            Height = 140,
                            Fill = new RadialGradientBrush(Color.FromArgb(255, 90, 220, 255), Color.FromArgb(0, 90, 220, 255)),
                        }
                    }
                }
            };
            root.Children.Add(glassCard);
            return root;
        }

        private static FrameworkElement BuildSubpixelGridAndEdgeCases()
        {
            var canvas = new Canvas { Width = 800, Height = 600, Background = Brushes.White, UseLayoutRounding = true };

            // 1px snapped grid
            var snappedGrid = new Canvas { Width = 360, Height = 260, SnapsToDevicePixels = true, Background = ColorBrush(250, 250, 252) };
            for (int x = 0; x <= 360; x += 20)
                snappedGrid.Children.Add(new Line { X1 = x, Y1 = 0, X2 = x, Y2 = 260, Stroke = Brushes.SteelBlue, StrokeThickness = 1 });
            for (int y = 0; y <= 260; y += 20)
                snappedGrid.Children.Add(new Line { X1 = 0, Y1 = y, X2 = 360, Y2 = y, Stroke = Brushes.SteelBlue, StrokeThickness = 1 });
            Canvas.SetLeft(snappedGrid, 20);
            Canvas.SetTop(snappedGrid, 20);
            canvas.Children.Add(snappedGrid);

            // Concentric subpixel ellipses
            for (int r = 10; r <= 125; r += 9)
            {
                var e = new Ellipse
                {
                    Width = r * 2.0 + 0.5,
                    Height = r * 2.0 + 0.5,
                    Stroke = new SolidColorBrush(Color.FromRgb((byte)(r * 2), 60, (byte)(255 - r * 2))),
                    StrokeThickness = 0.75 + (r % 3) * 0.4,
                };
                Canvas.SetLeft(e, 590 - r);
                Canvas.SetTop(e, 150 - r);
                canvas.Children.Add(e);
            }

            // Tiny arcs & sharp miter spikes
            var spikePath = new Path
            {
                Data = Geometry.Parse("M 40,540 L 80,330 L 115,540 L 160,340 L 200,540 L 260,360 L 320,540"),
                Stroke = Brushes.Crimson,
                StrokeThickness = 6,
                StrokeLineJoin = PenLineJoin.Miter,
                StrokeMiterLimit = 4.0,
            };
            canvas.Children.Add(spikePath);

            // Multi-arc spiral
            var spiral = new Path
            {
                Data = Geometry.Parse("M 560,440 A 20,20 0 1 1 600,440 A 40,40 0 1 1 520,440 A 60,60 0 1 1 640,440 A 80,80 0 1 1 480,440"),
                Stroke = Brushes.DarkGreen,
                StrokeThickness = 2.5,
            };
            canvas.Children.Add(spiral);

            return canvas;
        }

        private static FrameworkElement BuildGraphicsSurfaceImageInterop()
        {
            var root = new Grid { Width = 800, Height = 600, Background = new SolidColorBrush(Color.FromRgb(18, 22, 32)) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 36, 54)),
                Padding = new Thickness(16, 10, 16, 10),
                Child = new TextBlock
                {
                    Text = "Milestone 5 — GraphicsSurfaceImage (D3DImage v2) Live GPU Interop Showcase",
                    Foreground = Brushes.White,
                    FontSize = 18,
                    FontWeight = FontWeights.SemiBold,
                }
            };
            Grid.SetColumnSpan(header, 2);
            root.Children.Add(header);

            var disposables = new List<IDisposable>();
            var comPointers = new List<IntPtr>();

            const int tileW = 360;
            const int tileH = 210;

            // 1. Top-Left: D3D12 Triple-Buffered FlipChainZeroCopy (BGRA8)
            var imgD3D12 = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            disposables.Add(imgD3D12);
            var prod12 = BenchD3D12Producer.Create(imgD3D12.AdapterLuid);
            disposables.Add(prod12);
            using (var pf = prod12.CreateProducerFenceHandle()) imgD3D12.SetProducerFenceHandle(pf);
            using (var rf = imgD3D12.DuplicateReleaseFenceHandle()) prod12.OpenReleaseFence(rf);
            IntPtr tex12 = prod12.CreateSharedTexture(tileW, tileH, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, 1);
            comPointers.Add(tex12);
            GraphicsSurfaceSlot slot12;
            using (var th = prod12.CreateSharedHandle(tex12))
            {
                var d = new GraphicsSurfaceDescriptor { PixelWidth = tileW, PixelHeight = tileH, Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm, AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied };
                slot12 = imgD3D12.RegisterSurfaceHandle(th, in d);
                disposables.Add(slot12);
            }
            ulong f12 = prod12.RenderBarsAndSignal(tex12, tileW, tileH, frameIdx: 12);
            imgD3D12.Present(slot12, f12);
            AddInteropTile(root, 1, 0, "1. D3D12 FlipChainZeroCopy (BGRA8)", imgD3D12, useCheckerBackdrop: false);

            // 2. Top-Right: D3D11.4 Shared Resource + ID3D11Fence Producer
            var imgD3D11 = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            disposables.Add(imgD3D11);
            var prod11 = BenchD3D11Producer.Create(imgD3D11.AdapterLuid);
            disposables.Add(prod11);
            using (var pf11 = prod11.CreateProducerFenceHandle()) imgD3D11.SetProducerFenceHandle(pf11);
            using (var rf11 = imgD3D11.DuplicateReleaseFenceHandle()) prod11.OpenReleaseFence(rf11);
            IntPtr tex11 = prod11.CreateSharedTexture(tileW, tileH, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm);
            comPointers.Add(tex11);
            GraphicsSurfaceSlot slot11;
            using (var th11 = prod11.CreateSharedTextureHandle(tex11))
            {
                var d = new GraphicsSurfaceDescriptor { PixelWidth = tileW, PixelHeight = tileH, Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm, AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied };
                slot11 = imgD3D11.RegisterSurfaceHandle(th11, in d);
                disposables.Add(slot11);
            }
            ulong f11 = prod11.RenderQuadrantsAndSignal(tex11, tileW, tileH, frameIdx: 4);
            imgD3D11.Present(slot11, f11);
            AddInteropTile(root, 1, 1, "2. D3D11.4 Shared Texture + ID3D11Fence", imgD3D11, useCheckerBackdrop: false);

            // 3. Bottom-Left: D3D12 4x MSAA Auto-Resolve + Straight Alpha Premultiply over Checkerboard
            var imgMsaa = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.CopyDirtyRects);
            disposables.Add(imgMsaa);
            using (var pfM = prod12.CreateProducerFenceHandle()) imgMsaa.SetProducerFenceHandle(pfM);
            IntPtr texMsaa = prod12.CreateSharedTexture(tileW, tileH, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 4);
            comPointers.Add(texMsaa);
            GraphicsSurfaceSlot slotMsaa;
            using (var thM = prod12.CreateSharedHandle(texMsaa))
            {
                var d = new GraphicsSurfaceDescriptor { PixelWidth = tileW, PixelHeight = tileH, Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm, AlphaMode = GraphicsSurfaceAlphaMode.Straight, SampleCount = 4 };
                slotMsaa = imgMsaa.RegisterSurfaceHandle(thM, in d);
                disposables.Add(slotMsaa);
            }
            ulong fM = prod12.RenderBarsAndSignal(texMsaa, tileW, tileH, frameIdx: 27, alpha: 0.72f, straightAlpha: true);
            imgMsaa.Present(slotMsaa, fM);
            AddInteropTile(root, 2, 0, "3. D3D12 4x MSAA + Straight Alpha GPU Premul", imgMsaa, useCheckerBackdrop: true);

            // 4. Bottom-Right: HDR FP16 (R16G16B16A16_Float) + 10-bit (R10G10B10A2_UNorm) Split Tile
            var imgFp16 = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            var img10Bit = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            disposables.Add(imgFp16);
            disposables.Add(img10Bit);
            using (var pfH1 = prod12.CreateProducerFenceHandle()) imgFp16.SetProducerFenceHandle(pfH1);
            using (var pfH2 = prod12.CreateProducerFenceHandle()) img10Bit.SetProducerFenceHandle(pfH2);
            IntPtr texFp16 = prod12.CreateSharedTexture(tileW / 2, tileH, (uint)GraphicsSurfaceFormat.R16G16B16A16_Float, 1);
            IntPtr tex10Bit = prod12.CreateSharedTexture(tileW / 2, tileH, (uint)GraphicsSurfaceFormat.R10G10B10A2_UNorm, 1);
            comPointers.Add(texFp16);
            comPointers.Add(tex10Bit);
            GraphicsSurfaceSlot slotFp16, slot10Bit;
            using (var thF = prod12.CreateSharedHandle(texFp16))
            {
                var d = new GraphicsSurfaceDescriptor { PixelWidth = tileW / 2, PixelHeight = tileH, Format = GraphicsSurfaceFormat.R16G16B16A16_Float, AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied };
                slotFp16 = imgFp16.RegisterSurfaceHandle(thF, in d);
                disposables.Add(slotFp16);
            }
            using (var th10 = prod12.CreateSharedHandle(tex10Bit))
            {
                var d = new GraphicsSurfaceDescriptor { PixelWidth = tileW / 2, PixelHeight = tileH, Format = GraphicsSurfaceFormat.R10G10B10A2_UNorm, AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied };
                slot10Bit = img10Bit.RegisterSurfaceHandle(th10, in d);
                disposables.Add(slot10Bit);
            }
            imgFp16.Present(slotFp16, prod12.RenderBarsAndSignal(texFp16, tileW / 2, tileH, frameIdx: 5));
            img10Bit.Present(slot10Bit, prod12.RenderBarsAndSignal(tex10Bit, tileW / 2, tileH, frameIdx: 38));

            var splitGrid = new Grid();
            splitGrid.ColumnDefinitions.Add(new ColumnDefinition());
            splitGrid.ColumnDefinitions.Add(new ColumnDefinition());
            var leftImg = new Image { Source = imgFp16, Stretch = Stretch.Fill, Margin = new Thickness(0, 0, 2, 0) };
            var rightImg = new Image { Source = img10Bit, Stretch = Stretch.Fill, Margin = new Thickness(2, 0, 0, 0) };
            Grid.SetColumn(rightImg, 1);
            splitGrid.Children.Add(leftImg);
            splitGrid.Children.Add(rightImg);
            AddInteropCustomTile(root, 2, 1, "4. HDR FP16 (Left) + 10-bit R10G10B10A2 (Right)", splitGrid);

            root.Unloaded += (_, _) =>
            {
                // Dispose slots/images before producers and COM pointers
                for (int i = disposables.Count - 1; i >= 0; i--)
                {
                    try { disposables[i].Dispose(); } catch { }
                }
                foreach (IntPtr ptr in comPointers)
                {
                    NativeD3D.ReleaseCom(ptr);
                }
                disposables.Clear();
                comPointers.Clear();
            };

            return root;
        }

        private static FrameworkElement BuildWucStage2Sandwich()
        {
            var root = new Grid
            {
                Width = 800,
                Height = 600,
                Background = new LinearGradientBrush(Color.FromRgb(18, 24, 38), Color.FromRgb(36, 48, 76), 90),
            };

            var disposables = new List<IDisposable>();

            // Layer 1 (Backdrop): WPF background grid & header
            var backdropPanel = new DockPanel { Margin = new Thickness(20) };
            var header = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(28, 38, 60)),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 10, 16, 10),
                Margin = new Thickness(0, 0, 0, 16),
                Child = new TextBlock
                {
                    Text = "Milestone 6 — Stage 2 WUC Sandwich (Backdrop < Promoted WUC Layers < Lazy WPF Overlay)",
                    Foreground = Brushes.White,
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                }
            };
            DockPanel.SetDock(header, Dock.Top);
            backdropPanel.Children.Add(header);

            var footer = new TextBlock
            {
                Text = "Left: SwapChainSurfaceHost (D3D11 DXGI)  |  Center: CompositionVisualHost (Rounded WUC)  |  Right: Custom WUC IVisual",
                Foreground = new SolidColorBrush(Color.FromRgb(185, 205, 235)),
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 12, 0, 0),
            };
            DockPanel.SetDock(footer, Dock.Bottom);
            backdropPanel.Children.Add(footer);
            root.Children.Add(backdropPanel);

            // Layer 2 (Middle): 3 promoted WUC host surfaces
            var sc = BenchCompositionSwapChain.Create(220, 320);
            disposables.Add(sc);
            sc.RenderAndPresent(frameIndex: 6);

            var customVis = BenchCustomWucVisual.TryCreate(Color.FromRgb(230, 105, 58));
            if (customVis != null) disposables.Add(customVis);

            var swapHost = new SwapChainSurfaceHost
            {
                Width = 220,
                Height = 320,
                SwapChainPointer = sc.SwapChainPointer,
                FallbackColor = Color.FromRgb(22, 85, 145),
                Margin = new Thickness(12, 0, 12, 0),
            };
            disposables.Add(swapHost);

            var solidHost = new CompositionVisualHost
            {
                Width = 220,
                Height = 320,
                Margin = new Thickness(12, 0, 12, 0),
            };
            solidHost.SetSolidColorVisual(Color.FromRgb(42, 175, 118), cornerRadius: 26.0, animatePulse: false);
            disposables.Add(solidHost);

            var customHost = new CompositionVisualHost
            {
                Width = 220,
                Height = 320,
                FallbackColor = Color.FromRgb(230, 105, 58),
                Margin = new Thickness(12, 0, 12, 0),
            };
            if (customVis != null) customHost.SetVisual(customVis.VisualPointer);
            disposables.Add(customHost);

            var middleRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            middleRow.Children.Add(swapHost);
            middleRow.Children.Add(solidHost);
            middleRow.Children.Add(customHost);
            root.Children.Add(middleRow);

            // Layer 3 (Overlay): Translucent WPF ribbon rendered AFTER promoted hosts
            var overlayBadge = new Border
            {
                Width = 680,
                Height = 88,
                CornerRadius = new CornerRadius(44),
                Background = new SolidColorBrush(Color.FromArgb(205, 15, 20, 36)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(240, 255, 215, 85)),
                BorderThickness = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(-4.0),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "WPF TRANSLUCENT OVERLAY — ZERO AIRSPACE!",
                            Foreground = Brushes.White,
                            FontSize = 20,
                            FontWeight = FontWeights.Bold,
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = "Composited smoothly across DXGI SwapChain + WUC SpriteVisual + Custom IVisual",
                            Foreground = new SolidColorBrush(Color.FromRgb(255, 232, 160)),
                            FontSize = 13,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Margin = new Thickness(0, 4, 0, 0),
                        }
                    }
                }
            };
            root.Children.Add(overlayBadge);

            root.Unloaded += (_, _) =>
            {
                for (int i = disposables.Count - 1; i >= 0; i--)
                {
                    try { disposables[i].Dispose(); } catch { }
                }
                disposables.Clear();
            };

            return root;
        }

        private static void AddInteropTile(Grid parent, int row, int col, string title, ImageSource source, bool useCheckerBackdrop)
        {
            var inner = new Grid();
            if (useCheckerBackdrop)
            {
                var dg = new DrawingGroup();
                dg.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(235, 215, 110)), null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
                dg.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(45, 58, 92)), null, new RectangleGeometry(new Rect(0, 0, 12, 12))));
                dg.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(45, 58, 92)), null, new RectangleGeometry(new Rect(12, 12, 12, 12))));
                inner.Background = new DrawingBrush(dg) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 24, 24), ViewportUnits = BrushMappingMode.Absolute };
            }
            inner.Children.Add(new Image { Source = source, Stretch = Stretch.Fill });
            AddInteropCustomTile(parent, row, col, title, inner);
        }

        private static void AddInteropCustomTile(Grid parent, int row, int col, string title, UIElement content)
        {
            var card = new Border
            {
                Margin = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(10),
                BorderBrush = new SolidColorBrush(Color.FromRgb(75, 105, 160)),
                BorderThickness = new Thickness(1.5),
                Background = new SolidColorBrush(Color.FromRgb(25, 31, 46)),
                Padding = new Thickness(8),
            };
            var stack = new Grid();
            stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            stack.Children.Add(new TextBlock
            {
                Text = title,
                Foreground = new SolidColorBrush(Color.FromRgb(210, 226, 255)),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(2, 0, 2, 6),
            });
            Grid.SetRow(content, 1);
            stack.Children.Add(content);
            card.Child = stack;
            Grid.SetRow(card, row);
            Grid.SetColumn(card, col);
            parent.Children.Add(card);
        }

        private static Border CreateSampleCard(string title, Color accent)
        {
            return new Border
            {
                Width = 310,
                Height = 140,
                CornerRadius = new CornerRadius(16),
                Background = new LinearGradientBrush(Colors.White, Color.FromRgb(235, 240, 248), 90),
                BorderBrush = new SolidColorBrush(accent),
                BorderThickness = new Thickness(3),
                Padding = new Thickness(16),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(accent) },
                        new TextBlock { Text = "Deterministic vector & ClearType test card", FontSize = 13, Foreground = Brushes.DimGray, Margin = new Thickness(0, 6, 0, 10) },
                        new Rectangle { Height = 14, RadiusX = 7, RadiusY = 7, Fill = new LinearGradientBrush(accent, Colors.Gold, 0) }
                    }
                }
            };
        }

        private static FrameworkElement CreateColorfulTarget(string label)
        {
            var host = new Border
            {
                Width = 330,
                Height = 250,
                CornerRadius = new CornerRadius(18),
                Background = new LinearGradientBrush(Color.FromRgb(30, 80, 180), Color.FromRgb(180, 40, 110), 35),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(3),
                Padding = new Thickness(14),
            };
            var inner = new Canvas();
            for (int i = 0; i < 6; i++)
            {
                var ring = new Ellipse
                {
                    Width = 40 + i * 28,
                    Height = 40 + i * 28,
                    Stroke = i % 2 == 0 ? Brushes.Yellow : Brushes.Cyan,
                    StrokeThickness = 4,
                };
                Canvas.SetLeft(ring, 150 - ring.Width / 2);
                Canvas.SetTop(ring, 115 - ring.Height / 2);
                inner.Children.Add(ring);
            }
            var tb = new TextBlock
            {
                Text = label,
                Foreground = Brushes.White,
                FontWeight = FontWeights.Bold,
                FontSize = 18,
            };
            Canvas.SetLeft(tb, 16);
            Canvas.SetTop(tb, 10);
            inner.Children.Add(tb);
            host.Child = inner;
            return host;
        }

        public static BitmapSource CreateProceduralTestBitmap(int w, int h)
        {
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = y * stride + x * 4;
                    bool checker = ((x / 4) + (y / 4)) % 2 == 0;
                    bool diag = Math.Abs(x - y) <= 1 || Math.Abs((w - 1 - x) - y) <= 1;
                    if (diag)
                    {
                        pixels[idx + 0] = 30;
                        pixels[idx + 1] = 220;
                        pixels[idx + 2] = 250;
                        pixels[idx + 3] = 255;
                    }
                    else
                    {
                        pixels[idx + 0] = (byte)(checker ? 240 : 40);
                        pixels[idx + 1] = (byte)(x * 255 / Math.Max(1, w - 1));
                        pixels[idx + 2] = (byte)(y * 255 / Math.Max(1, h - 1));
                        pixels[idx + 3] = 255;
                    }
                }
            }
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            bmp.Freeze();
            return bmp;
        }

        public static MeshGeometry3D CreateSphereMesh(int stacks, int slices, double radius)
        {
            var mesh = new MeshGeometry3D();
            for (int st = 0; st <= stacks; st++)
            {
                double phi = Math.PI * st / stacks;
                double y = radius * Math.Cos(phi);
                double r = radius * Math.Sin(phi);
                for (int sl = 0; sl <= slices; sl++)
                {
                    double theta = 2.0 * Math.PI * sl / slices;
                    double x = r * Math.Cos(theta);
                    double z = r * Math.Sin(theta);
                    mesh.Positions.Add(new Point3D(x, y, z));
                    var n = new Vector3D(x, y, z);
                    n.Normalize();
                    mesh.Normals.Add(n);
                    mesh.TextureCoordinates.Add(new Point((double)sl / slices, (double)st / stacks));
                }
            }

            int row = slices + 1;
            for (int st = 0; st < stacks; st++)
            {
                for (int sl = 0; sl < slices; sl++)
                {
                    int a = st * row + sl;
                    int b = (st + 1) * row + sl;
                    int c = (st + 1) * row + sl + 1;
                    int d = st * row + sl + 1;
                    // Right-handed CCW outward-facing winding
                    mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(c); mesh.TriangleIndices.Add(b);
                    mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(d); mesh.TriangleIndices.Add(c);
                }
            }
            mesh.Freeze();
            return mesh;
        }

        private static MeshGeometry3D CreateCubeMesh(double size)
        {
            double s = size / 2.0;
            var mesh = new MeshGeometry3D();
            void AddFace(Point3D p0, Point3D p1, Point3D p2, Point3D p3)
            {
                int i = mesh.Positions.Count;
                mesh.Positions.Add(p0); mesh.Positions.Add(p1); mesh.Positions.Add(p2); mesh.Positions.Add(p3);
                mesh.TextureCoordinates.Add(new Point(0, 0));
                mesh.TextureCoordinates.Add(new Point(1, 0));
                mesh.TextureCoordinates.Add(new Point(1, 1));
                mesh.TextureCoordinates.Add(new Point(0, 1));
                mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i + 2); mesh.TriangleIndices.Add(i + 1);
                mesh.TriangleIndices.Add(i); mesh.TriangleIndices.Add(i + 3); mesh.TriangleIndices.Add(i + 2);
            }
            AddFace(new Point3D(-s, s, s), new Point3D(s, s, s), new Point3D(s, -s, s), new Point3D(-s, -s, s));
            AddFace(new Point3D(s, s, -s), new Point3D(-s, s, -s), new Point3D(-s, -s, -s), new Point3D(s, -s, -s));
            AddFace(new Point3D(-s, s, -s), new Point3D(-s, s, s), new Point3D(-s, -s, s), new Point3D(-s, -s, -s));
            AddFace(new Point3D(s, s, s), new Point3D(s, s, -s), new Point3D(s, -s, -s), new Point3D(s, -s, s));
            AddFace(new Point3D(-s, s, -s), new Point3D(s, s, -s), new Point3D(s, s, s), new Point3D(-s, s, s));
            AddFace(new Point3D(-s, -s, s), new Point3D(s, -s, s), new Point3D(s, -s, -s), new Point3D(-s, -s, -s));
            mesh.Freeze();
            return mesh;
        }

        private static SolidColorBrush ColorBrush(byte r, byte g, byte b) => new SolidColorBrush(Color.FromRgb(r, g, b));
    }
}
