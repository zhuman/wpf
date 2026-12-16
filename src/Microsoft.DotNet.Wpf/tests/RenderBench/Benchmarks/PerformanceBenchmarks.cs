using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using WpfRenderBench.Interop;
using WpfRenderBench.Scenes;
using WpfRenderBench.Shaders;
using WpfRenderBench.Tests;

namespace WpfRenderBench.Benchmarks
{
    public sealed class BenchmarkMetric
    {
        public string Name { get; init; } = "";
        public string Category { get; init; } = "";
        public int FramesMeasured { get; init; }
        public double MeanFrameMs { get; init; }
        public double P50FrameMs { get; init; }
        public double P95FrameMs { get; init; }
        public double P99FrameMs { get; init; }
        public double Fps { get; init; }
        public double ProcessCpuMsPerFrame { get; init; }
        public double PrivateMemoryMb { get; init; }
        public string Notes { get; init; } = "";
    }

    public static class PerformanceBenchmarks
    {
        public static List<BenchmarkMetric> RunAll(int measuredFrames, string? filter, string backendName, string? wpfgfxPath)
        {
            var results = new List<BenchmarkMetric>();

            var visualBenchmarks = new (string Name, string Category, int W, int H, bool Layered, Func<(FrameworkElement Root, Action<int> Tick)> Factory)[]
            {
                ("Paths_5K_Animated", "2D Vector", 1280, 720, false, BuildPaths5KAnimated),
                ("Text_20K_Glyphs_Scroll", "Text / ClearType", 1280, 720, false, BuildText20KScroll),
                ("Cards_1500_Gradients_Clips", "UI Composition", 1280, 720, false, BuildCards1500),
                ("Effects_Blur_DropShadow_64", "Built-in Effects", 1280, 720, false, BuildEffects64),
                ("ShaderEffect_PS30_Animated", "Custom ShaderEffect", 1024, 640, false, BuildShaderEffectPS30),
                ("AllowsTransparency_1080p_Anim", "Layered / WUC", 1920, 1080, true, BuildAllowsTransparency1080p),
                ("Wuc_SwapChainHost_1080p", "WUC Stage 2", 1920, 1080, false, BuildWucSwapChainHost1080p),
                ("Viewport3D_40K_Tris", "3D Mesh / Lights", 1280, 720, false, BuildViewport3D40K),
                ("Interop_FlipChain_D3D12_1080p", "Interop / D3D12 v2", 1920, 1080, false, BuildInteropFlipChainD3D12_1080p),
                ("Interop_SharedFence_D3D11_1080p", "Interop / D3D11.4", 1920, 1080, false, BuildInteropSharedFenceD3D11_1080p),
                ("Interop_MSAA4x_D3D12_720p", "Interop / MSAA 4x", 1280, 720, false, BuildInteropMsaa4xD3D12_720p),
                ("Video_DirectComposition_720p", "Media / DirectComp", 1280, 720, false, BuildVideoDirectComposition720p),
                ("Video_FrameServer_VisualBrush_720p", "Media / FrameServer", 1280, 720, false, BuildVideoFrameServerVisualBrush720p),
            };

            foreach (var bench in visualBenchmarks)
            {
                if (!Matches(bench.Name, filter)) continue;
                Console.WriteLine($"  [Bench] Running {bench.Name} ({measuredFrames} frames, live HWND)...");
                results.Add(RunVisualBenchmark(bench.Name, bench.Category, bench.W, bench.H, bench.Layered, bench.Factory, measuredFrames));
            }

            if (Matches("Interop_LegacyD3DImage_1080p", filter))
            {
                Console.WriteLine($"  [Bench] Running Interop_LegacyD3DImage_1080p ({measuredFrames} frames, live HWND)...");
                var legacy = RunLegacyD3DImageBenchmark(1920, 1080, measuredFrames);
                if (legacy != null) results.Add(legacy);
            }

            if (Matches("Interop_PresentMicro_1080p", filter))
            {
                Console.WriteLine("  [Bench] Running Interop_PresentMicro_1080p (500 frames UI-thread Present overhead)...");
                results.Add(RunPresentMicroBenchmark(1920, 1080, 500));
            }

            // Uncapped synchronous rasterization throughput benchmarks (no VSync cap, works headless/WinDisc too!)
            var rasterBenchmarks = new (string Name, string Category, int W, int H, int Frames, Func<(FrameworkElement Root, Action<int> Tick)> Factory)[]
            {
                ("Raster_Paths_5K", "Uncapped Raster", 1280, 720, Math.Min(measuredFrames, 20), BuildPaths5KAnimated),
                ("Raster_Text_20K", "Uncapped Raster", 1280, 720, Math.Min(measuredFrames, 30), BuildText20KScroll),
                ("Raster_Cards_1500", "Uncapped Raster", 1280, 720, Math.Min(measuredFrames, 30), BuildCards1500),
                ("Raster_Effects_64", "Uncapped Raster", 1280, 720, Math.Min(measuredFrames, 30), BuildEffects64),
                ("Raster_ShaderEffect_PS30", "Uncapped Raster", 1024, 640, Math.Min(measuredFrames, 30), BuildShaderEffectPS30),
                ("Raster_Viewport3D_40K", "Uncapped Raster", 1280, 720, Math.Min(measuredFrames, 20), BuildViewport3D40K),
                ("Raster_Interop_FlipChain_1080p", "Uncapped Raster", 1920, 1080, Math.Min(measuredFrames, 60), BuildInteropFlipChainD3D12_1080p),
            };

            foreach (var bench in rasterBenchmarks)
            {
                if (!Matches(bench.Name, filter)) continue;
                Console.WriteLine($"  [Bench] Running {bench.Name} ({bench.Frames} frames, uncapped RTB)...");
                results.Add(RunUncappedRasterBenchmark(bench.Name, bench.Category, bench.W, bench.H, bench.Factory, bench.Frames));
            }

            if (Matches("HitTest_10K_ComplexPaths", filter))
            {
                Console.WriteLine("  [Bench] Running HitTest_10K_ComplexPaths...");
                results.Add(RunHitTest10KBenchmark());
            }

            if (Matches("ColdStart_FirstFrame", filter))
            {
                Console.WriteLine("  [Bench] Running ColdStart_FirstFrame (3 launches)...");
                results.Add(RunColdStartBenchmark(backendName, wpfgfxPath));
            }

            return results;
        }

