using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WpfRenderBench.Imaging;
using WpfRenderBench.Interop;

namespace WpfRenderBench.Tests
{
    public sealed class WucVerificationResult
    {
        public int TotalCases { get; set; }
        public int Passed { get; set; }
        public int Failed => TotalCases - Passed;
        public double ElapsedMs { get; set; }
        public List<string> Details { get; set; } = new();
        public List<string> Failures { get; set; } = new();
    }

    /// <summary>
    /// Live runtime verification suite for Milestone 6:
    /// 1. Regular non-layered top-level windows with WS_EX_NOREDIRECTIONBITMAP + opaque WUC background visual
    /// 2. GPU-flipped AllowsTransparency="True" layered windows with pixel-accurate, &lt;= 10 fps throttled SetWindowRgn + trailing settle
    /// 3. Stage 2 WUC sandwich compositing (SwapChainSurfaceHost + CompositionVisualHost + custom WUC visual + lazy overlay)
    /// </summary>
    public static class WucStage2VerificationSuite
    {
        private const int GWL_EXSTYLE = -20;
        private const long WS_EX_LAYERED = 0x00080000L;
        private const long WS_EX_NOREDIRECTIONBITMAP = 0x00200000L;
        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll")]
        private static extern int GetWindowRgn(IntPtr hWnd, IntPtr hRgn);

        [DllImport("user32.dll")]
        private static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);

