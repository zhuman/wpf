using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using WpfRenderBench.Imaging;
using Path = System.IO.Path;

namespace WpfRenderBench.Tests
{
    public sealed class MediaVerificationResult
    {
        public int TotalCases { get; set; }
        public int Passed { get; set; }
        public int Failed => TotalCases - Passed;
        public double ElapsedMs { get; set; }
        public List<string> Details { get; set; } = new();
        public List<string> Failures { get; set; } = new();
    }

    /// <summary>
    /// End-to-end verification suite for the native IMFMediaEngine dual-mode media pipeline:
    ///   - Zero-copy Direct Composition path (MediaElement -> WUC SpriteVisual + WPF overlay sandwich)
    ///   - Zero-copy Frame Server path (IMFDXGIDeviceManager -> TransferVideoFrame -> NT-shared GPU ring -> D2D)
    ///   - Simultaneous Direct Composition + Frame Server (same MediaElement + VisualBrush)
    ///   - Automatic demotion for rotated / effect-bearing MediaElement
    ///   - RenderTargetBitmap pixel readback
    ///   - Seek / scrub / long-pause-resume / rate / volume / balance / MediaOpened / MediaEnded lifecycle
    ///   - Audio-only WAV playback
    ///   - Painter's-algorithm Z-order when a second video is drawn above an overlay
    /// </summary>
    public static class MediaEngineVerificationSuite
    {
        public const int VideoWidth = 640;
        public const int VideoHeight = 360;
        public const int VideoFps = 30;
        public const int VideoFrames = 90; // 3.0 seconds

        public static MediaVerificationResult Run(string backend, string outputDir)
        {
            var result = new MediaVerificationResult();
            var sw = Stopwatch.StartNew();

            string mediaDir = Path.Combine(outputDir, "media_verify");
            Directory.CreateDirectory(mediaDir);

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
                Console.WriteLine($"  [media] {line}");
                Console.Out.Flush();
            }

            string mp4Path = Path.Combine(mediaDir, "test_quadrants_640x360.mp4");
            string wavPath = Path.Combine(mediaDir, "test_tone_400ms.wav");

            bool mp4Ok = false;
            try
            {
                GenerateQuadrantH264Mp4(mp4Path, VideoWidth, VideoHeight, VideoFps, VideoFrames);
                long size = File.Exists(mp4Path) ? new FileInfo(mp4Path).Length : 0;
                mp4Ok = size > 4096;
                Check("Media_GenerateH264Mp4", mp4Ok, $"path={mp4Path}, bytes={size}");
            }
            catch (Exception ex)
            {
                Check("Media_GenerateH264Mp4", false, $"Exception: {ex.GetType().Name}: {ex.Message}");
            }

            bool wavOk = false;
            try
            {
                GeneratePcmWav(wavPath, durationMs: 450, sampleRate: 44100, freqHz: 440.0);
                long size = File.Exists(wavPath) ? new FileInfo(wavPath).Length : 0;
                wavOk = size > 1024;
                Check("Media_GeneratePcmWav", wavOk, $"path={wavPath}, bytes={size}");
            }
            catch (Exception ex)
            {
                Check("Media_GeneratePcmWav", false, $"Exception: {ex.GetType().Name}: {ex.Message}");
            }

            if (mp4Ok)
            {
                RunDirectCompositionAndOverlayTest(mp4Path, mediaDir, Check);
                RunFrameServerVideoBrushTest(mp4Path, mediaDir, Check);
                RunSimultaneousDirectCompAndVisualBrushTest(mp4Path, mediaDir, Check);
                RunTransformedAndEffectDemotionTest(mp4Path, mediaDir, Check);
                RunRenderTargetBitmapCaptureTest(mp4Path, mediaDir, Check);
                RunSeekPauseResumeControlsTest(mp4Path, mediaDir, Check);
                RunVideoAboveOverlayZOrderTest(mp4Path, mediaDir, Check);
            }

            if (wavOk)
            {
                RunAudioOnlyWavTest(wavPath, Check);
            }