        private static bool Matches(string name, string? filter) =>
            string.IsNullOrWhiteSpace(filter) || name.Contains(filter, StringComparison.OrdinalIgnoreCase);

        private static BenchmarkMetric RunVisualBenchmark(
            string name,
            string category,
            int width,
            int height,
            bool layered,
            Func<(FrameworkElement Root, Action<int> Tick)> factory,
            int measuredFrames)
        {
            const int warmupFrames = 15;
            var (root, tick) = factory();

            var win = new Window
            {
                Title = $"WpfRenderBench - {name}",
                Width = width,
                Height = height,
                Left = 40,
                Top = 40,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = layered,
                Background = layered ? Brushes.Transparent : Brushes.Black,
                ShowInTaskbar = false,
                Content = root,
            };

            var frameTimesMs = new List<double>(measuredFrames);
            var proc = Process.GetCurrentProcess();
            TimeSpan cpuStart = TimeSpan.Zero;
            var frameSw = new Stopwatch();
            int frameIndex = 0;

            var tcs = new DispatcherFrame();

            void OnRendering(object? sender, EventArgs e)
            {
                if (frameIndex == warmupFrames)
                {
                    proc.Refresh();
                    cpuStart = proc.TotalProcessorTime;
                    frameSw.Restart();
                }
                else if (frameIndex > warmupFrames)
                {
                    double dt = frameSw.Elapsed.TotalMilliseconds;
                    frameSw.Restart();
                    frameTimesMs.Add(dt);
                }

                if (frameTimesMs.Count >= measuredFrames)
                {
                    CompositionTarget.Rendering -= OnRendering;
                    tcs.Continue = false;
                    return;
                }

                tick(frameIndex);
                frameIndex++;
            }

            win.Loaded += (_, _) =>
            {
                CompositionTarget.Rendering += OnRendering;
            };

            win.Show();
            Dispatcher.PushFrame(tcs);

            proc.Refresh();
            double totalCpuMs = (proc.TotalProcessorTime - cpuStart).TotalMilliseconds;
            double privateMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);

            win.Close();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            frameTimesMs.Sort();
            double mean = frameTimesMs.Average();
            double p50 = Percentile(frameTimesMs, 0.50);
            double p95 = Percentile(frameTimesMs, 0.95);
            double p99 = Percentile(frameTimesMs, 0.99);

            return new BenchmarkMetric
            {
                Name = name,
                Category = category,
                FramesMeasured = frameTimesMs.Count,
                MeanFrameMs = Math.Round(mean, 3),
                P50FrameMs = Math.Round(p50, 3),
                P95FrameMs = Math.Round(p95, 3),
                P99FrameMs = Math.Round(p99, 3),
                Fps = Math.Round(mean > 0 ? 1000.0 / mean : 0, 2),
                ProcessCpuMsPerFrame = Math.Round(totalCpuMs / Math.Max(1, frameTimesMs.Count), 3),
                PrivateMemoryMb = Math.Round(privateMb, 1),
            };
        }

        private static BenchmarkMetric RunUncappedRasterBenchmark(
            string name,
            string category,
            int width,
            int height,
            Func<(FrameworkElement Root, Action<int> Tick)> factory,
            int measuredFrames)
        {
            const int warmupFrames = 5;
            var (root, tick) = factory();
            root.Width = width;
            root.Height = height;
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();

            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);

            // Warmup
            for (int i = 0; i < warmupFrames; i++)
            {
                tick(i);
                root.UpdateLayout();
                rtb.Clear();
                rtb.Render(root);
            }

            var frameTimesMs = new List<double>(measuredFrames);
            var proc = Process.GetCurrentProcess();
            proc.Refresh();
            TimeSpan cpuStart = proc.TotalProcessorTime;

            var sw = new Stopwatch();
            for (int i = 0; i < measuredFrames; i++)
            {
                sw.Restart();
                tick(warmupFrames + i);
                root.UpdateLayout();
                rtb.Clear();
                rtb.Render(root);
                sw.Stop();
                frameTimesMs.Add(sw.Elapsed.TotalMilliseconds);
            }