        [DllImport("gdi32.dll")]
        private static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);

        [DllImport("gdi32.dll")]
        private static extern bool PtInRegion(IntPtr hRgn, int x, int y);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        public static WucVerificationResult Run(string backend, string outputDir)
        {
            var result = new WucVerificationResult();
            var sw = Stopwatch.StartNew();
            bool expectD3D12 = backend.StartsWith("d3d12", StringComparison.OrdinalIgnoreCase);

            string screenshotsDir = Path.Combine(outputDir, "m6_verify");
            Directory.CreateDirectory(screenshotsDir);

            void Check(string name, bool condition, string detail)
            {
                result.TotalCases++;
                string line = condition
                    ? $"PASS [{name}]: {detail}"
                    : $"FAIL [{name}]: {detail}";
                if (condition)
                {
                    result.Passed++;
                    result.Details.Add(line);
                }
                else
                {
                    result.Failures.Add(line);
                }
                Console.WriteLine($"  [wuc] {line}");
                Console.Out.Flush();
            }

            RunNonLayeredNoRedirectionTest(expectD3D12, screenshotsDir, Check);
            if (expectD3D12)
            {
                RunNonScaledSwapChainResizeTest(screenshotsDir, Check);
            }
            RunGpuLayeredRegionTest(expectD3D12, screenshotsDir, Check);
            RunStage2SandwichTest(expectD3D12, screenshotsDir, Check);
            if (expectD3D12)
            {
                RunProcessRenderModeWarpFallbackTest(backend, Check);
            }

            sw.Stop();
            result.ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            return result;
        }

        private static void RunNonLayeredNoRedirectionTest(
            bool expectD3D12,
            string screenshotsDir,
            Action<string, bool, string> check)
        {
            check(
                "NonLayered_FeatureFlag",
                CompositionInterop.IsNoRedirectionWindowEnabled == expectD3D12,
                $"IsNoRedirectionWindowEnabled={CompositionInterop.IsNoRedirectionWindowEnabled} (expected {expectD3D12})");

            // 1. Standard framed non-layered top-level window
            var card = new Border
            {
                Margin = new Thickness(24),
                CornerRadius = new CornerRadius(14),
                Background = new LinearGradientBrush(Color.FromRgb(42, 82, 152), Color.FromRgb(30, 60, 114), 45),
                BorderBrush = new SolidColorBrush(Color.FromRgb(140, 195, 255)),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(20),
                Child = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "WS_EX_NOREDIRECTIONBITMAP Non-Layered Window",
                            Foreground = Brushes.White,
                            FontSize = 20,
                            FontWeight = FontWeights.SemiBold,
                        },
                        new TextBlock
                        {
                            Text = "Bottom-most opaque WUC SpriteVisual (RelativeSizeAdjustment={1,1}) with standard Win32 chrome",
                            Foreground = new SolidColorBrush(Color.FromRgb(210, 230, 255)),
                            FontSize = 13,
                            Margin = new Thickness(0, 8, 0, 0),
                            TextWrapping = TextWrapping.Wrap,
                        }
                    }
                }
            };

            var win = new Window
            {
                Title = "WPF M6 Non-Layered WS_EX_NOREDIRECTIONBITMAP Test",
                Width = 640,
                Height = 360,
                Left = 100,
                Top = 100,
                WindowStyle = WindowStyle.SingleBorderWindow,
                AllowsTransparency = false,
                Background = new SolidColorBrush(Color.FromRgb(18, 28, 48)),
                ShowInTaskbar = false,
                Topmost = true,
                Content = card,
            };

            win.Show();
            PumpFrames(6);
            Thread.Sleep(50);
            PumpFrames(2);

            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            bool hasNoRedir = (exStyle & WS_EX_NOREDIRECTIONBITMAP) != 0;
            bool hasLayered = (exStyle & WS_EX_LAYERED) != 0;

            check(
                "NonLayered_ExStyleFlags",
                hasNoRedir == expectD3D12 && !hasLayered,
                $"ExStyle=0x{exStyle:X8}, HasNoRedir={hasNoRedir} (expected {expectD3D12}), HasLayered={hasLayered}");

            if (expectD3D12)
            {
                bool gotDiag = CompositionInterop.TryGetWindowDiagnostics(hwnd, out var diag);
                check(
                    "NonLayered_WucDiagnostics",
                    gotDiag && diag.IsUsingWuc && diag.HasNoRedirectionBitmap && diag.HasOpaqueBackgroundVisual && !diag.IsGpuLayeredActive && !diag.IsOverlayAllocated,
                    $"gotDiag={gotDiag}, IsUsingWuc={diag.IsUsingWuc}, HasNoRedir={diag.HasNoRedirectionBitmap}, HasOpaqueBg={diag.HasOpaqueBackgroundVisual}, IsGpuLayered={diag.IsGpuLayeredActive}, OverlayAlloc={diag.IsOverlayAllocated}");

                // Exercise dynamic HwndTarget.BackgroundColor sync to the opaque WUC background visual
                var hwndSrc = (HwndSource?)PresentationSource.FromVisual(win);
                if (hwndSrc?.CompositionTarget != null)
                {
                    hwndSrc.CompositionTarget.BackgroundColor = Color.FromRgb(22, 64, 48);
                }
                win.InvalidateVisual();
                PumpFrames(4);
            }

            var bmp = ImageCaptureAndCompare.CaptureWindowScreen(win);
            if (bmp != null)
            {
                ImageCaptureAndCompare.SavePng(bmp, Path.Combine(screenshotsDir, "m6_nonlayered_framed.png"));
            }

            // 2. Verify WS_CHILD HwndSource does NOT receive WS_EX_NOREDIRECTIONBITMAP
            var childParams = new HwndSourceParameters("ChildHwndNoRedirCheck")
            {
                ParentWindow = hwnd,
                WindowStyle = WS_CHILD | WS_VISIBLE,
                PositionX = 10,
                PositionY = 10,
                Width = 120,
                Height = 60,
            };
            using (var childSrc = new HwndSource(childParams))
            {
                long childEx = GetWindowLongPtr(childSrc.Handle, GWL_EXSTYLE).ToInt64();
                bool childHasNoRedir = (childEx & WS_EX_NOREDIRECTIONBITMAP) != 0;
                check(
                    "ChildHwnd_NoRedirectionSkipped",
                    !childHasNoRedir,
                    $"ChildHwnd ExStyle=0x{childEx:X8}, HasNoRedir={childHasNoRedir} (expected false)");
            }

            win.Close();
            PumpFrames(2);
        }

        private static void RunNonScaledSwapChainResizeTest(
            string screenshotsDir,
            Action<string, bool, string> check)
        {
            // Render a crisp two-half (Red | Blue) borderless non-layered window with a distinctive
            // Green opaque WUC background visual, then resize the HWND via SetWindowPos WITHOUT
            // pumping the WPF Dispatcher (so DWM composites the resized HWND before WPF re-presents).
            // The swap chain must stay 1:1 unscaled anchored top-left while the stretched opaque
            // background visual fills newly exposed right/bottom gutters.
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var leftRect = new Border { Background = new SolidColorBrush(Color.FromRgb(230, 30, 30)) };
            var rightRect = new Border { Background = new SolidColorBrush(Color.FromRgb(30, 60, 230)) };
            Grid.SetColumn(leftRect, 0);
            Grid.SetColumn(rightRect, 1);
            grid.Children.Add(leftRect);
            grid.Children.Add(rightRect);

            var win = new Window
            {
                Title = "WPF M6 Non-Scaled SwapChain Resize Test",
                Width = 240,
                Height = 180,
                Left = 120,
                Top = 120,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = false,
                ShowInTaskbar = false,
                Topmost = true,
                Content = grid,
            };

            win.Show();
            PumpFrames(4);

            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            var hwndSrc = (HwndSource?)PresentationSource.FromVisual(win);
            if (hwndSrc?.CompositionTarget != null)
            {
                hwndSrc.CompositionTarget.BackgroundColor = Color.FromRgb(20, 220, 50);
            }
            win.InvalidateVisual();
            PumpFrames(6);
            Thread.Sleep(50);

            GetClientRect(hwnd, out RECT initRc);
            int initW = initRc.Right - initRc.Left;
            int initH = initRc.Bottom - initRc.Top;

            static (byte r, byte g, byte b) SamplePixel(System.Windows.Media.Imaging.BitmapSource bmp, int x, int y)
            {
                byte[] bgra = new byte[4];
                int cx = Math.Clamp(x, 0, bmp.PixelWidth - 1);
                int cy = Math.Clamp(y, 0, bmp.PixelHeight - 1);
                bmp.CopyPixels(new Int32Rect(cx, cy, 1, 1), bgra, 4, 0);
                return (bgra[2], bgra[1], bgra[0]);
            }

            static bool IsRed((byte r, byte g, byte b) p) => p.r > 180 && p.g < 80 && p.b < 80;
            static bool IsBlue((byte r, byte g, byte b) p) => p.b > 180 && p.r < 80 && p.g < 100;
            static bool IsExpectedGreen((byte r, byte g, byte b) p) =>
                Math.Abs(p.r - 20) <= 6 && Math.Abs(p.g - 220) <= 6 && Math.Abs(p.b - 50) <= 6;

            // 1. Grow HWND without pumping WPF render/present: old swap chain must remain 1:1 top-left,
            // and right/bottom gutters must show the stretched Green opaque background visual in exact sRGB.
            int grownW = initW + 180;
            int grownH = initH + 120;
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, grownW, grownH, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
            Thread.Sleep(80);

            var bmpGrown = ImageCaptureAndCompare.CaptureWindowScreen(win);
            if (bmpGrown != null)
            {
                ImageCaptureAndCompare.SavePng(bmpGrown, Path.Combine(screenshotsDir, "m6_resize_grow_unscaled.png"));
                var pOldLeft = SamplePixel(bmpGrown, initW / 4, initH / 2);
                var pOldRight = SamplePixel(bmpGrown, (initW * 3) / 4, initH / 2);
                var pRightGutter = SamplePixel(bmpGrown, initW + 90, initH / 2);
                var pBottomGutter = SamplePixel(bmpGrown, initW / 4, initH + 60);

                bool growUnscaled = IsRed(pOldLeft) && IsBlue(pOldRight) && IsExpectedGreen(pRightGutter) && IsExpectedGreen(pBottomGutter);
                check(
                    "NonLayered_ResizeGrow_UnscaledWithStretchedBg",
                    growUnscaled,
                    $"init={initW}x{initH}, grown={bmpGrown.PixelWidth}x{bmpGrown.PixelHeight}, oldLeft=RGB{pOldLeft}, oldRight=RGB{pOldRight}, rightGutter=RGB{pRightGutter}, bottomGutter=RGB{pBottomGutter}");
            }
            else
            {
                check("NonLayered_ResizeGrow_UnscaledWithStretchedBg", false, "CaptureWindowScreen returned null");
            }

            // 2. Let WPF process resize and present the new grown frame cleanly at 1:1.
            PumpFrames(6);
            Thread.Sleep(50);

            var bmpSettled = ImageCaptureAndCompare.CaptureWindowScreen(win);
            if (bmpSettled != null)
            {
                ImageCaptureAndCompare.SavePng(bmpSettled, Path.Combine(screenshotsDir, "m6_resize_grown_settled.png"));
                var pNewLeft = SamplePixel(bmpSettled, grownW / 4, grownH / 2);
                var pNewRight = SamplePixel(bmpSettled, (grownW * 3) / 4, grownH / 2);
                bool settledOk = IsRed(pNewLeft) && IsBlue(pNewRight);
                check(
                    "NonLayered_ResizeGrow_SettledFrame1to1",
                    settledOk,
                    $"settled={bmpSettled.PixelWidth}x{bmpSettled.PixelHeight}, left=RGB{pNewLeft}, right=RGB{pNewRight}");
            }
            else
            {
                check("NonLayered_ResizeGrow_SettledFrame1to1", false, "CaptureWindowScreen returned null");
            }

            // 3. Shrink HWND to 45% of settled width without pumping WPF render/present:
            // unscaled swap chain must clip to the Red left half (not squash Blue into the right edge).
            int shrunkW = Math.Max(40, (grownW * 45) / 100);
            int shrunkH = Math.Max(40, (grownH * 60) / 100);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, shrunkW, shrunkH, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
            Thread.Sleep(80);

            var bmpShrunk = ImageCaptureAndCompare.CaptureWindowScreen(win);
            if (bmpShrunk != null)
            {
                ImageCaptureAndCompare.SavePng(bmpShrunk, Path.Combine(screenshotsDir, "m6_resize_shrink_unscaled.png"));
                var pShrunkRightEdge = SamplePixel(bmpShrunk, (shrunkW * 85) / 100, shrunkH / 2);
                check(
                    "NonLayered_ResizeShrink_UnscaledClipped",
                    IsRed(pShrunkRightEdge),
                    $"shrunk={bmpShrunk.PixelWidth}x{bmpShrunk.PixelHeight} (from {grownW}x{grownH}), probe85Pct=RGB{pShrunkRightEdge} (expected Red, not squashed Blue)");
            }
            else
            {
                check("NonLayered_ResizeShrink_UnscaledClipped", false, "CaptureWindowScreen returned null");
            }

            win.Close();
            PumpFrames(2);
        }

        private static void RunGpuLayeredRegionTest(
            bool expectD3D12,
            string screenshotsDir,
            Action<string, bool, string> check)
        {
            check(
                "Layered_FeatureFlag",
                CompositionInterop.IsGpuLayeredPresentationEnabled == expectD3D12,
                $"IsGpuLayeredPresentationEnabled={CompositionInterop.IsGpuLayeredPresentationEnabled} (expected {expectD3D12})");

            var backdrop = new Window
            {
                Width = 680,
                Height = 460,
                Left = 80,
                Top = 80,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Background = new LinearGradientBrush(Color.FromRgb(255, 195, 70), Color.FromRgb(65, 195, 225), 0),
            };
            backdrop.Show();
            PumpFrames(3);

            var canvas = new Canvas { Width = 640, Height = 420, Background = Brushes.Transparent };
            var leftCard = new Border
            {
                Width = 200,
                Height = 160,
                CornerRadius = new CornerRadius(24),
                Background = new SolidColorBrush(Color.FromArgb(230, 28, 45, 80)),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(2),
                Child = new TextBlock
                {
                    Text = "Opaque Hit Card",
                    Foreground = Brushes.White,
                    FontSize = 18,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };
            Canvas.SetLeft(leftCard, 40);
            Canvas.SetTop(leftCard, 40);
            canvas.Children.Add(leftCard);

            var movingBadge = new Border
            {
                Width = 180,
                Height = 120,
                CornerRadius = new CornerRadius(20),
                Background = new SolidColorBrush(Color.FromArgb(240, 210, 65, 95)),
                BorderBrush = Brushes.White,
                BorderThickness = new Thickness(2),
                Child = new TextBlock
                {
                    Text = "Moving Badge",
                    Foreground = Brushes.White,
                    FontSize = 16,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };
            Canvas.SetLeft(movingBadge, 380);
            Canvas.SetTop(movingBadge, 220);
            canvas.Children.Add(movingBadge);

            var win = new Window
            {
                Title = "WPF M6 GPU-Flipped Layered Window Test",
                Width = 640,
                Height = 420,
                Left = 100,
                Top = 100,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                Topmost = true,
                Owner = backdrop,
                Content = canvas,
            };

            win.Show();
            PumpFrames(8);
            Thread.Sleep(130);
            PumpFrames(3);

            IntPtr hwnd = new WindowInteropHelper(win).Handle;
            long exStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64();
            bool hasNoRedir = (exStyle & WS_EX_NOREDIRECTIONBITMAP) != 0;
            bool hasLayered = (exStyle & WS_EX_LAYERED) != 0;

            if (expectD3D12)
            {
                check(
                    "Layered_ExStyleGpuFlipped",
                    hasNoRedir && !hasLayered,
                    $"ExStyle=0x{exStyle:X8}, HasNoRedir={hasNoRedir}, HasLayered={hasLayered}");

                CompositionInterop.ApplyPendingLayeredRegion(hwnd);
                PumpFrames(2);

                bool gotDiag = CompositionInterop.TryGetWindowDiagnostics(hwnd, out var diag);
                check(
                    "Layered_WucDiagnostics",
                    gotDiag && diag.IsUsingWuc && diag.IsGpuLayeredActive && !diag.IsLegacyLayeredFallback && diag.HasNoRedirectionBitmap && !diag.HasOpaqueBackgroundVisual,
                    $"gotDiag={gotDiag}, IsUsingWuc={diag.IsUsingWuc}, IsGpuLayered={diag.IsGpuLayeredActive}, LegacyFallback={diag.IsLegacyLayeredFallback}, HasNoRedir={diag.HasNoRedirectionBitmap}, HasOpaqueBg={diag.HasOpaqueBackgroundVisual}");

                // Capture live desktop screenshot of GPU-flipped AllowsTransparency over gradient backdrop
                // AND compare pixel-for-pixel against SetWindowRgn(NULL) to verify zero visual clipping
                // on anti-aliased rounded corners & soft drop shadows!
                leftCard.Effect = new System.Windows.Media.Effects.DropShadowEffect
                {
                    BlurRadius = 28,
                    ShadowDepth = 10,
                    Opacity = 0.70,
                    Color = Colors.Black,
                };
                PumpFrames(4);
                Thread.Sleep(130);
                CompositionInterop.ApplyPendingLayeredRegion(hwnd);
                PumpFrames(3);
                Thread.Sleep(40);

                string withRgnPath = Path.Combine(screenshotsDir, "m6_layered_gpu_flipped.png");
                string noRgnPath = Path.Combine(screenshotsDir, "m6_layered_no_rgn.png");
                string rgnDiffPath = Path.Combine(screenshotsDir, "m6_layered_rgn_diff.png");
                var bmpWithRgn = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmpWithRgn != null)
                {
                    ImageCaptureAndCompare.SavePng(bmpWithRgn, withRgnPath);
                }

                // Temporarily remove HRGN and re-capture the exact same static frame
                SetWindowRgn(hwnd, IntPtr.Zero, true);
                PumpFrames(3);
                Thread.Sleep(40);
                var bmpNoRgn = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmpNoRgn != null)
                {
                    ImageCaptureAndCompare.SavePng(bmpNoRgn, noRgnPath);
                }

                if (File.Exists(withRgnPath) && File.Exists(noRgnPath))
                {
                    var rgnDiff = ImageCaptureAndCompare.ComparePngs("Layered_SetWindowRgn_VisualParity", noRgnPath, withRgnPath, rgnDiffPath);
                    check(
                        "Layered_SetWindowRgn_ZeroVisualArtifactStatic",
                        rgnDiff.MaxChannelDelta == 0 && rgnDiff.DifferingPixelPercent == 0.0,
                        $"SSIM={rgnDiff.Ssim:F6}, MaxDelta={rgnDiff.MaxChannelDelta}, DiffPx={rgnDiff.DifferingPixelPercent:F4}%");
                }

                // Restore tracked region by nudging layout slightly and letting region apply
                Canvas.SetLeft(leftCard, 41);
                PumpFrames(3);
                Thread.Sleep(130);
                CompositionInterop.ApplyPendingLayeredRegion(hwnd);
                // Now trigger a fresh region update at t=0 and jump movingBadge INSIDE the 100ms throttle window!
                Canvas.SetLeft(leftCard, 40);
                PumpFrames(3);
                CompositionInterop.ApplyPendingLayeredRegion(hwnd);
                Thread.Sleep(15);

                // Visual Test B: Mid-throttle animation clipping check!
                // Inside the 100ms throttle window right after SetWindowRgn applied for movingBadge at (380, 220),
                // jump movingBadge to (380, 40) and pump the UI Dispatcher briefly (~25ms, still well inside
                // the 100ms throttle window) so the render thread presents and DWM composites, then verify
                // DWM does NOT clip the moved badge against the stale HRGN!
                Canvas.SetTop(movingBadge, 40);
                PumpFrames(2);
                PumpDispatcherForMs(25);
                string midAnimPath = Path.Combine(screenshotsDir, "m6_layered_mid_throttle_anim.png");
                var bmpMidAnim = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmpMidAnim != null)
                {
                    ImageCaptureAndCompare.SavePng(bmpMidAnim, midAnimPath);
                    // Sample 4 body points inside moved badge (380..560, 40..160) clear of the centered
                    // white "Moving Badge" label to prove all 4 quadrants are unclipped by stale HRGN.
                    DpiScale dpiProbe = VisualTreeHelper.GetDpi(win);
                    (double x, double y)[] probes =
                    [
                        (410, 65),
                        (510, 65),
                        (410, 135),
                        (510, 135),
                    ];
                    bool allCrimson = true;
                    var sampleDesc = new List<string>(probes.Length);
                    byte[] bgra = new byte[4];
                    foreach (var (dipX, dipY) in probes)
                    {
                        int px = Math.Clamp((int)Math.Round(dipX * dpiProbe.DpiScaleX), 0, bmpMidAnim.PixelWidth - 1);
                        int py = Math.Clamp((int)Math.Round(dipY * dpiProbe.DpiScaleY), 0, bmpMidAnim.PixelHeight - 1);
                        bmpMidAnim.CopyPixels(new Int32Rect(px, py, 1, 1), bgra, 4, 0);
                        // 0.85-alpha crimson (#D9DC3C5C) over either teal gradient or dark window has R > 155 and R - G > 70.
                        bool isCrimson = bgra[2] > 155 && bgra[1] < 120 && (bgra[2] - bgra[1]) > 70;
                        allCrimson &= isCrimson;
                        sampleDesc.Add($"({px},{py})=RGB({bgra[2]},{bgra[1]},{bgra[0]})");
                    }
                    check(
                        "Layered_SetWindowRgn_NoMidThrottleVisualClipping",
                        allCrimson,
                        $"Mid-throttle badge 4-quadrant probes: {string.Join(", ", sampleDesc)} (allCrimson={allCrimson})");
                }

                // Return movingBadge to (380, 220) and let settle before region checks
                Canvas.SetTop(movingBadge, 220);
                PumpFrames(3);
                Thread.Sleep(150);
                CompositionInterop.ApplyPendingLayeredRegion(hwnd);
                PumpFrames(2);

                // Verify pixel-accurate GetWindowRgn hit-test vs click-through
                DpiScale dpi = VisualTreeHelper.GetDpi(win);
                int ScaleX(double dip) => (int)Math.Round(dip * dpi.DpiScaleX);
                int ScaleY(double dip) => (int)Math.Round(dip * dpi.DpiScaleY);

                IntPtr hRgn = CreateRectRgn(0, 0, 0, 0);
                try
                {
                    int rgnType = GetWindowRgn(hwnd, hRgn);
                    bool hitLeft = PtInRegion(hRgn, ScaleX(140), ScaleY(120));
                    bool hitRight = PtInRegion(hRgn, ScaleX(470), ScaleY(280));
                    bool missCorner = !PtInRegion(hRgn, ScaleX(8), ScaleY(8));
                    bool missGap = !PtInRegion(hRgn, ScaleX(300), ScaleY(200));

                    check(
                        "Layered_HitTestRegionAccuracy",
                        rgnType != 0 && hitLeft && hitRight && missCorner && missGap,
                        $"rgnType={rgnType}, hitLeft={hitLeft}, hitRight={hitRight}, missCorner={missCorner}, missGap={missGap}");
                }
                finally
                {
                    DeleteObject(hRgn);
                }

                // Static-alpha dedup check: change inner opaque color without changing alpha geometry
                CompositionInterop.TryGetLayeredRegionStatistics(hwnd, out var statsBeforeStatic);
                for (int i = 0; i < 12; i++)
                {
                    leftCard.Background = new SolidColorBrush(Color.FromArgb(230, (byte)(28 + i * 8), 45, 80));
                    PumpFrames(1);
                    Thread.Sleep(20);
                }
                CompositionInterop.TryGetLayeredRegionStatistics(hwnd, out var statsAfterStatic);
                uint staticRgnDelta = statsAfterStatic.SetWindowRgnCount - statsBeforeStatic.SetWindowRgnCount;
                uint staticSkipDelta = statsAfterStatic.SkippedUnchangedCount - statsBeforeStatic.SkippedUnchangedCount;
                check(
                    "Layered_UnchangedRegionSkipped",
                    staticRgnDelta == 0 && staticSkipDelta > 0,
                    $"SetWindowRgnDelta={staticRgnDelta}, SkippedUnchangedDelta={staticSkipDelta}");

                // <= 10 fps throttle check: rapidly animate movingBadge across ~650 ms
                CompositionInterop.TryGetLayeredRegionStatistics(hwnd, out var statsBeforeAnim);
                var animSw = Stopwatch.StartNew();
                int step = 0;
                while (animSw.ElapsedMilliseconds < 650)
                {
                    double x = 380.0 - (step % 30) * 6.0;
                    double y = 220.0 - (step % 20) * 4.0;
                    Canvas.SetLeft(movingBadge, x);
                    Canvas.SetTop(movingBadge, y);
                    PumpFrames(1);
                    step++;
                }
                // Move to a clear final resting position far from the starting position (top-right)
                Canvas.SetLeft(movingBadge, 420);
                Canvas.SetTop(movingBadge, 40);
                PumpFrames(2);
                animSw.Stop();

                CompositionInterop.TryGetLayeredRegionStatistics(hwnd, out var statsAfterAnim);
                uint animRgnDelta = statsAfterAnim.SetWindowRgnCount - statsBeforeAnim.SetWindowRgnCount;
                uint animThrottledDelta = statsAfterAnim.ThrottledFrameCount - statsBeforeAnim.ThrottledFrameCount;
                double maxAllowedUpdates = Math.Ceiling(animSw.Elapsed.TotalSeconds * 10.0) + 2.0;

                check(
                    "Layered_ThrottleCapAtMost10Fps",
                    statsAfterAnim.MinIntervalMs >= 100 && animThrottledDelta > 0 && animRgnDelta <= maxAllowedUpdates,
                    $"elapsed={animSw.ElapsedMilliseconds}ms, frames={step}, SetWindowRgnDelta={animRgnDelta} (maxAllowed={maxAllowedUpdates:F0}), ThrottledDelta={animThrottledDelta}, MinIntervalMs={statsAfterAnim.MinIntervalMs}");

                // Trailing settle timer check: stop animating and let the 100ms trailing timer fire & post to UI thread
                var settleSw = Stopwatch.StartNew();
                while (settleSw.ElapsedMilliseconds < 280)
                {
                    PumpFrames(1);
                    Thread.Sleep(25);
                }

                IntPtr hRgnSettled = CreateRectRgn(0, 0, 0, 0);
                try
                {
                    int rgnType = GetWindowRgn(hwnd, hRgnSettled);
                    bool hitFinalPos = PtInRegion(hRgnSettled, ScaleX(510), ScaleY(100));
                    bool missOldPos = !PtInRegion(hRgnSettled, ScaleX(470), ScaleY(310));
                    check(
                        "Layered_TrailingSettleFinalPosition",
                        rgnType != 0 && hitFinalPos && missOldPos,
                        $"rgnType={rgnType}, hitFinalTopRight={hitFinalPos}, missOldBottomRight={missOldPos}");
                }
                finally
                {
                    DeleteObject(hRgnSettled);
                }

                // Rapid open/animate/close deadlock-free stress test (6 cycles)
                bool stressOk = true;
                for (int c = 0; c < 6; c++)
                {
                    var swin = new Window
                    {
                        Width = 300, Height = 200, Left = 140 + c * 15, Top = 140 + c * 10,
                        WindowStyle = WindowStyle.None, AllowsTransparency = true,
                        Background = Brushes.Transparent, ShowInTaskbar = false,
                        Content = new Border
                        {
                            Width = 140, Height = 90, CornerRadius = new CornerRadius(16),
                            Background = Brushes.MediumSeaGreen,
                        }
                    };
                    swin.Show();
                    PumpFrames(3);
                    swin.Close();
                    PumpFrames(1);
                }
                check("Layered_RapidOpenCloseNoDeadlock", stressOk, "6 rapid open/present/close cycles completed without hang");
            }
            else
            {
                check(
                    "Layered_LegacyD3D9StylePreserved",
                    hasLayered && !hasNoRedir,
                    $"Legacy backend ExStyle=0x{exStyle:X8}, HasLayered={hasLayered}, HasNoRedir={hasNoRedir}");
            }

            win.Close();
            backdrop.Close();
            PumpFrames(2);
        }

        private static void RunStage2SandwichTest(
            bool expectD3D12,
            string screenshotsDir,
            Action<string, bool, string> check)
        {
            using var swapChainProducer = BenchCompositionSwapChain.Create(220, 180);
            swapChainProducer.RenderAndPresent(frameIndex: 3);

            using var customWucVisual = expectD3D12
                ? BenchCustomWucVisual.TryCreate(Color.FromRgb(235, 110, 62))
                : null;

            var swapHost = new SwapChainSurfaceHost
            {
                Width = 220,
                Height = 180,
                SwapChainPointer = swapChainProducer.SwapChainPointer,
                FallbackColor = Color.FromRgb(20, 75, 130),
            };

            var solidWucHost = new CompositionVisualHost
            {
                Width = 220,
                Height = 180,
            };
            solidWucHost.SetSolidColorVisual(Color.FromRgb(42, 175, 118), cornerRadius: 24.0, animatePulse: false);

            var customWucHost = new CompositionVisualHost
            {
                Width = 220,
                Height = 180,
                FallbackColor = Color.FromRgb(235, 110, 62),
            };
            if (customWucVisual != null)
            {
                customWucHost.SetVisual(customWucVisual.VisualPointer);
            }

            var overlayRibbon = new Border
            {
                Height = 76,
                Margin = new Thickness(40, 0, 40, 0),
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(38),
                Background = new SolidColorBrush(Color.FromArgb(205, 16, 22, 38)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(245, 255, 220, 90)),
                BorderThickness = new Thickness(2.5),
                Child = new TextBlock
                {
                    Text = "WPF TRANSLUCENT OVERLAY — SANDWICHED ABOVE ALL 3 WUC LAYERS (ZERO AIRSPACE)",
                    Foreground = Brushes.White,
                    FontSize = 14,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };

            var root = new Grid
            {
                Width = 800,
                Height = 420,
                Background = new LinearGradientBrush(Color.FromRgb(22, 28, 44), Color.FromRgb(42, 56, 86), 90),
            };

            // Layer 1 (Backdrop): WPF background title
            root.Children.Add(new TextBlock
            {
                Text = "Stage 2 WUC Sandwich: WPF Backdrop  <  Promoted WUC Hosts  <  Lazy WPF Overlay",
                Foreground = new SolidColorBrush(Color.FromRgb(205, 225, 255)),
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(24, 18, 24, 0),
                VerticalAlignment = VerticalAlignment.Top,
            });

            // Layer 2 (Middle): 3 promoted WUC host controls
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 28, 0, 0),
            };
            swapHost.Margin = new Thickness(12);
            solidWucHost.Margin = new Thickness(12);
            customWucHost.Margin = new Thickness(12);
            row.Children.Add(swapHost);
            row.Children.Add(solidWucHost);
            row.Children.Add(customWucHost);
            root.Children.Add(row);

            // Layer 3 (Overlay): WPF translucent ribbon rendered AFTER promoted hosts
            root.Children.Add(overlayRibbon);

            var win = new Window
            {
                Title = "WPF M6 Stage 2 WUC Sandwich Test",
                Width = 800,
                Height = 420,
                Left = 100,
                Top = 100,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                Background = Brushes.Black,
                ShowInTaskbar = false,
                Topmost = true,
                Content = root,
            };

            win.Show();
            PumpFrames(8);
            Thread.Sleep(60);
            PumpFrames(2);

            IntPtr hwnd = new WindowInteropHelper(win).Handle;

            if (expectD3D12)
            {
                check(
                    "Stage2_CustomCompositorVisualCreated",
                    customWucVisual != null && customWucVisual.VisualPointer != IntPtr.Zero,
                    $"Custom IVisual via CompositionInterop.GetCompositorPointer() created={customWucVisual != null}");

                bool gotDiag = CompositionInterop.TryGetWindowDiagnostics(hwnd, out var diag);
                check(
                    "Stage2_SandwichPromotionAndOverlayActive",
                    gotDiag && diag.IsUsingWuc && diag.PromotedLayerCount >= 3 && diag.IsOverlayAllocated && diag.IsOverlayVisible && diag.SandwichSplitCount >= 1,
                    $"gotDiag={gotDiag}, IsUsingWuc={diag.IsUsingWuc}, PromotedLayers={diag.PromotedLayerCount}, OverlayAlloc={diag.IsOverlayAllocated}, OverlayVisible={diag.IsOverlayVisible}, Splits={diag.SandwichSplitCount}");

                var bmp = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmp != null)
                {
                    ImageCaptureAndCompare.SavePng(bmp, Path.Combine(screenshotsDir, "m6_wuc_stage2_sandwich.png"));
                }

                // Dynamic overlay toggle: collapse overlay and verify overlay hides automatically
                overlayRibbon.Visibility = Visibility.Collapsed;
                PumpFrames(6);
                CompositionInterop.TryGetWindowDiagnostics(hwnd, out var diagNoOverlay);
                check(
                    "Stage2_OverlayAutoHidesWhenEmpty",
                    !diagNoOverlay.IsOverlayVisible && diagNoOverlay.PromotedLayerCount >= 3,
                    $"OverlayVisible={diagNoOverlay.IsOverlayVisible} (expected false), PromotedLayers={diagNoOverlay.PromotedLayerCount}");

                // Re-show overlay and verify it turns back on
                overlayRibbon.Visibility = Visibility.Visible;
                PumpFrames(6);
                CompositionInterop.TryGetWindowDiagnostics(hwnd, out var diagOverlayBack);
                check(
                    "Stage2_OverlayRestoresWhenVisible",
                    diagOverlayBack.IsOverlayVisible && diagOverlayBack.SandwichSplitCount > diagNoOverlay.SandwichSplitCount,
                    $"OverlayVisible={diagOverlayBack.IsOverlayVisible}, Splits={diagOverlayBack.SandwichSplitCount}");
            }
            else
            {
                check("Stage2_FallbackRendersWithoutCrash", true, "SwapChainSurfaceHost + CompositionVisualHost rendered fallback cleanly on legacy backend");
            }

            win.Close();
            swapHost.Dispose();
            solidWucHost.Dispose();
            customWucHost.Dispose();
            PumpFrames(2);

            // Also verify SwapChainSurfaceHost inside a GPU-flipped AllowsTransparency window includes its bounds in SetWindowRgn
            if (expectD3D12)
            {
                using var sc2 = BenchCompositionSwapChain.Create(240, 160);
                sc2.RenderAndPresent(frameIndex: 7);
                using var host2 = new SwapChainSurfaceHost
                {
                    Width = 240,
                    Height = 160,
                    SwapChainPointer = sc2.SwapChainPointer,
                };
                var c = new Canvas { Width = 500, Height = 320, Background = Brushes.Transparent };
                Canvas.SetLeft(host2, 130);
                Canvas.SetTop(host2, 80);
                c.Children.Add(host2);

                var lwin = new Window
                {
                    Width = 500, Height = 320, Left = 120, Top = 120,
                    WindowStyle = WindowStyle.None, AllowsTransparency = true,
                    Background = Brushes.Transparent, ShowInTaskbar = false, Topmost = true,
                    Content = c,
                };
                lwin.Show();
                PumpFrames(8);
                Thread.Sleep(120);
                IntPtr lhwnd = new WindowInteropHelper(lwin).Handle;
                CompositionInterop.ApplyPendingLayeredRegion(lhwnd);
                PumpFrames(2);

                DpiScale dpi = VisualTreeHelper.GetDpi(lwin);
                IntPtr hRgn = CreateRectRgn(0, 0, 0, 0);
                try
                {
                    int rgnType = GetWindowRgn(lhwnd, hRgn);
                    bool hitPromoted = PtInRegion(hRgn, (int)Math.Round(250 * dpi.DpiScaleX), (int)Math.Round(160 * dpi.DpiScaleY));
                    bool missOutside = !PtInRegion(hRgn, (int)Math.Round(20 * dpi.DpiScaleX), (int)Math.Round(20 * dpi.DpiScaleY));
                    check(
                        "Stage2_PromotedLayerInLayeredHitTestRegion",
                        rgnType != 0 && hitPromoted && missOutside,
                        $"rgnType={rgnType}, hitPromoted={hitPromoted}, missOutside={missOutside}");
                }
                finally
                {
                    DeleteObject(hRgn);
                }

                lwin.Close();
                PumpFrames(2);
            }
        }

        private static void RunProcessRenderModeWarpFallbackTest(
            string backend,
            Action<string, bool, string> check)
        {
            RenderMode savedMode = RenderOptions.ProcessRenderMode;
            bool forceWarpEnv = backend.Contains("warp", StringComparison.OrdinalIgnoreCase);

            try
            {
                RenderOptions.ProcessRenderMode = RenderMode.Default;

                // Create a live window with a BitmapCache + an existing RenderTargetBitmap before toggling.
                var rect = new System.Windows.Shapes.Rectangle
                {
                    Width = 120,
                    Height = 80,
                    Fill = new SolidColorBrush(Color.FromRgb(40, 180, 99)),
                    CacheMode = new BitmapCache(),
                };
                var rtbVisual = new Border
                {
                    Width = 64,
                    Height = 64,
                    Background = new SolidColorBrush(Color.FromRgb(220, 70, 50)),
                };
                rtbVisual.Measure(new Size(64, 64));
                rtbVisual.Arrange(new Rect(0, 0, 64, 64));
                var preToggleRtb = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
                preToggleRtb.Render(rtbVisual);

                var panel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                panel.Children.Add(rect);
                panel.Children.Add(new Image { Source = preToggleRtb, Width = 64, Height = 64, Margin = new Thickness(12, 0, 0, 0) });

                var win = new Window
                {
                    Width = 360,
                    Height = 220,
                    Left = 100,
                    Top = 100,
                    WindowStyle = WindowStyle.None,
                    Background = new SolidColorBrush(Color.FromRgb(24, 34, 52)),
                    ShowInTaskbar = false,
                    Topmost = true,
                    Content = panel,
                };
                win.Show();
                PumpFrames(6);

                long initialLuid;
                bool initialIsWarp;
                using (var gsiInitial = new GraphicsSurfaceImage())
                {
                    initialLuid = gsiInitial.AdapterLuid;
                    initialIsWarp = gsiInitial.IsSoftwareAdapter;
                }

                check(
                    "ProcessRenderMode_InitialAdapter",
                    initialLuid != 0 && (forceWarpEnv ? initialIsWarp : !initialIsWarp),
                    $"backend={backend}, initialLuid=0x{initialLuid:X}, isSoftwareAdapter={initialIsWarp}");

                // Switch ProcessRenderMode to SoftwareOnly at runtime -> must switch to D3D12 WARP.
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
                rect.Fill = new SolidColorBrush(Color.FromRgb(255, 165, 0));
                PumpFrames(8);

                long swLuid;
                bool swIsWarp;
                using (var gsiSw = new GraphicsSurfaceImage())
                {
                    swLuid = gsiSw.AdapterLuid;
                    swIsWarp = gsiSw.IsSoftwareAdapter;
                }

                check(
                    "ProcessRenderMode_SoftwareOnlyUsesD3D12Warp",
                    swLuid != 0 && swIsWarp && (forceWarpEnv || swLuid != initialLuid),
                    $"initialLuid=0x{initialLuid:X}, swLuid=0x{swLuid:X}, swIsSoftwareAdapter={swIsWarp}");

                // Verify both pre-toggle RTB readback (from previous HW generation) and new RTB creation on WARP12.
                byte[] prePixels = new byte[64 * 64 * 4];
                preToggleRtb.CopyPixels(prePixels, 64 * 4, 0);
                int preIdx = (32 * 64 + 32) * 4;
                bool preRtbValid = prePixels[preIdx + 2] > 200 && prePixels[preIdx + 1] < 90 && prePixels[preIdx + 0] < 70 && prePixels[preIdx + 3] == 255;

                var warpVisual = new Border
                {
                    Width = 64,
                    Height = 64,
                    Background = new SolidColorBrush(Color.FromRgb(45, 125, 235)),
                };
                warpVisual.Measure(new Size(64, 64));
                warpVisual.Arrange(new Rect(0, 0, 64, 64));
                var warpRtb = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
                warpRtb.Render(warpVisual);
                byte[] warpPixels = new byte[64 * 64 * 4];
                warpRtb.CopyPixels(warpPixels, 64 * 4, 0);
                bool warpRtbValid = warpPixels[preIdx + 0] > 210 && warpPixels[preIdx + 1] > 100 && warpPixels[preIdx + 2] < 70 && warpPixels[preIdx + 3] == 255;

                check(
                    "ProcessRenderMode_WarpRenderTargetBitmap",
                    preRtbValid && warpRtbValid,
                    $"preRtbCenterBGRA=({prePixels[preIdx]},{prePixels[preIdx + 1]},{prePixels[preIdx + 2]},{prePixels[preIdx + 3]}), warpRtbCenterBGRA=({warpPixels[preIdx]},{warpPixels[preIdx + 1]},{warpPixels[preIdx + 2]},{warpPixels[preIdx + 3]})");

                // Switch ProcessRenderMode back to Default -> must restore HW D3D12 (unless env forced WARP).
                RenderOptions.ProcessRenderMode = RenderMode.Default;
                rect.Fill = new SolidColorBrush(Color.FromRgb(80, 200, 120));
                PumpFrames(8);

                long restoredLuid;
                bool restoredIsWarp;
                using (var gsiRestored = new GraphicsSurfaceImage())
                {
                    restoredLuid = gsiRestored.AdapterLuid;
                    restoredIsWarp = gsiRestored.IsSoftwareAdapter;
                }

                check(
                    "ProcessRenderMode_RestoreDefaultRestoresAdapter",
                    restoredLuid != 0 && restoredIsWarp == initialIsWarp && restoredLuid == initialLuid,
                    $"restoredLuid=0x{restoredLuid:X}, restoredIsSoftwareAdapter={restoredIsWarp} (expected luid=0x{initialLuid:X}, isSoftware={initialIsWarp})");

                win.Close();
                PumpFrames(2);
            }
            finally
            {
                RenderOptions.ProcessRenderMode = savedMode;
            }
        }

        private static void PumpFrames(int count)
        {
            int remaining = count;
            var frame = new DispatcherFrame();
            void OnRender(object? s, EventArgs e)
            {
                if (--remaining <= 0)
                {
                    CompositionTarget.Rendering -= OnRender;
                    frame.Continue = false;
                }
            }
            CompositionTarget.Rendering += OnRender;
            Dispatcher.PushFrame(frame);
        }

        private static void PumpDispatcherForMs(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(DispatcherPriority.Normal)
            {
                Interval = TimeSpan.FromMilliseconds(milliseconds),
            };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }
}