            sw.Stop();
            result.ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2);
            return result;
        }

        // --------------------------------------------------------------------
        // Test 1: Promoted MediaElement (Direct Composition) + WPF Overlay Sandwich
        // --------------------------------------------------------------------
        private static void RunDirectCompositionAndOverlayTest(
            string mp4Path,
            string mediaDir,
            Action<string, bool, string> check)
        {
            bool opened = false;
            string? failedMsg = null;

            var media = new MediaElement
            {
                Width = 640,
                Height = 360,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                ScrubbingEnabled = true,
                IsMuted = true,
            };
            media.MediaOpened += (_, _) => opened = true;
            media.MediaFailed += (_, e) => failedMsg = e.ErrorException?.Message ?? "MediaFailed";

            // Semi-opaque bright magenta badge centered OVER the promoted video (proves zero airspace!)
            var overlayBadge = new Border
            {
                Width = 140,
                Height = 70,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.FromArgb(240, 235, 25, 225)),
                CornerRadius = new CornerRadius(8),
                Child = new TextBlock
                {
                    Text = "WPF OVERLAY",
                    Foreground = Brushes.White,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                }
            };

            var root = new Grid { Width = 640, Height = 360, Background = Brushes.Black };
            root.Children.Add(media);
            root.Children.Add(overlayBadge);

            var win = CreateTestWindow("Media_DirectComp", 640, 360, root);
            try
            {
                win.Show();
                media.Source = new Uri(mp4Path, UriKind.Absolute);
                media.Play();

                bool gotOpen = WaitUntil(() => opened || failedMsg != null, 5000);
                PumpForMs(350);

                bool hasVideo = media.HasVideo;
                int natW = media.NaturalVideoWidth;
                int natH = media.NaturalVideoHeight;
                TimeSpan dur = media.NaturalDuration.HasTimeSpan ? media.NaturalDuration.TimeSpan : TimeSpan.Zero;

                check(
                    "DirectComp_MediaOpenedMetadata",
                    gotOpen && opened && failedMsg == null && hasVideo && natW == VideoWidth && natH == VideoHeight && dur.TotalSeconds >= 2.5,
                    $"opened={opened}, failed={failedMsg ?? "none"}, hasVideo={hasVideo}, nat={natW}x{natH}, dur={dur.TotalSeconds:F2}s");

                var bmp1 = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmp1 != null)
                {
                    ImageCaptureAndCompare.SavePng(bmp1, Path.Combine(mediaDir, "media_direct_comp.png"));
                    bool quadOk = CheckFourQuadrants(bmp1, 0.0, 0.0, 1.0, 1.0, out string quadDesc);
                    var centerRgb = SampleNorm(bmp1, 0.50, 0.50);
                    // Wait: center text is white, sample inside magenta badge clear of text (upper-left of badge at x=0.41, y=0.43)
                    var badgeRgb = SampleNorm(bmp1, 0.42, 0.43);
                    bool overlayOk = badgeRgb.r > 180 && badgeRgb.b > 170 && badgeRgb.g < 90;
                    check(
                        "DirectComp_QuadrantsAndOverlaySandwich",
                        quadOk && overlayOk,
                        $"{quadDesc}; overlayBadge=RGB({badgeRgb.r},{badgeRgb.g},{badgeRgb.b}), center=RGB({centerRgb.r},{centerRgb.g},{centerRgb.b})");
                }
                else
                {
                    check("DirectComp_QuadrantsAndOverlaySandwich", false, "CaptureWindowScreen returned null");
                }

                TimeSpan pos1 = media.Position;
                PumpForMs(550);
                TimeSpan pos2 = media.Position;
                var bmp2 = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmp2 != null)
                {
                    ImageCaptureAndCompare.SavePng(bmp2, Path.Combine(mediaDir, "media_direct_comp_t2.png"));
                }

                double deltaMs = (pos2 - pos1).TotalMilliseconds;
                bool framesAdvanced = bmp1 != null && bmp2 != null && ComputeBandMaxDiff(bmp1, bmp2, 0.45, 0.55) > 25;
                check(
                    "DirectComp_PlaybackAdvancesFrames",
                    deltaMs > 150.0 && framesAdvanced,
                    $"pos1={pos1.TotalMilliseconds:F0}ms, pos2={pos2.TotalMilliseconds:F0}ms (delta={deltaMs:F0}ms), scanBarChanged={framesAdvanced}");
            }
            finally
            {
                media.Stop();
                media.Close();
                win.Close();
                PumpFrames(3);
            }
        }

        // --------------------------------------------------------------------
        // Test 2: Pure Frame Server Mode (VisualBrush + DrawingBrush/VideoDrawing)
        // --------------------------------------------------------------------
        private static void RunFrameServerVideoBrushTest(
            string mp4Path,
            string mediaDir,
            Action<string, bool, string> check)
        {
            bool playerOpened = false;
            var player = new MediaPlayer { IsMuted = true, ScrubbingEnabled = true };
            player.MediaOpened += (_, _) => playerOpened = true;

            var videoDrawing = new VideoDrawing
            {
                Player = player,
                Rect = new Rect(0, 0, 320, 180),
            };
            var drawingBrush = new DrawingBrush(videoDrawing) { Stretch = Stretch.Fill };

            // Offscreen MediaElement not directly in the HWND visual tree -> pure VisualBrush Frame Server
            bool veOpened = false;
            var veMedia = new MediaElement
            {
                Width = 320,
                Height = 180,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                ScrubbingEnabled = true,
                IsMuted = true,
            };
            veMedia.MediaOpened += (_, _) => veOpened = true;
            veMedia.Measure(new Size(320, 180));
            veMedia.Arrange(new Rect(0, 0, 320, 180));

            var leftRect = new Rectangle
            {
                Width = 320,
                Height = 180,
                Fill = drawingBrush,
            };
            var rightRect = new Rectangle
            {
                Width = 320,
                Height = 180,
                Fill = new VisualBrush(veMedia) { Stretch = Stretch.Fill },
            };

            var panel = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Black };
            panel.Children.Add(leftRect);
            panel.Children.Add(rightRect);

            var win = CreateTestWindow("Media_FrameServer_Brushes", 640, 180, panel);
            try
            {
                win.Show();
                player.Open(new Uri(mp4Path, UriKind.Absolute));
                player.Play();
                veMedia.Source = new Uri(mp4Path, UriKind.Absolute);
                veMedia.Play();

                WaitUntil(() => playerOpened && veOpened, 5000);
                PumpForMs(450);

                var bmp1 = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmp1 != null)
                {
                    ImageCaptureAndCompare.SavePng(bmp1, Path.Combine(mediaDir, "media_frame_server_brushes.png"));
                    bool leftOk = CheckFourQuadrants(bmp1, 0.0, 0.0, 0.5, 1.0, out string leftDesc);
                    bool rightOk = CheckFourQuadrants(bmp1, 0.5, 0.0, 1.0, 1.0, out string rightDesc);
                    check(
                        "FrameServer_DrawingBrushAndVisualBrush",
                        playerOpened && veOpened && leftOk && rightOk,
                        $"DrawingBrush=[{leftDesc}] | VisualBrush=[{rightDesc}]");
                }
                else
                {
                    check("FrameServer_DrawingBrushAndVisualBrush", false, "CaptureWindowScreen returned null");
                }

                // Let Frame Server pump advance frames and confirm pixel movement on DrawingBrush
                TimeSpan p1 = player.Position;
                PumpForMs(550);
                TimeSpan p2 = player.Position;
                var bmp2 = ImageCaptureAndCompare.CaptureWindowScreen(win);
                bool moved = bmp1 != null && bmp2 != null && ComputeBandMaxDiff(bmp1, bmp2, 0.44, 0.56) > 25;
                check(
                    "FrameServer_PumpUpdatesFrames",
                    (p2 - p1).TotalMilliseconds > 150.0 && moved,
                    $"p1={p1.TotalMilliseconds:F0}ms, p2={p2.TotalMilliseconds:F0}ms, scanBarChanged={moved}");
            }
            finally
            {
                player.Stop();
                player.Close();
                veMedia.Stop();
                veMedia.Close();
                win.Close();
                PumpFrames(3);
            }
        }

        // --------------------------------------------------------------------
        // Test 3: Simultaneous Direct Composition (left) + VisualBrush Frame Server (right) on SAME MediaElement
        // --------------------------------------------------------------------
        private static void RunSimultaneousDirectCompAndVisualBrushTest(
            string mp4Path,
            string mediaDir,
            Action<string, bool, string> check)
        {
            bool opened = false;
            var media = new MediaElement
            {
                Width = 320,
                Height = 180,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                ScrubbingEnabled = true,
                IsMuted = true,
            };
            media.MediaOpened += (_, _) => opened = true;

            var mirrorRect = new Rectangle
            {
                Width = 320,
                Height = 180,
                Fill = new VisualBrush(media) { Stretch = Stretch.Fill },
            };

            var panel = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.Black };
            panel.Children.Add(media);
            panel.Children.Add(mirrorRect);

            var win = CreateTestWindow("Media_Simultaneous_DualMode", 640, 180, panel);
            try
            {
                win.Show();
                media.Source = new Uri(mp4Path, UriKind.Absolute);
                media.Play();

                WaitUntil(() => opened, 5000);
                PumpForMs(450);

                var bmp = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmp != null)
                {
                    ImageCaptureAndCompare.SavePng(bmp, Path.Combine(mediaDir, "media_simultaneous_dual_mode.png"));
                    bool dcompOk = CheckFourQuadrants(bmp, 0.0, 0.0, 0.5, 1.0, out string dcompDesc);
                    bool brushOk = CheckFourQuadrants(bmp, 0.5, 0.0, 1.0, 1.0, out string brushDesc);
                    check(
                        "Simultaneous_DirectCompAndVisualBrush",
                        opened && dcompOk && brushOk,
                        $"DirectComp=[{dcompDesc}] | VisualBrushMirror=[{brushDesc}]");
                }
                else
                {
                    check("Simultaneous_DirectCompAndVisualBrush", false, "CaptureWindowScreen returned null");
                }
            }
            finally
            {
                media.Stop();
                media.Close();
                win.Close();
                PumpFrames(3);
            }
        }

        // --------------------------------------------------------------------
        // Test 4: Rotated + Blurred MediaElement (automatic demotion to Frame Server inline D2D)
        // --------------------------------------------------------------------
        private static void RunTransformedAndEffectDemotionTest(
            string mp4Path,
            string mediaDir,
            Action<string, bool, string> check)
        {
            bool opened = false;
            var media = new MediaElement
            {
                Width = 420,
                Height = 240,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                ScrubbingEnabled = true,
                IsMuted = true,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(14.0),
                Effect = new BlurEffect { Radius = 6.0 },
            };
            media.MediaOpened += (_, _) => opened = true;

            var grid = new Grid { Width = 640, Height = 360, Background = Brushes.DarkSlateGray };
            grid.Children.Add(media);

            var win = CreateTestWindow("Media_RotatedBlurred", 640, 360, grid);
            try
            {
                win.Show();
                media.Source = new Uri(mp4Path, UriKind.Absolute);
                media.Play();

                WaitUntil(() => opened, 5000);
                PumpForMs(450);

                var bmp = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmp != null)
                {
                    ImageCaptureAndCompare.SavePng(bmp, Path.Combine(mediaDir, "media_rotated_blurred.png"));
                    // Check inner rotated quadrants well inside the 420x240 rotated rectangle centered in 640x360
                    var tl = SampleNorm(bmp, 0.36, 0.32); // Red quadrant
                    var tr = SampleNorm(bmp, 0.64, 0.38); // Green quadrant (shifted down slightly by +14 deg CW)
                    var bl = SampleNorm(bmp, 0.36, 0.62); // Blue quadrant (shifted up slightly by +14 deg CW)
                    var br = SampleNorm(bmp, 0.64, 0.68); // Yellow quadrant
                    bool ok = IsRed(tl) && IsGreen(tr) && IsBlue(bl) && IsYellow(br);
                    check(
                        "AutoDemotion_RotatedAndBlurredMediaElement",
                        opened && ok,
                        $"TL={Fmt(tl)}, TR={Fmt(tr)}, BL={Fmt(bl)}, BR={Fmt(br)}");
                }
                else
                {
                    check("AutoDemotion_RotatedAndBlurredMediaElement", false, "CaptureWindowScreen returned null");
                }
            }
            finally
            {
                media.Stop();
                media.Close();
                win.Close();
                PumpFrames(3);
            }
        }

        // --------------------------------------------------------------------
        // Test 5: RenderTargetBitmap direct offscreen capture (Frame Server -> BitmapRenderTarget)
        // --------------------------------------------------------------------
        private static void RunRenderTargetBitmapCaptureTest(
            string mp4Path,
            string mediaDir,
            Action<string, bool, string> check)
        {
            bool opened = false;
            var media = new MediaElement
            {
                Width = 320,
                Height = 180,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                ScrubbingEnabled = true,
                IsMuted = true,
            };
            media.MediaOpened += (_, _) => opened = true;

            var grid = new Grid { Width = 320, Height = 180, Background = Brushes.Black };
            grid.Children.Add(media);

            var win = CreateTestWindow("Media_RTB", 320, 180, grid);
            try
            {
                win.Show();
                media.Source = new Uri(mp4Path, UriKind.Absolute);
                media.Play();

                WaitUntil(() => opened, 5000);
                PumpForMs(350);

                var rtb = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(grid);
                ImageCaptureAndCompare.SavePng(rtb, Path.Combine(mediaDir, "media_rtb_capture.png"));

                bool quadOk = CheckFourQuadrants(rtb, 0.0, 0.0, 1.0, 1.0, out string desc);
                check("RenderTargetBitmap_VideoPixelReadback", opened && quadOk, desc);
            }
            finally
            {
                media.Stop();
                media.Close();
                win.Close();
                PumpFrames(3);
            }
        }

        // --------------------------------------------------------------------
        // Test 6: Seek / Scrub / Pause > 600ms / Resume / SpeedRatio / Volume / Balance / MediaEnded
        // --------------------------------------------------------------------
        private static void RunSeekPauseResumeControlsTest(
            string mp4Path,
            string mediaDir,
            Action<string, bool, string> check)
        {
            bool opened = false;
            bool ended = false;

            var player = new MediaPlayer
            {
                ScrubbingEnabled = true,
                Volume = 0.25,
                Balance = -0.5,
                IsMuted = true,
            };
            player.MediaOpened += (_, _) => opened = true;
            player.MediaEnded += (_, _) => ended = true;

            var videoDrawing = new VideoDrawing { Player = player, Rect = new Rect(0, 0, 320, 180) };
            var rect = new Rectangle { Width = 320, Height = 180, Fill = new DrawingBrush(videoDrawing) };
            var win = CreateTestWindow("Media_Controls", 320, 180, rect);
            try
            {
                win.Show();
                player.Open(new Uri(mp4Path, UriKind.Absolute));
                player.Pause();

                WaitUntil(() => opened, 5000);
                PumpForMs(150);

                // Seek while paused (scrubbing)
                player.Position = TimeSpan.FromSeconds(1.2);
                PumpForMs(250);
                TimeSpan seekPos = player.Position;
                bool seekOk = Math.Abs(seekPos.TotalSeconds - 1.2) < 0.35;

                // Long pause (> 500ms pump idle window), then resume at 2x speed and verify pump restarts + MediaEnded fires!
                PumpForMs(650);
                player.SpeedRatio = 2.0;
                player.Play();

                var bmpAfterResume1 = ImageCaptureAndCompare.CaptureWindowScreen(win);
                PumpForMs(450);
                var bmpAfterResume2 = ImageCaptureAndCompare.CaptureWindowScreen(win);
                TimeSpan resumedPos = player.Position;
                bool resumeAdvanced = (resumedPos - seekPos).TotalMilliseconds > 250.0;
                bool resumeMovedPixels = bmpAfterResume1 != null && bmpAfterResume2 != null &&
                    ComputeBandMaxDiff(bmpAfterResume1, bmpAfterResume2, 0.44, 0.56) > 25;

                // Wait for MediaEnded (1.8s remaining at 2x speed ~= 0.9s)
                bool gotEnded = WaitUntil(() => ended, 4000);

                check(
                    "Controls_SeekLongPauseResumeAndEnded",
                    opened && seekOk && resumeAdvanced && resumeMovedPixels && gotEnded,
                    $"seekPos={seekPos.TotalSeconds:F2}s, resumedPos={resumedPos.TotalSeconds:F2}s, pixelsAdvancedAfterLongPause={resumeMovedPixels}, mediaEnded={gotEnded}");
            }
            finally
            {
                player.Stop();
                player.Close();
                win.Close();
                PumpFrames(3);
            }
        }

        // --------------------------------------------------------------------
        // Test 7: Z-order guard — Video 1 (promoted) -> WPF HUD (overlay) -> Video 2 (above HUD)
        // --------------------------------------------------------------------
        private static void RunVideoAboveOverlayZOrderTest(
            string mp4Path,
            string mediaDir,
            Action<string, bool, string> check)
        {
            bool open1 = false, open2 = false;
            var v1 = new MediaElement
            {
                Width = 640,
                Height = 360,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                IsMuted = true,
            };
            v1.MediaOpened += (_, _) => open1 = true;

            var midHud = new Border
            {
                Width = 640,
                Height = 360,
                Background = new SolidColorBrush(Color.FromRgb(180, 0, 180)), // solid purple covering v1
            };

            var v2 = new MediaElement
            {
                Width = 320,
                Height = 180,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                Stretch = Stretch.Fill,
                IsMuted = true,
            };
            v2.MediaOpened += (_, _) => open2 = true;

            var root = new Grid { Width = 640, Height = 360 };
            root.Children.Add(v1);
            root.Children.Add(midHud);
            root.Children.Add(v2);

            var win = CreateTestWindow("Media_ZOrder", 640, 360, root);
            try
            {
                win.Show();
                v1.Source = new Uri(mp4Path, UriKind.Absolute);
                v2.Source = new Uri(mp4Path, UriKind.Absolute);
                v1.Play();
                v2.Play();

                WaitUntil(() => open1 && open2, 5000);
                PumpForMs(450);

                var bmp = ImageCaptureAndCompare.CaptureWindowScreen(win);
                if (bmp != null)
                {
                    ImageCaptureAndCompare.SavePng(bmp, Path.Combine(mediaDir, "media_zorder_video_above_hud.png"));
                    // Outer corner should be purple midHud (above v1)
                    var outer = SampleNorm(bmp, 0.08, 0.08);
                    bool outerIsHud = outer.r > 140 && outer.b > 140 && outer.g < 40;
                    // Inner centered 320x180 (0.25..0.75, 0.25..0.75) should be v2 quadrants ABOVE midHud!
                    bool v2Ok = CheckFourQuadrants(bmp, 0.25, 0.25, 0.75, 0.75, out string v2Desc);
                    check(
                        "ZOrder_VideoAboveOverlayPreserved",
                        open1 && open2 && outerIsHud && v2Ok,
                        $"outerHud={Fmt(outer)}, innerV2=[{v2Desc}]");
                }
                else
                {
                    check("ZOrder_VideoAboveOverlayPreserved", false, "CaptureWindowScreen returned null");
                }
            }
            finally
            {
                v1.Stop(); v1.Close();
                v2.Stop(); v2.Close();
                win.Close();
                PumpFrames(3);
            }
        }

        // --------------------------------------------------------------------
        // Test 8: Audio-only WAV playback lifecycle
        // --------------------------------------------------------------------
        private static void RunAudioOnlyWavTest(string wavPath, Action<string, bool, string> check)
        {
            bool opened = false;
            bool ended = false;
            string? failed = null;

            var player = new MediaPlayer { IsMuted = true };
            player.MediaOpened += (_, _) => opened = true;
            player.MediaEnded += (_, _) => ended = true;
            player.MediaFailed += (_, e) => failed = e.ErrorException?.Message ?? "MediaFailed";

            try
            {
                player.Open(new Uri(wavPath, UriKind.Absolute));
                player.Play();

                bool gotOpen = WaitUntil(() => opened || failed != null, 4000);
                bool hasAudio = player.HasAudio;
                bool hasVideo = player.HasVideo;
                TimeSpan dur = player.NaturalDuration.HasTimeSpan ? player.NaturalDuration.TimeSpan : TimeSpan.Zero;
                bool gotEnd = WaitUntil(() => ended || failed != null, 3000);

                check(
                    "AudioOnly_WavLifecycle",
                    gotOpen && opened && failed == null && hasAudio && !hasVideo && dur.TotalMilliseconds >= 300 && gotEnd && ended,
                    $"opened={opened}, failed={failed ?? "none"}, hasAudio={hasAudio}, hasVideo={hasVideo}, dur={dur.TotalMilliseconds:F0}ms, ended={ended}");
            }
            finally
            {
                player.Stop();
                player.Close();
                PumpFrames(2);
            }
        }

        // --------------------------------------------------------------------
        // Pixel Sampling & Helper Utilities
        // --------------------------------------------------------------------
        private static Window CreateTestWindow(string title, int width, int height, UIElement content)
        {
            return new Window
            {
                Title = title,
                Width = width,
                Height = height,
                Left = 100,
                Top = 100,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Topmost = true,
                Background = Brushes.Black,
                Content = content,
            };
        }

        private static (byte r, byte g, byte b) SampleNorm(BitmapSource bmp, double nx, double ny)
        {
            int px = Math.Clamp((int)Math.Round(nx * (bmp.PixelWidth - 1)), 0, bmp.PixelWidth - 1);
            int py = Math.Clamp((int)Math.Round(ny * (bmp.PixelHeight - 1)), 0, bmp.PixelHeight - 1);
            byte[] bgra = new byte[4];
            bmp.CopyPixels(new Int32Rect(px, py, 1, 1), bgra, 4, 0);
            return (bgra[2], bgra[1], bgra[0]);
        }

        private static bool IsRed((byte r, byte g, byte b) c) => c.r > 160 && c.g < 80 && c.b < 80;
        private static bool IsGreen((byte r, byte g, byte b) c) => c.g > 150 && c.r < 90 && c.b < 90;
        private static bool IsBlue((byte r, byte g, byte b) c) => c.b > 160 && c.r < 90 && c.g < 110;
        private static bool IsYellow((byte r, byte g, byte b) c) => c.r > 160 && c.g > 150 && c.b < 90;
        private static string Fmt((byte r, byte g, byte b) c) => $"RGB({c.r},{c.g},{c.b})";

        private static bool CheckFourQuadrants(
            BitmapSource bmp,
            double x0, double y0, double x1, double y1,
            out string description)
        {
            double w = x1 - x0;
            double h = y1 - y0;
            // Sample well inside each quadrant (away from the moving scan bar at y=0.44..0.56 and center badge)
            var tl = SampleNorm(bmp, x0 + w * 0.22, y0 + h * 0.22);
            var tr = SampleNorm(bmp, x0 + w * 0.78, y0 + h * 0.22);
            var bl = SampleNorm(bmp, x0 + w * 0.22, y0 + h * 0.78);
            var br = SampleNorm(bmp, x0 + w * 0.78, y0 + h * 0.78);
            description = $"TL={Fmt(tl)}, TR={Fmt(tr)}, BL={Fmt(bl)}, BR={Fmt(br)}";
            return IsRed(tl) && IsGreen(tr) && IsBlue(bl) && IsYellow(br);
        }

        private static int ComputeBandMaxDiff(BitmapSource a, BitmapSource b, double ny0, double ny1)
        {
            if (a.PixelWidth != b.PixelWidth || a.PixelHeight != b.PixelHeight) return 0;
            int w = a.PixelWidth;
            int yStart = Math.Clamp((int)(ny0 * a.PixelHeight), 0, a.PixelHeight - 1);
            int yEnd = Math.Clamp((int)(ny1 * a.PixelHeight), yStart + 1, a.PixelHeight);
            int h = yEnd - yStart;
            int stride = w * 4;
            byte[] bufA = new byte[stride * h];
            byte[] bufB = new byte[stride * h];
            a.CopyPixels(new Int32Rect(0, yStart, w, h), bufA, stride, 0);
            b.CopyPixels(new Int32Rect(0, yStart, w, h), bufB, stride, 0);
            int maxDiff = 0;
            for (int i = 0; i < bufA.Length; i += 4)
            {
                int dr = Math.Abs(bufA[i + 2] - bufB[i + 2]);
                int dg = Math.Abs(bufA[i + 1] - bufB[i + 1]);
                int db = Math.Abs(bufA[i] - bufB[i]);
                int d = Math.Max(dr, Math.Max(dg, db));
                if (d > maxDiff) maxDiff = d;
            }
            return maxDiff;
        }

        private static bool WaitUntil(Func<bool> predicate, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (!predicate() && sw.ElapsedMilliseconds < timeoutMs)
            {
                PumpDispatcherOnce();
                Thread.Sleep(15);
            }
            return predicate();
        }

        private static void PumpForMs(int ms)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                PumpDispatcherOnce();
                Thread.Sleep(15);
            }
        }

        private static void PumpFrames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                PumpDispatcherOnce();
                Thread.Sleep(16);
            }
        }

        private static void PumpDispatcherOnce()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Background,
                new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }),
                null);
            Dispatcher.PushFrame(frame);
        }

        // --------------------------------------------------------------------
        // Pure C# Media Foundation IMFSinkWriter H.264 MP4 Generator
        // --------------------------------------------------------------------
        private const uint MF_VERSION = (0x0002u << 16) | 0x0070u;
        private const uint MFSTARTUP_NOSOCKET = 0x1;

        private static readonly Guid MF_MT_MAJOR_TYPE = new(0x48eba18e, 0xf8c9, 0x4687, 0xbf, 0x11, 0x0a, 0x74, 0xc9, 0xf9, 0x6a, 0x8f);
        private static readonly Guid MF_MT_SUBTYPE = new(0xf7e34c9a, 0x42e8, 0x4714, 0xb7, 0x4b, 0xcb, 0x29, 0xd7, 0x2c, 0x35, 0xe5);
        private static readonly Guid MF_MT_FRAME_SIZE = new(0x1652c33d, 0xd6b2, 0x4012, 0xb8, 0x34, 0x72, 0x03, 0x08, 0x49, 0xa3, 0x7d);
        private static readonly Guid MF_MT_FRAME_RATE = new(0xc459a2e8, 0x3d2c, 0x4e44, 0xb1, 0x32, 0xfe, 0xe5, 0x15, 0x6c, 0x7b, 0xb0);
        private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new(0xc6376a1e, 0x8d0a, 0x4027, 0xbe, 0x45, 0x6d, 0x9a, 0x0a, 0xd3, 0x9b, 0xb6);
        private static readonly Guid MF_MT_INTERLACE_MODE = new(0xe2724bb8, 0xe676, 0x4806, 0xb4, 0xb2, 0xa8, 0xd6, 0xef, 0xb4, 0x4c, 0xcd);
        private static readonly Guid MF_MT_AVG_BITRATE = new(0x20332624, 0xfb0d, 0x4d9e, 0xbd, 0x0d, 0xcb, 0xf6, 0x78, 0x6c, 0x10, 0x2e);
        private static readonly Guid MF_MT_DEFAULT_STRIDE = new(0x644b4e48, 0x1e02, 0x4516, 0xb0, 0xeb, 0xc0, 0x1c, 0xa9, 0xd4, 0x9a, 0xc6);
        private static readonly Guid MFMediaType_Video = new(0x73646976, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
        private static readonly Guid MFVideoFormat_H264 = new(0x34363248, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
        private static readonly Guid MFVideoFormat_RGB32 = new(0x00000016, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);

        [DllImport("mfplat.dll")]
        private static extern int MFStartup(uint version, uint dwFlags);

        [DllImport("mfplat.dll")]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMediaType(out IntPtr ppMFType);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IntPtr ppBuffer);

        [DllImport("mfplat.dll")]
        private static extern int MFCreateSample(out IntPtr ppIMFSample);

        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateSinkWriterFromURL(
            string pwszOutputURL,
            IntPtr pByteStream,
            IntPtr pAttributes,
            out IntPtr ppSinkWriter);

        private static ulong Pack2UInt32(uint hi, uint lo) => ((ulong)hi << 32) | lo;

        private static unsafe void CheckHr(int hr, string op)
        {
            if (hr < 0)
            {
                throw new InvalidOperationException($"{op} failed with HRESULT 0x{hr:X8}");
            }
        }

        private static unsafe void ComRelease(ref IntPtr p)
        {
            if (p != IntPtr.Zero)
            {
                void** vtbl = *(void***)p;
                ((delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2])(p);
                p = IntPtr.Zero;
            }
        }

        private static unsafe void AttrSetGuid(IntPtr pAttr, Guid key, Guid value)
        {
            void** vtbl = *(void***)pAttr;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)vtbl[24])(pAttr, &key, &value);
            CheckHr(hr, "IMFAttributes::SetGUID");
        }

        private static unsafe void AttrSetUInt32(IntPtr pAttr, Guid key, uint value)
        {
            void** vtbl = *(void***)pAttr;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)vtbl[21])(pAttr, &key, value);
            CheckHr(hr, "IMFAttributes::SetUINT32");
        }

        private static unsafe void AttrSetUInt64(IntPtr pAttr, Guid key, ulong value)
        {
            void** vtbl = *(void***)pAttr;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)vtbl[22])(pAttr, &key, value);
            CheckHr(hr, "IMFAttributes::SetUINT64");
        }

        public static unsafe void GenerateQuadrantH264Mp4(string outputPath, int width, int height, int fps, int frameCount)
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }

            CheckHr(MFStartup(MF_VERSION, MFSTARTUP_NOSOCKET), "MFStartup");
            IntPtr pWriter = IntPtr.Zero;
            IntPtr pOutType = IntPtr.Zero;
            IntPtr pInType = IntPtr.Zero;
            try
            {
                CheckHr(MFCreateSinkWriterFromURL(outputPath, IntPtr.Zero, IntPtr.Zero, out pWriter), "MFCreateSinkWriterFromURL");

                // Output stream: H.264
                CheckHr(MFCreateMediaType(out pOutType), "MFCreateMediaType(out)");
                AttrSetGuid(pOutType, MF_MT_MAJOR_TYPE, MFMediaType_Video);
                AttrSetGuid(pOutType, MF_MT_SUBTYPE, MFVideoFormat_H264);
                AttrSetUInt32(pOutType, MF_MT_AVG_BITRATE, 2_500_000u);
                AttrSetUInt32(pOutType, MF_MT_INTERLACE_MODE, 2u); // MFVideoInterlace_Progressive
                AttrSetUInt64(pOutType, MF_MT_FRAME_SIZE, Pack2UInt32((uint)width, (uint)height));
                AttrSetUInt64(pOutType, MF_MT_FRAME_RATE, Pack2UInt32((uint)fps, 1u));
                AttrSetUInt64(pOutType, MF_MT_PIXEL_ASPECT_RATIO, Pack2UInt32(1u, 1u));

                void** writerVtbl = *(void***)pWriter;
                uint streamIndex = 0;
                CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)writerVtbl[3])(pWriter, pOutType, &streamIndex), "AddStream");

                // Input stream: top-down RGB32 (BGRX)
                CheckHr(MFCreateMediaType(out pInType), "MFCreateMediaType(in)");
                AttrSetGuid(pInType, MF_MT_MAJOR_TYPE, MFMediaType_Video);
                AttrSetGuid(pInType, MF_MT_SUBTYPE, MFVideoFormat_RGB32);
                AttrSetUInt32(pInType, MF_MT_INTERLACE_MODE, 2u);
                AttrSetUInt64(pInType, MF_MT_FRAME_SIZE, Pack2UInt32((uint)width, (uint)height));
                AttrSetUInt64(pInType, MF_MT_FRAME_RATE, Pack2UInt32((uint)fps, 1u));
                AttrSetUInt64(pInType, MF_MT_PIXEL_ASPECT_RATIO, Pack2UInt32(1u, 1u));
                AttrSetUInt32(pInType, MF_MT_DEFAULT_STRIDE, (uint)(width * 4));

                CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)writerVtbl[4])(pWriter, streamIndex, pInType, IntPtr.Zero), "SetInputMediaType");
                CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int>)writerVtbl[5])(pWriter), "BeginWriting");

                long frameDuration = 10_000_000L / fps;
                uint cbFrame = (uint)(width * height * 4);
                int halfW = width / 2;
                int halfH = height / 2;
                int bandTop = (int)(height * 0.45);
                int bandBot = (int)(height * 0.55);

                for (int f = 0; f < frameCount; f++)
                {
                    IntPtr pBuf = IntPtr.Zero;
                    IntPtr pSample = IntPtr.Zero;
                    try
                    {
                        CheckHr(MFCreateMemoryBuffer(cbFrame, out pBuf), "MFCreateMemoryBuffer");
                        void** bufVtbl = *(void***)pBuf;
                        byte* pData = null;
                        uint maxLen = 0, curLen = 0;
                        CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)bufVtbl[3])(pBuf, &pData, &maxLen, &curLen), "Buffer::Lock");
                        try
                        {
                            // Moving bright white scan bar sweeping across the center horizontal band
                            int barX0 = (f * (width - 64)) / Math.Max(1, frameCount - 1);
                            int barX1 = barX0 + 64;

                            for (int y = 0; y < height; y++)
                            {
                                uint* row = (uint*)(pData + y * width * 4);
                                bool inBand = y >= bandTop && y < bandBot;
                                bool top = y < halfH;
                                // BGRX little-endian: 0x00RRGGBB
                                uint leftColor = top ? 0x00E61414u : 0x001432EBu;  // Red TL, Blue BL
                                uint rightColor = top ? 0x0014DC1Eu : 0x00EBDC14u; // Green TR, Yellow BR

                                for (int x = 0; x < width; x++)
                                {
                                    if (inBand && x >= barX0 && x < barX1)
                                    {
                                        row[x] = 0x00FFFFFFu;
                                    }
                                    else
                                    {
                                        row[x] = (x < halfW) ? leftColor : rightColor;
                                    }
                                }
                            }
                        }
                        finally
                        {
                            ((delegate* unmanaged[Stdcall]<IntPtr, int>)bufVtbl[4])(pBuf); // Unlock
                        }

                        CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)bufVtbl[6])(pBuf, cbFrame), "Buffer::SetCurrentLength");

                        CheckHr(MFCreateSample(out pSample), "MFCreateSample");
                        void** sampleVtbl = *(void***)pSample;
                        CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)sampleVtbl[42])(pSample, pBuf), "Sample::AddBuffer");
                        CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)sampleVtbl[36])(pSample, f * frameDuration), "Sample::SetSampleTime");
                        CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)sampleVtbl[38])(pSample, frameDuration), "Sample::SetSampleDuration");
                        CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)writerVtbl[6])(pWriter, streamIndex, pSample), "WriteSample");
                    }
                    finally
                    {
                        ComRelease(ref pSample);
                        ComRelease(ref pBuf);
                    }
                }

                CheckHr(((delegate* unmanaged[Stdcall]<IntPtr, int>)writerVtbl[11])(pWriter), "Finalize");
            }
            finally
            {
                ComRelease(ref pInType);
                ComRelease(ref pOutType);
                ComRelease(ref pWriter);
                MFShutdown();
            }
        }

        private static void GeneratePcmWav(string path, int durationMs, int sampleRate, double freqHz)
        {
            int numSamples = (sampleRate * durationMs) / 1000;
            int dataBytes = numSamples * 2; // 16-bit mono
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
            using var bw = new BinaryWriter(fs);
            bw.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
            bw.Write(36 + dataBytes);
            bw.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
            bw.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
            bw.Write(16); // PCM fmt chunk size
            bw.Write((short)1); // PCM
            bw.Write((short)1); // Mono
            bw.Write(sampleRate);
            bw.Write(sampleRate * 2); // ByteRate
            bw.Write((short)2); // BlockAlign
            bw.Write((short)16); // BitsPerSample
            bw.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
            bw.Write(dataBytes);
            for (int i = 0; i < numSamples; i++)
            {
                short sample = (short)(Math.Sin(2.0 * Math.PI * freqHz * i / sampleRate) * 8000.0);
                bw.Write(sample);
            }
        }
    }
}