            proc.Refresh();
            double totalCpuMs = (proc.TotalProcessorTime - cpuStart).TotalMilliseconds;
            double privateMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);
            root.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));

            frameTimesMs.Sort();
            double mean = frameTimesMs.Average();
            return new BenchmarkMetric
            {
                Name = name,
                Category = category,
                FramesMeasured = frameTimesMs.Count,
                MeanFrameMs = Math.Round(mean, 3),
                P50FrameMs = Math.Round(Percentile(frameTimesMs, 0.50), 3),
                P95FrameMs = Math.Round(Percentile(frameTimesMs, 0.95), 3),
                P99FrameMs = Math.Round(Percentile(frameTimesMs, 0.99), 3),
                Fps = Math.Round(mean > 0 ? 1000.0 / mean : 0, 2),
                ProcessCpuMsPerFrame = Math.Round(totalCpuMs / Math.Max(1, frameTimesMs.Count), 3),
                PrivateMemoryMb = Math.Round(privateMb, 1),
            };
        }

        private static (FrameworkElement, Action<int>) BuildPaths5KAnimated()
        {
            var visual = new AnimatedBezierPathsVisual(5000, 1280, 720);
            return (visual, frame => visual.RenderFrame(frame));
        }

        private static (FrameworkElement, Action<int>) BuildText20KScroll()
        {
            var container = new Canvas { Width = 1280, Height = 720, Background = Brushes.White, ClipToBounds = true };
            var translate = new TranslateTransform();
            var stack = new StackPanel { RenderTransform = translate };

            // 250 lines x ~85 chars = ~21,250 glyphs
            const string sample = "WPF DirectWrite ClearType glyph rendering throughput benchmark 0123456789 ABCDEFGHIJ ";
            var font = new FontFamily("Segoe UI");
            for (int i = 0; i < 250; i++)
            {
                var tb = new TextBlock
                {
                    Text = $"[{i:000}] {sample}",
                    FontFamily = font,
                    FontSize = 13,
                    Foreground = i % 2 == 0 ? Brushes.Black : Brushes.DarkSlateBlue,
                };
                TextOptions.SetTextRenderingMode(tb, TextRenderingMode.ClearType);
                stack.Children.Add(tb);
            }
            container.Children.Add(stack);
            return (container, frame => translate.Y = -((frame * 9.0) % 2400.0));
        }

        private static (FrameworkElement, Action<int>) BuildCards1500()
        {
            var host = new Canvas { Width = 1280, Height = 720, Background = new SolidColorBrush(Color.FromRgb(235, 240, 246)), ClipToBounds = true };
            var xform = new TranslateTransform();
            var inner = new Canvas { RenderTransform = xform };

            var rng = new Random(42);
            var brushes = new Brush[8];
            for (int i = 0; i < brushes.Length; i++)
            {
                var lg = new LinearGradientBrush(
                    Color.FromRgb((byte)(60 + i * 24), (byte)(120 + (i % 3) * 40), (byte)(220 - i * 18)),
                    Color.FromRgb((byte)(230 - i * 15), (byte)(190 - i * 10), (byte)(100 + i * 18)),
                    45);
                lg.Freeze();
                brushes[i] = lg;
            }

            const int cols = 25;
            for (int i = 0; i < 1500; i++)
            {
                int col = i % cols;
                int row = i / cols;
                var border = new Border
                {
                    Width = 48,
                    Height = 32,
                    CornerRadius = new CornerRadius(6),
                    Background = brushes[i % brushes.Length],
                    BorderBrush = Brushes.White,
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = (i % 999).ToString(),
                        FontSize = 10,
                        Foreground = Brushes.White,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                    }
                };
                Canvas.SetLeft(border, col * 51 + rng.Next(-1, 2));
                Canvas.SetTop(border, row * 36);
                inner.Children.Add(border);
            }
            host.Children.Add(inner);
            return (host, frame => xform.Y = -((frame * 11.0) % 1400.0));
        }

        private static (FrameworkElement, Action<int>) BuildEffects64()
        {
            var canvas = new Canvas { Width = 1280, Height = 720, Background = new SolidColorBrush(Color.FromRgb(26, 30, 40)) };
            var transforms = new RotateTransform[64];

            for (int i = 0; i < 64; i++)
            {
                var rot = new RotateTransform(0, 60, 35);
                transforms[i] = rot;

                var card = new Border
                {
                    Width = 120,
                    Height = 70,
                    CornerRadius = new CornerRadius(12),
                    Background = new LinearGradientBrush(
                        Color.FromRgb((byte)(50 + (i * 7) % 180), (byte)(100 + (i * 11) % 140), 230),
                        Color.FromRgb(240, (byte)(80 + (i * 13) % 140), 110),
                        30),
                    RenderTransform = rot,
                    Effect = i % 2 == 0
                        ? new DropShadowEffect { BlurRadius = 16, ShadowDepth = 8, Color = Colors.Black, Opacity = 0.7 }
                        : new BlurEffect { Radius = 6, KernelType = KernelType.Gaussian },
                };
                Canvas.SetLeft(card, 25 + (i % 8) * 155);
                Canvas.SetTop(card, 18 + (i / 8) * 86);
                canvas.Children.Add(card);
            }

            return (canvas, frame =>
            {
                for (int i = 0; i < transforms.Length; i++)
                    transforms[i].Angle = Math.Sin(frame * 0.08 + i * 0.25) * 18.0;
            });
        }

        private static (FrameworkElement, Action<int>) BuildShaderEffectPS30()
        {
            var content = CorrectnessScenes.GetAll()[0].BuildContent();
            var viewbox = new Viewbox { Width = 1024, Height = 640, Child = content };
            var fx = new WaveDistortEffect { Amplitude = 0.015, Frequency = 20.0, ChromaticShift = 0.005 };
            viewbox.Effect = fx;
            return (viewbox, frame => fx.Phase = frame * 0.14);
        }

        private static (FrameworkElement, Action<int>) BuildAllowsTransparency1080p()
        {
            var root = new Canvas { Width = 1920, Height = 1080, Background = Brushes.Transparent };
            var xform = new TranslateTransform();
            var card = new Border
            {
                Width = 1520,
                Height = 820,
                CornerRadius = new CornerRadius(40),
                Background = new LinearGradientBrush(
                    Color.FromArgb(205, 25, 40, 75),
                    Color.FromArgb(145, 110, 40, 120),
                    45),
                BorderBrush = new SolidColorBrush(Color.FromArgb(200, 255, 255, 255)),
                BorderThickness = new Thickness(2),
                RenderTransform = xform,
                Effect = new DropShadowEffect { BlurRadius = 32, ShadowDepth = 10, Opacity = 0.6 },
                Child = new TextBlock
                {
                    Text = "1920x1080 AllowsTransparency Per-Pixel Alpha Benchmark",
                    Foreground = Brushes.White,
                    FontSize = 36,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };
            Canvas.SetLeft(card, 200);
            Canvas.SetTop(card, 130);
            root.Children.Add(card);
            return (root, frame =>
            {
                xform.X = Math.Sin(frame * 0.1) * 90.0;
                xform.Y = Math.Cos(frame * 0.08) * 45.0;
            });
        }

        private static (FrameworkElement, Action<int>) BuildViewport3D40K()
        {
            var grid = new Grid { Width = 1280, Height = 720, Background = new SolidColorBrush(Color.FromRgb(16, 20, 30)) };
            var vp = new Viewport3D
            {
                Camera = new PerspectiveCamera
                {
                    Position = new Point3D(0, 0.8, 4.6),
                    LookDirection = new Vector3D(0, -0.15, -1),
                    UpDirection = new Vector3D(0, 1, 0),
                    FieldOfView = 45,
                }
            };

            // 100 stacks x 200 slices x 2 tris = 40,000 triangles!
            var highPolySphere = CorrectnessScenes.CreateSphereMesh(100, 200, 1.55);
            var mat = new MaterialGroup();
            mat.Children.Add(new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(65, 150, 240))));
            mat.Children.Add(new SpecularMaterial(Brushes.White, 64.0));

            var rot = new AxisAngleRotation3D(new Vector3D(0.25, 1.0, 0.1), 0);
            var group = new Model3DGroup();
            group.Children.Add(new AmbientLight(Color.FromRgb(35, 40, 55)));
            group.Children.Add(new DirectionalLight(Colors.White, new Vector3D(-0.7, -0.6, -0.8)));
            group.Children.Add(new PointLight(Colors.Orange, new Point3D(3, 2, 2)));
            group.Children.Add(new GeometryModel3D(highPolySphere, mat) { Transform = new RotateTransform3D(rot) });

            vp.Children.Add(new ModelVisual3D { Content = group });
            grid.Children.Add(vp);

            return (grid, frame => rot.Angle = (frame * 3.0) % 360.0);
        }

        private static BenchmarkMetric RunHitTest10KBenchmark()
        {
            var paths = new PathGeometry[10];
            var rng = new Random(12345);
            for (int p = 0; p < paths.Length; p++)
            {
                var fig = new PathFigure { StartPoint = new Point(50, 50), IsClosed = true, IsFilled = true };
                for (int s = 0; s < 16; s++)
                {
                    double a = s * 2.0 * Math.PI / 16.0;
                    double r1 = 30 + rng.NextDouble() * 55;
                    double r2 = 30 + rng.NextDouble() * 55;
                    fig.Segments.Add(new BezierSegment(
                        new Point(100 + r1 * Math.Cos(a - 0.15), 100 + r1 * Math.Sin(a - 0.15)),
                        new Point(100 + r2 * Math.Cos(a + 0.15), 100 + r2 * Math.Sin(a + 0.15)),
                        new Point(100 + 60 * Math.Cos(a + 0.35), 100 + 60 * Math.Sin(a + 0.35)),
                        true));
                }
                var g = new PathGeometry { FillRule = p % 2 == 0 ? FillRule.EvenOdd : FillRule.Nonzero };
                g.Figures.Add(fig);
                g.Freeze();
                paths[p] = g;
            }

            var pen = new Pen(Brushes.Black, 6.0) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            var probeCircle = new EllipseGeometry(new Point(100, 100), 18, 18);
            probeCircle.Freeze();

            // Warmup
            int hits = 0;
            for (int i = 0; i < 200; i++)
                if (paths[i % paths.Length].FillContains(new Point(100, 100))) hits++;

            var proc = Process.GetCurrentProcess();
            proc.Refresh();
            var cpu0 = proc.TotalProcessorTime;
            var sw = Stopwatch.StartNew();

            const int iterations = 10_000;
            for (int i = 0; i < iterations; i++)
            {
                var g = paths[i % paths.Length];
                var pt = new Point(40 + (i * 17) % 120, 40 + (i * 29) % 120);
                if (g.FillContains(pt)) hits++;
                if ((i & 3) == 0 && g.StrokeContains(pen, pt)) hits++;
                if ((i & 7) == 0 && g.FillContainsWithDetail(probeCircle) != IntersectionDetail.Empty) hits++;
            }

            sw.Stop();
            proc.Refresh();
            double cpuMs = (proc.TotalProcessorTime - cpu0).TotalMilliseconds;

            return new BenchmarkMetric
            {
                Name = "HitTest_10K_ComplexPaths",
                Category = "Geometry HitTest",
                FramesMeasured = iterations,
                MeanFrameMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3),
                P50FrameMs = Math.Round(sw.Elapsed.TotalMilliseconds / iterations, 5),
                P95FrameMs = 0,
                P99FrameMs = 0,
                Fps = Math.Round(iterations / Math.Max(0.001, sw.Elapsed.TotalSeconds), 1),
                ProcessCpuMsPerFrame = Math.Round(cpuMs, 3),
                PrivateMemoryMb = Math.Round(proc.PrivateMemorySize64 / (1024.0 * 1024.0), 1),
                Notes = $"Total ms for 10K Fill + 2.5K Stroke + 1.25K Detail queries (hits={hits}; Fps=queries/sec)",
            };
        }

        private static BenchmarkMetric RunColdStartBenchmark(string backendName, string? wpfgfxPath)
        {
            string exePath = Environment.ProcessPath!;
            var samples = new List<double>();

            for (int i = 0; i < 3; i++)
            {
                var args = $"--child-coldstart --backend {backendName}";
                if (!string.IsNullOrEmpty(wpfgfxPath))
                    args += $" --wpfgfx \"{wpfgfxPath}\"";

                var psi = new ProcessStartInfo(exePath, args)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    CreateNoWindow = false,
                };
                var sw = Stopwatch.StartNew();
                using var child = Process.Start(psi)!;
                string output = child.StandardOutput.ReadToEnd();
                child.WaitForExit();
                sw.Stop();
                if (child.ExitCode == 0)
                    samples.Add(sw.Elapsed.TotalMilliseconds);
            }

            samples.Sort();
            double mean = samples.Count > 0 ? samples.Average() : 0;
            return new BenchmarkMetric
            {
                Name = "ColdStart_FirstFrame",
                Category = "Startup",
                FramesMeasured = samples.Count,
                MeanFrameMs = Math.Round(mean, 2),
                P50FrameMs = Math.Round(samples.Count > 0 ? Percentile(samples, 0.5) : 0, 2),
                P95FrameMs = Math.Round(samples.Count > 0 ? samples[^1] : 0, 2),
                P99FrameMs = Math.Round(samples.Count > 0 ? samples[^1] : 0, 2),
                Fps = 0,
                ProcessCpuMsPerFrame = 0,
                PrivateMemoryMb = 0,
                Notes = "Wall-clock ms from process launch to first ContentRendered + Rendering tick (3 launches)",
            };
        }

        private static (FrameworkElement Root, Action<int> Tick) BuildWucSwapChainHost1080p()
        {
            const int W = 1920, H = 1080;
            var sc = BenchCompositionSwapChain.Create(W, H);
            var swapHost = new SwapChainSurfaceHost
            {
                Width = W,
                Height = H,
                SwapChainPointer = sc.SwapChainPointer,
            };

            var hudTransform = new TranslateTransform();
            var overlayHud = new Border
            {
                Width = 460,
                Height = 90,
                CornerRadius = new CornerRadius(18),
                Background = new SolidColorBrush(Color.FromArgb(195, 16, 24, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(120, 210, 255)),
                BorderThickness = new Thickness(2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(60, 60, 0, 0),
                RenderTransform = hudTransform,
                Child = new TextBlock
                {
                    Text = "WUC Stage 2 SwapChainSurfaceHost + WPF HUD Overlay",
                    Foreground = Brushes.White,
                    FontSize = 16,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };

            var root = new Grid { Width = W, Height = H, Background = Brushes.Black };
            root.Children.Add(swapHost);
            root.Children.Add(overlayHud);
            root.Unloaded += (_, _) =>
            {
                try { swapHost.Dispose(); } catch { }
                try { sc.Dispose(); } catch { }
            };

            return (root, frame =>
            {
                sc.RenderAndPresent(frame);
                hudTransform.X = (frame * 10) % 900;
                hudTransform.Y = Math.Sin(frame * 0.12) * 40.0 + 40.0;
            });
        }

        private static (FrameworkElement Root, Action<int> Tick) BuildInteropFlipChainD3D12_1080p()
        {
            const int W = 1920, H = 1080, SLOTS = 3;
            var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            var prod = BenchD3D12Producer.Create(img.AdapterLuid);
            using (var pf = prod.CreateProducerFenceHandle()) img.SetProducerFenceHandle(pf);
            using (var rf = img.DuplicateReleaseFenceHandle()) prod.OpenReleaseFence(rf);

            var textures = new IntPtr[SLOTS];
            var slots = new GraphicsSurfaceSlot[SLOTS];
            var releaseValues = new ulong[SLOTS];
            for (int i = 0; i < SLOTS; i++)
            {
                textures[i] = prod.CreateSharedTexture(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, 1);
                using var th = prod.CreateSharedHandle(textures[i]);
                var desc = new GraphicsSurfaceDescriptor { PixelWidth = W, PixelHeight = H, Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm, AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied };
                slots[i] = img.RegisterSurfaceHandle(th, in desc);
            }

            var host = new Image { Source = img, Width = W, Height = H, Stretch = Stretch.Fill };
            host.Unloaded += (_, _) =>
            {
                for (int i = 0; i < SLOTS; i++) { try { slots[i].Dispose(); } catch { } }
                try { img.Dispose(); } catch { }
                try { prod.Dispose(); } catch { }
                for (int i = 0; i < SLOTS; i++) NativeD3D.ReleaseCom(textures[i]);
            };

            return (host, frame =>
            {
                int idx = frame % SLOTS;
                ulong fence = prod.RenderBarsAndSignal(textures[idx], W, H, frame, waitReleaseValue: releaseValues[idx]);
                releaseValues[idx] = img.Present(slots[idx], fence);
            });
        }

        private static (FrameworkElement Root, Action<int> Tick) BuildInteropSharedFenceD3D11_1080p()
        {
            const int W = 1920, H = 1080, SLOTS = 3;
            var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            var prod = BenchD3D11Producer.Create(img.AdapterLuid);
            using (var pf = prod.CreateProducerFenceHandle()) img.SetProducerFenceHandle(pf);
            using (var rf = img.DuplicateReleaseFenceHandle()) prod.OpenReleaseFence(rf);

            var textures = new IntPtr[SLOTS];
            var slots = new GraphicsSurfaceSlot[SLOTS];
            var releaseValues = new ulong[SLOTS];
            for (int i = 0; i < SLOTS; i++)
            {
                textures[i] = prod.CreateSharedTexture(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm);
                using var th = prod.CreateSharedTextureHandle(textures[i]);
                var desc = new GraphicsSurfaceDescriptor { PixelWidth = W, PixelHeight = H, Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm, AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied };
                slots[i] = img.RegisterSurfaceHandle(th, in desc);
            }

            var host = new Image { Source = img, Width = W, Height = H, Stretch = Stretch.Fill };
            host.Unloaded += (_, _) =>
            {
                for (int i = 0; i < SLOTS; i++) { try { slots[i].Dispose(); } catch { } }
                try { img.Dispose(); } catch { }
                try { prod.Dispose(); } catch { }
                for (int i = 0; i < SLOTS; i++) NativeD3D.ReleaseCom(textures[i]);
            };

            return (host, frame =>
            {
                int idx = frame % SLOTS;
                ulong fence = prod.RenderQuadrantsAndSignal(textures[idx], W, H, frame, waitReleaseValue: releaseValues[idx]);
                releaseValues[idx] = img.Present(slots[idx], fence);
            });
        }

        private static (FrameworkElement Root, Action<int> Tick) BuildInteropMsaa4xD3D12_720p()
        {
            const int W = 1280, H = 720, SLOTS = 2;
            var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.CopyDirtyRects);
            var prod = BenchD3D12Producer.Create(img.AdapterLuid);
            using (var pf = prod.CreateProducerFenceHandle()) img.SetProducerFenceHandle(pf);
            using (var rf = img.DuplicateReleaseFenceHandle()) prod.OpenReleaseFence(rf);

            var textures = new IntPtr[SLOTS];
            var slots = new GraphicsSurfaceSlot[SLOTS];
            var releaseValues = new ulong[SLOTS];
            for (int i = 0; i < SLOTS; i++)
            {
                textures[i] = prod.CreateSharedTexture(W, H, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, sampleCount: 4);
                using var th = prod.CreateSharedHandle(textures[i]);
                var desc = new GraphicsSurfaceDescriptor { PixelWidth = W, PixelHeight = H, Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm, AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied, SampleCount = 4 };
                slots[i] = img.RegisterSurfaceHandle(th, in desc);
            }

            var host = new Image { Source = img, Width = W, Height = H, Stretch = Stretch.Fill };
            host.Unloaded += (_, _) =>
            {
                for (int i = 0; i < SLOTS; i++) { try { slots[i].Dispose(); } catch { } }
                try { img.Dispose(); } catch { }
                try { prod.Dispose(); } catch { }
                for (int i = 0; i < SLOTS; i++) NativeD3D.ReleaseCom(textures[i]);
            };

            return (host, frame =>
            {
                int idx = frame % SLOTS;
                ulong fence = prod.RenderBarsAndSignal(textures[idx], W, H, frame, waitReleaseValue: releaseValues[idx]);
                releaseValues[idx] = img.Present(slots[idx], fence);
            });
        }

        private static BenchmarkMetric? RunLegacyD3DImageBenchmark(int width, int height, int measuredFrames)
        {
            const int warmupFrames = 15;
            var d3dImg = new D3DImage();
            var host = new Image { Source = d3dImg, Width = width, Height = height, Stretch = Stretch.Fill };
            var win = new Window
            {
                Title = "WpfRenderBench - Interop_LegacyD3DImage_1080p",
                Width = width, Height = height, Left = 40, Top = 40,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Background = Brushes.Black, ShowInTaskbar = false, Content = host,
            };

            BenchD3D9LegacyProducer? prod = null;
            var frameTimesMs = new List<double>(measuredFrames);
            var proc = Process.GetCurrentProcess();
            TimeSpan cpuStart = TimeSpan.Zero;
            var frameSw = new Stopwatch();
            int frameIndex = 0;
            var tcs = new DispatcherFrame();

            void OnRendering(object? s, EventArgs e)
            {
                if (prod == null)
                {
                    CompositionTarget.Rendering -= OnRendering;
                    tcs.Continue = false;
                    return;
                }

                if (frameIndex == warmupFrames)
                {
                    proc.Refresh();
                    cpuStart = proc.TotalProcessorTime;
                    frameSw.Restart();
                }
                else if (frameIndex > warmupFrames)
                {
                    frameTimesMs.Add(frameSw.Elapsed.TotalMilliseconds);
                    frameSw.Restart();
                }

                if (frameTimesMs.Count >= measuredFrames)
                {
                    CompositionTarget.Rendering -= OnRendering;
                    tcs.Continue = false;
                    return;
                }

                prod.RenderFrame(frameIndex);
                d3dImg.Lock();
                d3dImg.AddDirtyRect(new Int32Rect(0, 0, width, height));
                d3dImg.Unlock();
                frameIndex++;
            }

            win.Loaded += (_, _) =>
            {
                IntPtr hwnd = new WindowInteropHelper(win).Handle;
                prod = BenchD3D9LegacyProducer.TryCreate(hwnd, width, height);
                if (prod != null)
                {
                    d3dImg.Lock();
                    d3dImg.SetBackBuffer(D3DResourceType.IDirect3DSurface9, prod.Surface, enableSoftwareFallback: true);
                    d3dImg.Unlock();
                    CompositionTarget.Rendering += OnRendering;
                }
                else
                {
                    tcs.Continue = false;
                }
            };

            win.Show();
            Dispatcher.PushFrame(tcs);

            proc.Refresh();
            double totalCpuMs = (proc.TotalProcessorTime - cpuStart).TotalMilliseconds;
            double privateMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);

            if (prod != null)
            {
                d3dImg.Lock();
                d3dImg.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                d3dImg.Unlock();
            }
            win.Close();
            prod?.Dispose();

            if (frameTimesMs.Count == 0)
            {
                Console.WriteLine("    (Skipped Interop_LegacyD3DImage_1080p: D3D9Ex unavailable on this display session)");
                return null;
            }

            frameTimesMs.Sort();
            double mean = frameTimesMs.Average();
            return new BenchmarkMetric
            {
                Name = "Interop_LegacyD3DImage_1080p",
                Category = "Interop / Legacy D3D9",
                FramesMeasured = frameTimesMs.Count,
                MeanFrameMs = Math.Round(mean, 3),
                P50FrameMs = Math.Round(Percentile(frameTimesMs, 0.50), 3),
                P95FrameMs = Math.Round(Percentile(frameTimesMs, 0.95), 3),
                P99FrameMs = Math.Round(Percentile(frameTimesMs, 0.99), 3),
                Fps = Math.Round(mean > 0 ? 1000.0 / mean : 0, 2),
                ProcessCpuMsPerFrame = Math.Round(totalCpuMs / Math.Max(1, frameTimesMs.Count), 3),
                PrivateMemoryMb = Math.Round(privateMb, 1),
                Notes = "Legacy D3DImage v1 (D3D9Ex Lock/AddDirtyRect/Unlock)",
            };
        }

        private static BenchmarkMetric RunPresentMicroBenchmark(int width, int height, int iterations)
        {
            const int SLOTS = 3;
            using var img = new GraphicsSurfaceImage(GraphicsSurfacePresentMode.FlipChainZeroCopy);
            using var prod = BenchD3D12Producer.Create(img.AdapterLuid);
            using (var pf = prod.CreateProducerFenceHandle()) img.SetProducerFenceHandle(pf);
            using (var rf = img.DuplicateReleaseFenceHandle()) prod.OpenReleaseFence(rf);

            var textures = new IntPtr[SLOTS];
            var slots = new GraphicsSurfaceSlot[SLOTS];
            var releaseValues = new ulong[SLOTS];
            try
            {
                for (int i = 0; i < SLOTS; i++)
                {
                    textures[i] = prod.CreateSharedTexture(width, height, (uint)GraphicsSurfaceFormat.B8G8R8A8_UNorm, 1);
                    using var th = prod.CreateSharedHandle(textures[i]);
                    var desc = new GraphicsSurfaceDescriptor { PixelWidth = width, PixelHeight = height, Format = GraphicsSurfaceFormat.B8G8R8A8_UNorm, AlphaMode = GraphicsSurfaceAlphaMode.Premultiplied };
                    slots[i] = img.RegisterSurfaceHandle(th, in desc);
                }

                // Pre-signal one frame per slot so we isolate pure UI-thread Present() overhead
                ulong f = prod.RenderBarsAndSignal(textures[0], width, height, 0);
                for (int w = 0; w < 20; w++) img.Present(slots[w % SLOTS], f);

                var timesMs = new List<double>(iterations);
                var proc = Process.GetCurrentProcess();
                proc.Refresh();
                var cpu0 = proc.TotalProcessorTime;
                var sw = new Stopwatch();
                for (int i = 0; i < iterations; i++)
                {
                    int idx = i % SLOTS;
                    sw.Restart();
                    releaseValues[idx] = img.Present(slots[idx], f);
                    sw.Stop();
                    timesMs.Add(sw.Elapsed.TotalMilliseconds);
                }

                proc.Refresh();
                double totalCpuMs = (proc.TotalProcessorTime - cpu0).TotalMilliseconds;
                timesMs.Sort();
                double mean = timesMs.Average();
                return new BenchmarkMetric
                {
                    Name = "Interop_PresentMicro_1080p",
                    Category = "Interop / UI Present()",
                    FramesMeasured = iterations,
                    MeanFrameMs = Math.Round(mean, 4),
                    P50FrameMs = Math.Round(Percentile(timesMs, 0.50), 4),
                    P95FrameMs = Math.Round(Percentile(timesMs, 0.95), 4),
                    P99FrameMs = Math.Round(Percentile(timesMs, 0.99), 4),
                    Fps = Math.Round(mean > 0 ? 1000.0 / mean : 0, 1),
                    ProcessCpuMsPerFrame = Math.Round(totalCpuMs / iterations, 4),
                    PrivateMemoryMb = Math.Round(proc.PrivateMemorySize64 / (1024.0 * 1024.0), 1),
                    Notes = $"Pure UI-thread GraphicsSurfaceImage.Present() overhead (mean={mean * 1000.0:F1} us/call, zero CPU stalls)",
                };
            }
            finally
            {
                for (int i = 0; i < SLOTS; i++) { try { slots[i]?.Dispose(); } catch { } }
                for (int i = 0; i < SLOTS; i++) NativeD3D.ReleaseCom(textures[i]);
            }
        }

        private static string? _benchVideo720pPath;

        private static string EnsureBenchVideo720p()
        {
            if (_benchVideo720pPath != null && File.Exists(_benchVideo720pPath))
            {
                return _benchVideo720pPath;
            }
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "wpf_renderbench_720p_quadrants.mp4");
            if (!File.Exists(path) || new FileInfo(path).Length < 4096)
            {
                MediaEngineVerificationSuite.GenerateQuadrantH264Mp4(path, width: 1280, height: 720, fps: 30, frameCount: 120);
            }
            _benchVideo720pPath = path;
            return path;
        }

        private static (FrameworkElement Root, Action<int> Tick) BuildVideoDirectComposition720p()
        {
            string mp4 = EnsureBenchVideo720p();
            var media = new MediaElement
            {
                Width = 1280,
                Height = 720,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                IsMuted = true,
                Source = new Uri(mp4, UriKind.Absolute),
            };
            media.MediaEnded += (_, _) =>
            {
                media.Position = TimeSpan.Zero;
                media.Play();
            };

            var hudTransform = new TranslateTransform();
            var hud = new Border
            {
                Width = 220,
                Height = 48,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(200, 20, 24, 34)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(110, 210, 255)),
                BorderThickness = new Thickness(1.5),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(24, 24, 0, 0),
                RenderTransform = hudTransform,
                Child = new TextBlock
                {
                    Text = "DirectComp + WPF Overlay",
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };

            var grid = new Grid { Width = 1280, Height = 720, Background = Brushes.Black };
            grid.Children.Add(media);
            grid.Children.Add(hud);

            grid.Loaded += (_, _) => media.Play();
            grid.Unloaded += (_, _) =>
            {
                try { media.Stop(); media.Close(); } catch { }
            };

            return (grid, frame =>
            {
                hudTransform.X = 200.0 * (0.5 + 0.5 * Math.Sin(frame * 0.06));
                hudTransform.Y = 40.0 * (0.5 + 0.5 * Math.Cos(frame * 0.04));
            });
        }

        private static (FrameworkElement Root, Action<int> Tick) BuildVideoFrameServerVisualBrush720p()
        {
            string mp4 = EnsureBenchVideo720p();
            var player = new MediaPlayer { IsMuted = true };
            player.MediaEnded += (_, _) =>
            {
                player.Position = TimeSpan.Zero;
                player.Play();
            };

            var videoBrush = new DrawingBrush(new VideoDrawing
            {
                Player = player,
                Rect = new Rect(0, 0, 1280, 720),
            })
            {
                Stretch = Stretch.UniformToFill,
            };

            var canvas = new Canvas { Width = 1280, Height = 720, Background = new SolidColorBrush(Color.FromRgb(18, 22, 28)) };
            var rotations = new RotateTransform[4];
            for (int i = 0; i < 4; i++)
            {
                int col = i % 2;
                int row = i / 2;
                var rot = new RotateTransform(0, 280, 155);
                rotations[i] = rot;
                var card = new Border
                {
                    Width = 560,
                    Height = 310,
                    CornerRadius = new CornerRadius(14),
                    Background = videoBrush,
                    BorderBrush = Brushes.White,
                    BorderThickness = new Thickness(2),
                    RenderTransform = rot,
                };
                Canvas.SetLeft(card, 50 + col * 620);
                Canvas.SetTop(card, 35 + row * 340);
                canvas.Children.Add(card);
            }

            canvas.Loaded += (_, _) =>
            {
                player.Open(new Uri(mp4, UriKind.Absolute));
                player.Play();
            };
            canvas.Unloaded += (_, _) =>
            {
                try { player.Stop(); player.Close(); } catch { }
            };

            return (canvas, frame =>
            {
                for (int i = 0; i < rotations.Length; i++)
                {
                    rotations[i].Angle = 6.0 * Math.Sin(frame * 0.05 + i * 1.1);
                }
            });
        }

        private static double Percentile(List<double> sorted, double p)
        {
            if (sorted.Count == 0) return 0;
            double idx = p * (sorted.Count - 1);
            int lo = (int)Math.Floor(idx);
            int hi = (int)Math.Ceiling(idx);
            return lo == hi ? sorted[lo] : sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
        }

        private sealed class AnimatedBezierPathsVisual : FrameworkElement
        {
            private const int GroupCount = 32;
            private readonly DrawingVisual _visual = new();
            private readonly TranslateTransform[] _groupTransforms;
            private readonly (double Vx, double Vy)[] _groupVelocities;

            public AnimatedBezierPathsVisual(int count, int w, int h)
            {
                Width = w;
                Height = h;
                AddVisualChild(_visual);
                AddLogicalChild(_visual);

                var rng = new Random(7);
                var templates = new PathGeometry[4];
                for (int t = 0; t < templates.Length; t++)
                {
                    var fig = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true, IsFilled = true };
                    fig.Segments.Add(new BezierSegment(new Point(14 + t * 3, -12), new Point(26, 12 + t * 2), new Point(12, 20), true));
                    fig.Segments.Add(new BezierSegment(new Point(-6, 16), new Point(-10, -4), new Point(0, 0), true));
                    var g = new PathGeometry();
                    g.Figures.Add(fig);
                    g.Freeze();
                    templates[t] = g;
                }

                var brushes = new Brush[8];
                var pens = new Pen[8];
                for (int i = 0; i < 8; i++)
                {
                    var b = new SolidColorBrush(Color.FromArgb(200, (byte)(50 + i * 25), (byte)(210 - i * 18), (byte)(90 + (i % 4) * 40)));
                    b.Freeze();
                    brushes[i] = b;
                    var p = new Pen(Brushes.Black, 1.0);
                    p.Freeze();
                    pens[i] = p;
                }

                _groupTransforms = new TranslateTransform[GroupCount];
                _groupVelocities = new (double, double)[GroupCount];
                for (int g = 0; g < GroupCount; g++)
                {
                    _groupTransforms[g] = new TranslateTransform();
                    double angle = g * (2.0 * Math.PI / GroupCount);
                    double speed = 1.5 + (g % 5) * 0.6;
                    _groupVelocities[g] = (Math.Cos(angle) * speed, Math.Sin(angle) * speed);
                }

                // Record all 5,000 individual Bezier geometries once across 32 independently animated
                // velocity groups so every path renders and moves every frame without saturating the
                // UI thread in 10,000 per-frame DependencyProperty updates.
                var groupItems = new List<(double X, double Y, int Style, int Template, bool Stroked)>[GroupCount];
                for (int g = 0; g < GroupCount; g++) groupItems[g] = new(count / GroupCount + 1);

                for (int i = 0; i < count; i++)
                {
                    groupItems[i % GroupCount].Add((
                        rng.NextDouble() * (w - 30),
                        rng.NextDouble() * (h - 30),
                        i % 8,
                        i & 3,
                        (i & 3) == 0));
                }

                using var dc = _visual.RenderOpen();
                dc.DrawRectangle(Brushes.WhiteSmoke, null, new Rect(0, 0, w, h));
                for (int g = 0; g < GroupCount; g++)
                {
                    dc.PushTransform(_groupTransforms[g]);
                    foreach (var it in groupItems[g])
                    {
                        var offset = new TranslateTransform(it.X, it.Y);
                        offset.Freeze();
                        dc.PushTransform(offset);
                        dc.DrawGeometry(brushes[it.Style], it.Stroked ? pens[it.Style] : null, templates[it.Template]);
                        dc.Pop();
                    }
                    dc.Pop();
                }
            }

            protected override int VisualChildrenCount => 1;
            protected override Visual GetVisualChild(int index) => _visual;

            public void RenderFrame(int frame)
            {
                for (int g = 0; g < GroupCount; g++)
                {
                    var (vx, vy) = _groupVelocities[g];
                    _groupTransforms[g].X = Math.Sin(frame * 0.06 + g * 0.4) * 45.0 + vx * (frame % 30) * 0.5;
                    _groupTransforms[g].Y = Math.Cos(frame * 0.05 + g * 0.3) * 35.0 + vy * (frame % 30) * 0.5;
                }
            }
        }
    }
}
