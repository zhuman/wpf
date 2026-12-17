using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Xps;
using System.Windows.Xps.Packaging;
using System.Xml.Linq;

namespace WpfRenderBench.Tests
{
    public sealed class ColorFontVerificationResult
    {
        public int TotalCases { get; set; }
        public int Passed { get; set; }
        public int Failed => TotalCases - Passed;
        public double ElapsedMs { get; set; }
        public string ShowcasePngPath { get; set; } = "";
        public List<string> Details { get; set; } = new();
        public List<string> Failures { get; set; } = new();
    }

    /// <summary>
    /// End-to-end verification suite for TextOptions.IsColorFontEnabled, Direct2D color glyph rendering
    /// (Win11 ID2D1DeviceContext7 + Win10 IDWriteFactory4/ID2D1DeviceContext4 fallback), and
    /// DirectWrite IDWriteFontFallback system fallback + UTS #51 presentation sequence shaping.
    /// </summary>
    public static class ColorFontVerificationSuite
    {
        private readonly record struct PixelStats(
            int TotalPixels,
            int NonWhitePixels,
            int ChromaticPixels,
            int RedPixels,
            int YellowOrangePixels,
            int BluePixels,
            int PinkPixels,
            int BrownTanPixels,
            double MeanNonWhiteLuma);

        public static ColorFontVerificationResult Run(string backend, string outputDir)
        {
            var result = new ColorFontVerificationResult();
            var sw = Stopwatch.StartNew();

            string cfDir = Path.Combine(outputDir, "colorfont_verify");
            Directory.CreateDirectory(cfDir);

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
                Console.WriteLine($"  [colorfont] {line}");
                Console.Out.Flush();
            }

            // ------------------------------------------------------------------
            // 1. API defaults, inheritance, and nested override
            // ------------------------------------------------------------------
            try
            {
                var root = new StackPanel();
                var childA = new TextBlock { Text = "A" };
                var childB = new TextBlock { Text = "B" };
                var grandChild = new TextBlock { Text = "C" };
                var subPanel = new StackPanel();
                subPanel.Children.Add(grandChild);
                root.Children.Add(childA);
                root.Children.Add(childB);
                root.Children.Add(subPanel);

                bool defaultFalse = !TextOptions.GetIsColorFontEnabled(root) && !TextOptions.GetIsColorFontEnabled(childA);
                TextOptions.SetIsColorFontEnabled(root, true);
                bool inheritedTrue = TextOptions.GetIsColorFontEnabled(childA) && TextOptions.GetIsColorFontEnabled(grandChild);
                TextOptions.SetIsColorFontEnabled(subPanel, false);
                bool overrideFalse = !TextOptions.GetIsColorFontEnabled(subPanel) && !TextOptions.GetIsColorFontEnabled(grandChild)
                    && TextOptions.GetIsColorFontEnabled(childA);

                bool nullThrows = false;
                try { TextOptions.GetIsColorFontEnabled(null!); } catch (ArgumentNullException) { nullThrows = true; }
                bool setNullThrows = false;
                try { TextOptions.SetIsColorFontEnabled(null!, true); } catch (ArgumentNullException) { setNullThrows = true; }

                Check("API_DefaultsInheritanceOverride",
                    defaultFalse && inheritedTrue && overrideFalse && nullThrows && setNullThrows,
                    $"defaultFalse={defaultFalse}, inheritedTrue={inheritedTrue}, overrideFalse={overrideFalse}, nullGuards={nullThrows && setNullThrows}");
            }
            catch (Exception ex)
            {
                Check("API_DefaultsInheritanceOverride", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 2. Default monochrome (false) vs color enabled (true)
            // ------------------------------------------------------------------
            try
            {
                var monoStats = RenderTextStats("😀🚀🎉❤️", isColorFontEnabled: false, out _);
                var colorStats = RenderTextStats("😀🚀🎉❤️", isColorFontEnabled: true, out _);

                Check("Render_DefaultMonochrome",
                    monoStats.NonWhitePixels > 200 && monoStats.ChromaticPixels == 0,
                    $"nonWhite={monoStats.NonWhitePixels}, chromatic={monoStats.ChromaticPixels}");

                Check("Render_ColorEnabled_BasicEmoji",
                    colorStats.ChromaticPixels > 300 && colorStats.YellowOrangePixels > 50 && colorStats.RedPixels > 50,
                    $"nonWhite={colorStats.NonWhitePixels}, chromatic={colorStats.ChromaticPixels}, yellowOrange={colorStats.YellowOrangePixels}, red={colorStats.RedPixels}");
            }
            catch (Exception ex)
            {
                Check("Render_DefaultVsColor", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 3. Unicode 12-16 emoji via DirectWrite IDWriteFontFallback
            // ------------------------------------------------------------------
            try
            {
                var pinkHeart = RenderTextStats("🩷", true, out _);   // U+1FA77 (Unicode 15.0)
                var melting = RenderTextStats("🫠", true, out _);     // U+1FAE0 (Unicode 14.0)
                var orangeDot = RenderTextStats("🟠", true, out _);   // U+1F7E0 (Unicode 12.0)
                var star = RenderTextStats("⭐", true, out _);        // U+2B50 (BMP Emoji_Presentation=Yes)

                Check("DWriteFallback_Unicode15_PinkHeart",
                    pinkHeart.ChromaticPixels > 80 && (pinkHeart.PinkPixels > 30 || pinkHeart.RedPixels > 30),
                    $"chromatic={pinkHeart.ChromaticPixels}, pink={pinkHeart.PinkPixels}, red={pinkHeart.RedPixels}");

                Check("DWriteFallback_Unicode14_MeltingFace",
                    melting.ChromaticPixels > 80 && melting.YellowOrangePixels > 40,
                    $"chromatic={melting.ChromaticPixels}, yellowOrange={melting.YellowOrangePixels}");

                Check("DWriteFallback_Unicode12_OrangeCircle",
                    orangeDot.ChromaticPixels > 80 && orangeDot.YellowOrangePixels > 40,
                    $"chromatic={orangeDot.ChromaticPixels}, yellowOrange={orangeDot.YellowOrangePixels}");

                Check("DWriteFallback_BMP_Star",
                    star.ChromaticPixels > 60 && star.YellowOrangePixels > 30,
                    $"chromatic={star.ChromaticPixels}, yellowOrange={star.YellowOrangePixels}");
            }
            catch (Exception ex)
            {
                Check("DWriteFallback_ModernUnicode", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 4. UTS #51 Variation Selectors: VS16 (color) vs VS15 (monochrome)
            // ------------------------------------------------------------------
            try
            {
                var heartVs16 = RenderTextStats("\u2764\uFE0F", true, out _);
                var sunVs16 = RenderTextStats("\u2600\uFE0F", true, out _);
                var copyVs16 = RenderTextStats("\u00A9\uFE0F", true, out _);
                var tmVs16 = RenderTextStats("\u2122\uFE0F", true, out _);
                var playVs16 = RenderTextStats("\u25B6\uFE0F", true, out _);
                var secretVs16 = RenderTextStats("\u3299\uFE0F", true, out _);

                Check("VS16_HeartAndSun_Color",
                    heartVs16.ChromaticPixels > 60 && heartVs16.RedPixels > 40 &&
                    sunVs16.ChromaticPixels > 60 && sunVs16.YellowOrangePixels > 30,
                    $"heart(chroma={heartVs16.ChromaticPixels},red={heartVs16.RedPixels}), sun(chroma={sunVs16.ChromaticPixels},yo={sunVs16.YellowOrangePixels})");

                Check("VS16_CopyrightTmPlaySecret_Color",
                    copyVs16.ChromaticPixels > 40 && tmVs16.ChromaticPixels > 40 &&
                    playVs16.ChromaticPixels > 40 && secretVs16.ChromaticPixels > 40,
                    $"©️={copyVs16.ChromaticPixels}, ™️={tmVs16.ChromaticPixels}, ▶️={playVs16.ChromaticPixels}, ㊙️={secretVs16.ChromaticPixels}");

                var heartVs15 = RenderTextStats("\u2764\uFE0E", true, out _);
                var sunVs15 = RenderTextStats("\u2600\uFE0E", true, out _);
                var copyVs15 = RenderTextStats("\u00A9\uFE0E", true, out _);
                var nonEmojiVs16 = RenderTextStats("A\uFE0F", true, out _);

                Check("VS15_ForcesMonochromePresentation",
                    heartVs15.NonWhitePixels > 40 && heartVs15.ChromaticPixels == 0 &&
                    sunVs15.NonWhitePixels > 40 && sunVs15.ChromaticPixels == 0 &&
                    copyVs15.NonWhitePixels > 40 && copyVs15.ChromaticPixels == 0,
                    $"❤︎(nw={heartVs15.NonWhitePixels},ch={heartVs15.ChromaticPixels}), ☀︎(nw={sunVs15.NonWhitePixels},ch={sunVs15.ChromaticPixels}), ©︎(nw={copyVs15.NonWhitePixels},ch={copyVs15.ChromaticPixels})");

                Check("VS16_NonEmojiLetterStaysMonochrome",
                    nonEmojiVs16.NonWhitePixels > 30 && nonEmojiVs16.ChromaticPixels == 0,
                    $"A+FE0F(nw={nonEmojiVs16.NonWhitePixels},ch={nonEmojiVs16.ChromaticPixels})");
            }
            catch (Exception ex)
            {
                Check("VariationSelectors", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 5. Keycap sequences ([0-9#*] + [U+FE0F]? + U+20E3)
            // ------------------------------------------------------------------
            try
            {
                double singleEmojiWidth = MeasureTextWidth("😀", isColorFontEnabled: true);
                var keycap1 = RenderTextStats("1\uFE0F\u20E3", true, out double w1);
                var keycapHash = RenderTextStats("#\uFE0F\u20E3", true, out double wHash);
                var keycapStar = RenderTextStats("*\uFE0F\u20E3", true, out double wStar);
                var keycapNoVs16 = RenderTextStats("2\u20E3", true, out double w2);

                bool widthsCompact = w1 < singleEmojiWidth * 1.4 && wHash < singleEmojiWidth * 1.4 &&
                                     wStar < singleEmojiWidth * 1.4 && w2 < singleEmojiWidth * 1.4;
                bool allColored = keycap1.ChromaticPixels > 60 && keycapHash.ChromaticPixels > 60 &&
                                  keycapStar.ChromaticPixels > 60 && keycapNoVs16.ChromaticPixels > 60;

                Check("KeycapSequences_AtomicColorShaping",
                    widthsCompact && allColored,
                    $"refW={singleEmojiWidth:F1}, 1️⃣(w={w1:F1},ch={keycap1.ChromaticPixels}), #️⃣(w={wHash:F1},ch={keycapHash.ChromaticPixels}), *️⃣(w={wStar:F1},ch={keycapStar.ChromaticPixels}), 2+20E3(w={w2:F1},ch={keycapNoVs16.ChromaticPixels})");
            }
            catch (Exception ex)
            {
                Check("KeycapSequences_AtomicColorShaping", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 6. Fitzpatrick skin tone modifiers (SMP + BMP base)
            // ------------------------------------------------------------------
            try
            {
                double singleEmojiWidth = MeasureTextWidth("😀", isColorFontEnabled: true);
                var thumbsUpMed = RenderTextStats("👍🏽", true, out double wSmp);
                var indexUpMed = RenderTextStats("\u261D\uD83C\uDFFD", true, out double wBmp); // ☝🏽 (BMP + Fitzpatrick)

                Check("Fitzpatrick_SMP_And_BMP_SingleLigature",
                    thumbsUpMed.ChromaticPixels > 60 && wSmp < singleEmojiWidth * 1.4 &&
                    indexUpMed.ChromaticPixels > 40 && wBmp < singleEmojiWidth * 1.4,
                    $"refW={singleEmojiWidth:F1}, 👍🏽(w={wSmp:F1},ch={thumbsUpMed.ChromaticPixels},brown={thumbsUpMed.BrownTanPixels}), ☝🏽(w={wBmp:F1},ch={indexUpMed.ChromaticPixels},brown={indexUpMed.BrownTanPixels})");
            }
            catch (Exception ex)
            {
                Check("Fitzpatrick_SMP_And_BMP_SingleLigature", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 7. ZWJ Ligature Coalescing (width proves OpenType GSUB did not split)
            // ------------------------------------------------------------------
            try
            {
                double singleEmojiWidth = MeasureTextWidth("😀", isColorFontEnabled: true);
                var family = RenderTextStats("👨‍👩‍👧‍👦", true, out double wFamily);
                var tech = RenderTextStats("👩‍💻", true, out double wTech);
                var rainbowFlag = RenderTextStats("🏳️‍🌈", true, out double wFlag);
                var heartOnFire = RenderTextStats("❤️‍🔥", true, out double wFire);   // BMP+VS16+ZWJ+SMP
                var healthWorker = RenderTextStats("👨‍⚕️", true, out double wDoc);   // SMP+ZWJ+BMP+VS16

                bool allJoined = wFamily < singleEmojiWidth * 1.6 &&
                                 wTech < singleEmojiWidth * 1.6 &&
                                 wFlag < singleEmojiWidth * 1.6 &&
                                 wFire < singleEmojiWidth * 1.6 &&
                                 wDoc < singleEmojiWidth * 1.6;
                bool allColor = family.ChromaticPixels > 60 &&
                                tech.ChromaticPixels > 60 &&
                                rainbowFlag.ChromaticPixels > 60 &&
                                heartOnFire.ChromaticPixels > 60 &&
                                healthWorker.ChromaticPixels > 60;

                Check("ZWJ_Sequences_SingleGlyphLigatures",
                    allJoined && allColor,
                    $"refW={singleEmojiWidth:F1}, family(w={wFamily:F1},ch={family.ChromaticPixels}), tech(w={wTech:F1},ch={tech.ChromaticPixels}), flag(w={wFlag:F1},ch={rainbowFlag.ChromaticPixels}), heartFire(w={wFire:F1},ch={heartOnFire.ChromaticPixels}), doc(w={wDoc:F1},ch={healthWorker.ChromaticPixels})");
            }
            catch (Exception ex)
            {
                Check("ZWJ_Sequences_SingleGlyphLigatures", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 8. Opacity attenuation on color glyphs
            // ------------------------------------------------------------------
            try
            {
                var fullHost = new Border { Width = 220, Height = 72, Background = Brushes.White, Child = BuildEmojiTextBlock("😀❤️🚀", isColor: true, opacity: 1.0) };
                var halfHost = new Border { Width = 220, Height = 72, Background = Brushes.White, Child = BuildEmojiTextBlock("😀❤️🚀", isColor: true, opacity: 0.4) };
                var fullOpaque = RenderElementStats(fullHost, 220, 72);
                var halfOpaque = RenderElementStats(halfHost, 220, 72);

                Check("Opacity_AttenuatesColorGlyphs",
                    fullOpaque.ChromaticPixels > 200 &&
                    halfOpaque.ChromaticPixels > 100 &&
                    halfOpaque.MeanNonWhiteLuma > fullOpaque.MeanNonWhiteLuma + 20.0,
                    $"opaque(ch={fullOpaque.ChromaticPixels},luma={fullOpaque.MeanNonWhiteLuma:F1}), 0.4(ch={halfOpaque.ChromaticPixels},luma={halfOpaque.MeanNonWhiteLuma:F1})");
            }
            catch (Exception ex)
            {
                Check("Opacity_AttenuatesColorGlyphs", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 9. Nested visual subtree override (Parent=True, Child=False, Sibling=True) + ClearValue
            // ------------------------------------------------------------------
            try
            {
                var panel = new Grid { Width = 360, Height = 80, Background = Brushes.White };
                panel.ColumnDefinitions.Add(new ColumnDefinition());
                panel.ColumnDefinitions.Add(new ColumnDefinition());
                panel.ColumnDefinitions.Add(new ColumnDefinition());
                TextOptions.SetIsColorFontEnabled(panel, true);

                var left = BuildEmojiTextBlock("😀❤️", isColor: null, opacity: 1.0);
                var middle = BuildEmojiTextBlock("😀❤️", isColor: false, opacity: 1.0);
                var right = BuildEmojiTextBlock("😀❤️", isColor: null, opacity: 1.0);
                Grid.SetColumn(left, 0);
                Grid.SetColumn(middle, 1);
                Grid.SetColumn(right, 2);
                panel.Children.Add(left);
                panel.Children.Add(middle);
                panel.Children.Add(right);

                var rtb = RenderToBitmap(panel, 360, 80);
                var leftStats = AnalyzeBitmapRegion(rtb, 0, 0, 120, 80);
                var midStats = AnalyzeBitmapRegion(rtb, 120, 0, 120, 80);
                var rightStats = AnalyzeBitmapRegion(rtb, 240, 0, 120, 80);

                // Clear local override on middle -> should inherit Parent=True again
                middle.ClearValue(TextOptions.IsColorFontEnabledProperty);
                var rtbCleared = RenderToBitmap(panel, 360, 80);
                var midCleared = AnalyzeBitmapRegion(rtbCleared, 120, 0, 120, 80);

                Check("Subtree_NestedOverride_TrueFalseTrue",
                    leftStats.ChromaticPixels > 100 &&
                    midStats.NonWhitePixels > 80 && midStats.ChromaticPixels == 0 &&
                    rightStats.ChromaticPixels > 100 &&
                    midCleared.ChromaticPixels > 100,
                    $"left(ch={leftStats.ChromaticPixels}), middle(nw={midStats.NonWhitePixels},ch={midStats.ChromaticPixels}), right(ch={rightStats.ChromaticPixels}), midCleared(ch={midCleared.ChromaticPixels})");
            }
            catch (Exception ex)
            {
                Check("Subtree_NestedOverride_TrueFalseTrue", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 10. Dynamic toggle (False -> True -> False)
            // ------------------------------------------------------------------
            try
            {
                var container = new Border { Width = 220, Height = 72, Background = Brushes.White };
                var tb = new TextBlock
                {
                    Text = "😀🚀❤️",
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 36,
                    Foreground = Brushes.Black,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                };
                container.Child = tb;

                var s0 = RenderElementStats(container, 220, 72);
                TextOptions.SetIsColorFontEnabled(tb, true);
                var s1 = RenderElementStats(container, 220, 72);
                TextOptions.SetIsColorFontEnabled(tb, false);
                var s2 = RenderElementStats(container, 220, 72);

                Check("DynamicToggle_FalseTrueFalse",
                    s0.ChromaticPixels == 0 && s1.ChromaticPixels > 200 && s2.ChromaticPixels == 0,
                    $"initial(ch={s0.ChromaticPixels}), enabled(ch={s1.ChromaticPixels}), disabled(ch={s2.ChromaticPixels})");
            }
            catch (Exception ex)
            {
                Check("DynamicToggle_FalseTrueFalse", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 11. Control coverage: TextBox, FlowDocument, and direct GlyphRun
            // ------------------------------------------------------------------
            try
            {
                var textBox = new TextBox
                {
                    Text = "Box 😀❤️ 1️⃣ 🩷",
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 28,
                    Foreground = Brushes.Black,
                    Background = Brushes.White,
                    BorderThickness = new Thickness(0),
                    Width = 340,
                    Height = 64,
                };
                TextOptions.SetIsColorFontEnabled(textBox, true);

                // Wrap in a Border so FrameworkElement applies the default ControlTemplate (PART_ContentHost/TextBoxView).
                var tbHost = new Border { Width = 340, Height = 64, Background = Brushes.White, Child = textBox };
                var tbStats = RenderElementStats(tbHost, 340, 64);

                Check("Control_TextBox_ColorFonts",
                    tbStats.ChromaticPixels > 120,
                    $"nonWhite={tbStats.NonWhitePixels}, chromatic={tbStats.ChromaticPixels}");

                var flowDoc = new FlowDocument(new Paragraph(new Run("Flow 😀🚀 🏳️‍🌈 ❤️‍🔥")))
                {
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 28,
                    Foreground = Brushes.Black,
                    Background = Brushes.White,
                    PagePadding = new Thickness(8),
                };
                var viewer = new FlowDocumentScrollViewer
                {
                    Document = flowDoc,
                    Width = 380,
                    Height = 72,
                    Background = Brushes.White,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
                };
                TextOptions.SetIsColorFontEnabled(viewer, true);
                var fdStats = RenderElementStats(viewer, 380, 72);

                Check("Control_FlowDocument_ColorFonts",
                    fdStats.ChromaticPixels > 120,
                    $"nonWhite={fdStats.NonWhitePixels}, chromatic={fdStats.ChromaticPixels}");

                // Direct DrawingVisual + DrawGlyphRun with VisualIsColorFontEnabled via Border/TextOptions
                var glyphHost = new DirectGlyphRunElement();
                TextOptions.SetIsColorFontEnabled(glyphHost, true);
                var grStats = RenderElementStats(glyphHost, 200, 72);

                Check("Control_DirectGlyphRun_ColorFonts",
                    grStats.ChromaticPixels > 80,
                    $"nonWhite={grStats.NonWhitePixels}, chromatic={grStats.ChromaticPixels}");
            }
            catch (Exception ex)
            {
                Check("Control_Coverage", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 12. Visual Showcase Artifact + Live HWND Present Verification
            // ------------------------------------------------------------------
            try
            {
                var showcase = BuildShowcaseUI(backend);
                var showcaseRtb = RenderToBitmap(showcase, 960, 700);
                string suffix = Environment.GetEnvironmentVariable("DOTNET_WPF_D3D12_FORCE_WIN10_COLOR_FONT") == "1"
                    ? "_win10path" : "_win11path";
                string pngPath = Path.Combine(cfDir, $"colorfont_showcase_{backend}{suffix}.png");
                SavePng(showcaseRtb, pngPath);
                result.ShowcasePngPath = pngPath;

                var showcaseStats = AnalyzeBitmapRegion(showcaseRtb, 0, 0, 960, 700);

                // Also host in a real live HWND briefly to exercise CD3D12HwndRenderTarget::DrawGlyphs
                var win = new Window
                {
                    Title = $"WPF Color Fonts Showcase ({backend}{suffix})",
                    Width = 960,
                    Height = 700,
                    Left = 40,
                    Top = 40,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    Content = BuildShowcaseUI(backend),
                };
                int renderedFrames = 0;
                EventHandler? onRender = null;
                onRender = (_, _) =>
                {
                    renderedFrames++;
                    if (renderedFrames >= 4)
                    {
                        CompositionTarget.Rendering -= onRender;
                        win.Close();
                    }
                };
                CompositionTarget.Rendering += onRender;
                win.Show();

                var pumpTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
                pumpTimer.Tick += (_, _) => { pumpTimer.Stop(); if (win.IsVisible) win.Close(); };
                pumpTimer.Start();

                var frame = new DispatcherFrame();
                win.Closed += (_, _) => { pumpTimer.Stop(); frame.Continue = false; };
                Dispatcher.PushFrame(frame);

                Check("LiveHwnd_And_ShowcaseArtifact",
                    renderedFrames >= 4 && File.Exists(pngPath) && showcaseStats.ChromaticPixels > 5000,
                    $"frames={renderedFrames}, showcaseChromaticPx={showcaseStats.ChromaticPixels}, png={pngPath}");
            }
            catch (Exception ex)
            {
                Check("LiveHwnd_And_ShowcaseArtifact", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            // ------------------------------------------------------------------
            // 13. XPS Color Font Serialization (Option B) & Reload Round-Trip
            // ------------------------------------------------------------------
            try
            {
                VerifyXpsColorFontRoundTrip(Check);
            }
            catch (Exception ex)
            {
                Check("Xps_ColorFont_RoundTrip", false, $"{ex.GetType().Name}: {ex.Message}");
            }

            sw.Stop();
            result.ElapsedMs = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        private static void VerifyXpsColorFontRoundTrip(Action<string, bool, string> check)
        {
            const int width = 760;
            const int rowH = 72;
            const int height = rowH * 4;

            var grid = new Grid { Width = width, Height = height, Background = Brushes.White };
            for (int i = 0; i < 4; i++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(rowH) });
            }

            var row0On = BuildEmojiTextBlock("😀 🚀 🎉 🌈 👍🏽 1️⃣", isColor: true, opacity: 1.0);
            var row1Off = BuildEmojiTextBlock("😀 🚀 🎉 🌈", isColor: false, opacity: 1.0);
            var row2Vs = BuildEmojiTextBlock("❤️ vs ❤︎", isColor: true, opacity: 1.0);
            var row3Opacity = BuildEmojiTextBlock("😀 🚀 ❤️", isColor: true, opacity: 0.45);
            Grid.SetRow(row0On, 0);
            Grid.SetRow(row1Off, 1);
            Grid.SetRow(row2Vs, 2);
            Grid.SetRow(row3Opacity, 3);
            grid.Children.Add(row0On);
            grid.Children.Add(row1Off);
            grid.Children.Add(row2Vs);
            grid.Children.Add(row3Opacity);

            grid.Measure(new Size(width, height));
            grid.Arrange(new Rect(0, 0, width, height));
            grid.UpdateLayout();

            using var xpsStream = new MemoryStream();
            Uri pkgUri = new Uri($"pack://xps-colorfont-verify-{Guid.NewGuid():N}.xps");
            using (Package pkg = Package.Open(xpsStream, FileMode.Create, FileAccess.ReadWrite))
            {
                PackageStore.AddPackage(pkgUri, pkg);
                try
                {
                    using (var xpsDoc = new XpsDocument(pkg, CompressionOption.Normal, pkgUri.AbsoluteUri))
                    {
                        XpsDocumentWriter writer = XpsDocument.CreateXpsDocumentWriter(xpsDoc);
                        writer.Write(grid);
                    }
                }
                finally
                {
                    PackageStore.RemovePackage(pkgUri);
                }
            }

            // Inspect embedded .odttf subsets and FixedPage XML markup.
            int fontParts = 0;
            int maxFontBytes = 0;
            var forbiddenTablesFound = new List<string>();
            int glyphsElements = 0;
            int imageBrushElements = 0;
            int grinningCount = 0;
            int rocketCount = 0;
            int opacityCanvases = 0;
            int opacityGlyphs = 0;
            var paletteFills = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            xpsStream.Position = 0;
            using (Package pkg = Package.Open(xpsStream, FileMode.Open, FileAccess.Read))
            {
                foreach (PackagePart part in pkg.GetParts())
                {
                    string partPath = part.Uri.OriginalString;
                    if (partPath.EndsWith(".odttf", StringComparison.OrdinalIgnoreCase))
                    {
                        fontParts++;
                        using var ms = new MemoryStream();
                        using (Stream s = part.GetStream())
                        {
                            s.CopyTo(ms);
                        }
                        byte[] raw = ms.ToArray();
                        maxFontBytes = Math.Max(maxFontBytes, raw.Length);
                        byte[] sfnt = DeobfuscateOdttf(partPath, raw);
                        foreach (string tag in InspectSfntColorTables(sfnt))
                        {
                            forbiddenTablesFound.Add($"{Path.GetFileName(partPath)}:{tag}");
                        }
                    }
                    else if (partPath.EndsWith(".fpage", StringComparison.OrdinalIgnoreCase))
                    {
                        using Stream s = part.GetStream();
                        XDocument doc = XDocument.Load(s);
                        foreach (XElement el in doc.Descendants())
                        {
                            string local = el.Name.LocalName;
                            if (local == "Glyphs")
                            {
                                glyphsElements++;
                                string? fill = (string?)el.Attribute("Fill");
                                if (!string.IsNullOrEmpty(fill))
                                {
                                    paletteFills.Add(fill);
                                }
                                string? u = (string?)el.Attribute("UnicodeString");
                                if (!string.IsNullOrEmpty(u))
                                {
                                    grinningCount += CountOccurrences(u, "😀");
                                    rocketCount += CountOccurrences(u, "🚀");
                                }
                                if (el.Attribute("Opacity") is not null)
                                {
                                    opacityGlyphs++;
                                }
                            }
                            else if (local == "ImageBrush")
                            {
                                imageBrushElements++;
                            }
                            else if (local == "Canvas")
                            {
                                string? op = (string?)el.Attribute("Opacity");
                                if (op is not null &&
                                    double.TryParse(op, NumberStyles.Float, CultureInfo.InvariantCulture, out double opVal) &&
                                    Math.Abs(opVal - 0.45) < 0.02)
                                {
                                    opacityCanvases++;
                                }
                            }
                        }
                    }
                }

                // Reload under default IsColorFontEnabled=false and verify pixel fidelity.
                PackageStore.AddPackage(pkgUri, pkg);
                try
                {
                    using var xpsDoc = new XpsDocument(pkg, CompressionOption.Normal, pkgUri.AbsoluteUri);
                    FixedDocumentSequence seq = xpsDoc.GetFixedDocumentSequence();
                    DocumentPage page = seq.DocumentPaginator.GetPage(0);
                    var host = new ContentControl
                    {
                        Width = width,
                        Height = height,
                        Content = page.Visual,
                    };
                    var reloadedRtb = RenderToBitmap(host, width, height);
                    var r0 = AnalyzeBitmapRegion(reloadedRtb, 0, 0, width, rowH);
                    var r1 = AnalyzeBitmapRegion(reloadedRtb, 0, rowH, width, rowH);
                    var r2 = AnalyzeBitmapRegion(reloadedRtb, 0, rowH * 2, width, rowH);
                    var r3 = AnalyzeBitmapRegion(reloadedRtb, 0, rowH * 3, width, rowH);

                    bool ok = fontParts > 0
                        && forbiddenTablesFound.Count == 0
                        && maxFontBytes < 1024 * 1024
                        && glyphsElements >= 20
                        && imageBrushElements == 0
                        && paletteFills.Count >= 10
                        && grinningCount == 3
                        && rocketCount == 3
                        && opacityCanvases == 1
                        && opacityGlyphs == 0
                        && r0.ChromaticPixels > 1000
                        && r1.ChromaticPixels == 0
                        && r2.ChromaticPixels > 100
                        && r3.ChromaticPixels > 300;

                    check("Xps_ColorFont_Serialization_And_RoundTrip", ok,
                        $"fonts={fontParts}, maxFontB={maxFontBytes}, colorTables={forbiddenTablesFound.Count}, " +
                        $"glyphs={glyphsElements}, imgBrush={imageBrushElements}, fills={paletteFills.Count}, " +
                        $"grinning={grinningCount}, rocket={rocketCount}, opCanvas={opacityCanvases}, opGlyphs={opacityGlyphs}, " +
                        $"rowsChroma=[{r0.ChromaticPixels},{r1.ChromaticPixels},{r2.ChromaticPixels},{r3.ChromaticPixels}]");
                }
                finally
                {
                    PackageStore.RemovePackage(pkgUri);
                }
            }

            // FlowDocument paginator XPS round-trip with TextOptions.IsColorFontEnabled=True.
            var flowDoc = new FlowDocument
            {
                PageWidth = 600,
                PageHeight = 200,
                PagePadding = new Thickness(16),
                Background = Brushes.White,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 32,
            };
            TextOptions.SetIsColorFontEnabled(flowDoc, true);
            flowDoc.Blocks.Add(new Paragraph(new Run("FlowDocument XPS: 😀 🚀 🎉 ❤️")));

            using var flowStream = new MemoryStream();
            Uri flowUri = new Uri($"pack://xps-flowdoc-colorfont-{Guid.NewGuid():N}.xps");
            using (Package pkg = Package.Open(flowStream, FileMode.Create, FileAccess.ReadWrite))
            {
                PackageStore.AddPackage(flowUri, pkg);
                try
                {
                    using (var xpsDoc = new XpsDocument(pkg, CompressionOption.Normal, flowUri.AbsoluteUri))
                    {
                        XpsDocumentWriter writer = XpsDocument.CreateXpsDocumentWriter(xpsDoc);
                        writer.Write(((IDocumentPaginatorSource)flowDoc).DocumentPaginator);
                    }
                }
                finally
                {
                    PackageStore.RemovePackage(flowUri);
                }
            }

            flowStream.Position = 0;
            using (Package pkg = Package.Open(flowStream, FileMode.Open, FileAccess.Read))
            {
                PackageStore.AddPackage(flowUri, pkg);
                try
                {
                    using var xpsDoc = new XpsDocument(pkg, CompressionOption.Normal, flowUri.AbsoluteUri);
                    DocumentPage page = xpsDoc.GetFixedDocumentSequence().DocumentPaginator.GetPage(0);
                    var host = new ContentControl { Width = 600, Height = 200, Content = page.Visual };
                    var rtb = RenderToBitmap(host, 600, 200);
                    var stats = AnalyzeBitmapRegion(rtb, 0, 0, 600, 200);
                    check("Xps_FlowDocument_ColorFont_RoundTrip", stats.ChromaticPixels > 500,
                        $"reloadedChromaticPx={stats.ChromaticPixels}, nonWhite={stats.NonWhitePixels}");
                }
                finally
                {
                    PackageStore.RemovePackage(flowUri);
                }
            }
        }

        private static byte[] DeobfuscateOdttf(string partPath, byte[] data)
        {
            byte[] copy = (byte[])data.Clone();
            string fileName = Path.GetFileNameWithoutExtension(partPath);
            if (Guid.TryParse(fileName, out Guid guid) && copy.Length >= 32)
            {
                string hex = guid.ToString("N");
                byte[] key = new byte[16];
                for (int i = 0; i < 16; i++)
                {
                    key[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                }
                for (int i = 0; i < 32; i++)
                {
                    copy[i] ^= key[15 - (i % 16)];
                }
            }
            return copy;
        }

        private static List<string> InspectSfntColorTables(byte[] sfnt)
        {
            var found = new List<string>();
            if (sfnt.Length < 12)
            {
                return found;
            }
            int numTables = (sfnt[4] << 8) | sfnt[5];
            var forbidden = new HashSet<string>(StringComparer.Ordinal) { "COLR", "CPAL", "SVG ", "CBDT", "CBLC", "sbix" };
            for (int i = 0; i < numTables && 12 + (i + 1) * 16 <= sfnt.Length; i++)
            {
                string tag = Encoding.ASCII.GetString(sfnt, 12 + i * 16, 4);
                if (forbidden.Contains(tag))
                {
                    found.Add(tag);
                }
            }
            return found;
        }

        private static int CountOccurrences(string text, string pattern)
        {
            int count = 0;
            int idx = 0;
            while ((idx = text.IndexOf(pattern, idx, StringComparison.Ordinal)) >= 0)
            {
                count++;
                idx += pattern.Length;
            }
            return count;
        }

        private static TextBlock BuildEmojiTextBlock(string text, bool? isColor, double opacity)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 36,
                Foreground = Brushes.Black,
                Opacity = opacity,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            if (isColor.HasValue)
            {
                TextOptions.SetIsColorFontEnabled(tb, isColor.Value);
            }
            return tb;
        }

        private static double MeasureTextWidth(string text, bool isColorFontEnabled)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 36,
                Foreground = Brushes.Black,
            };
            TextOptions.SetIsColorFontEnabled(tb, isColorFontEnabled);
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return tb.DesiredSize.Width;
        }

        private static PixelStats RenderTextStats(string text, bool isColorFontEnabled, out double measuredWidth)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 36,
                Foreground = Brushes.Black,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            TextOptions.SetIsColorFontEnabled(tb, isColorFontEnabled);
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            measuredWidth = tb.DesiredSize.Width;

            int width = Math.Max(96, (int)Math.Ceiling(measuredWidth) + 32);
            int height = 72;
            var host = new Border
            {
                Width = width,
                Height = height,
                Background = Brushes.White,
                Child = tb,
            };
            var rtb = RenderToBitmap(host, width, height);
            return AnalyzeBitmapRegion(rtb, 0, 0, width, height);
        }

        private static PixelStats RenderElementStats(UIElement element, int width, int height)
        {
            var rtb = RenderToBitmap(element, width, height);
            return AnalyzeBitmapRegion(rtb, 0, 0, width, height);
        }

        private static RenderTargetBitmap RenderToBitmap(UIElement element, int width, int height)
        {
            element.Measure(new Size(width, height));
            element.Arrange(new Rect(0, 0, width, height));
            element.UpdateLayout();

            var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(element);
            return rtb;
        }

        private static PixelStats AnalyzeBitmapRegion(RenderTargetBitmap rtb, int x0, int y0, int w, int h)
        {
            int stride = rtb.PixelWidth * 4;
            byte[] pixels = new byte[stride * rtb.PixelHeight];
            rtb.CopyPixels(pixels, stride, 0);

            int nonWhite = 0;
            int chromatic = 0;
            int red = 0;
            int yellowOrange = 0;
            int blue = 0;
            int pink = 0;
            int brownTan = 0;
            double lumaSum = 0;

            int xEnd = Math.Min(rtb.PixelWidth, x0 + w);
            int yEnd = Math.Min(rtb.PixelHeight, y0 + h);

            for (int y = y0; y < yEnd; y++)
            {
                int row = y * stride;
                for (int x = x0; x < xEnd; x++)
                {
                    int idx = row + x * 4;
                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];

                    if (r < 245 || g < 245 || b < 245)
                    {
                        nonWhite++;
                        lumaSum += 0.299 * r + 0.587 * g + 0.114 * b;

                        int maxC = Math.Max(r, Math.Max(g, b));
                        int minC = Math.Min(r, Math.Min(g, b));
                        int chroma = maxC - minC;

                        // Threshold 35 ignores subtle ClearType subpixel fringes while catching all color glyphs.
                        if (chroma > 35)
                        {
                            chromatic++;
                            if (r > 160 && g < 110 && b < 110) red++;
                            if (r > 180 && g > 95 && b < 110) yellowOrange++;
                            if (b > 140 && r < 130) blue++;
                            if (r > 180 && b > 120 && g < 160 && r > g + 30) pink++;
                            if (r > 110 && r < 225 && g > 65 && g < 185 && b > 35 && b < 140 && r > g && g > b) brownTan++;
                        }
                    }
                }
            }

            return new PixelStats(
                TotalPixels: (xEnd - x0) * (yEnd - y0),
                NonWhitePixels: nonWhite,
                ChromaticPixels: chromatic,
                RedPixels: red,
                YellowOrangePixels: yellowOrange,
                BluePixels: blue,
                PinkPixels: pink,
                BrownTanPixels: brownTan,
                MeanNonWhiteLuma: nonWhite > 0 ? lumaSum / nonWhite : 255.0);
        }

        private static void SavePng(BitmapSource bitmap, string path)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var fs = File.Create(path);
            encoder.Save(fs);
        }

        private static UIElement BuildShowcaseUI(string backend)
        {
            string modeTag = Environment.GetEnvironmentVariable("DOTNET_WPF_D3D12_FORCE_WIN10_COLOR_FONT") == "1"
                ? "Win10 Fallback (IDWriteFactory4 + ID2D1DeviceContext4)"
                : "Win11 Native (ID2D1DeviceContext7::DrawGlyphRunWithColorSupport)";

            var root = new Border
            {
                Width = 960,
                Height = 700,
                Background = new SolidColorBrush(Color.FromRgb(248, 249, 252)),
                Padding = new Thickness(24),
            };

            var stack = new StackPanel();
            root.Child = stack;

            stack.Children.Add(new TextBlock
            {
                Text = $"WPF Color Fonts (TextOptions.IsColorFontEnabled) — {backend}",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(20, 24, 34)),
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"Render Path: {modeTag}  |  Fallback: DirectWrite IDWriteFontFallback + UTS #51 Sequences",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromRgb(85, 95, 115)),
                Margin = new Thickness(0, 2, 0, 14),
            });

            void AddRow(string label, UIElement content)
            {
                var row = new Border
                {
                    Background = Brushes.White,
                    BorderBrush = new SolidColorBrush(Color.FromRgb(225, 229, 238)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(12, 8, 12, 8),
                    Margin = new Thickness(0, 0, 0, 8),
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var lbl = new TextBlock
                {
                    Text = label,
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 13,
                    FontWeight = FontWeights.Medium,
                    Foreground = new SolidColorBrush(Color.FromRgb(55, 65, 81)),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(lbl, 0);
                Grid.SetColumn(content, 1);
                grid.Children.Add(lbl);
                grid.Children.Add(content);
                row.Child = grid;
                stack.Children.Add(row);
            }

            TextBlock MakeSample(string text, bool isColor, double opacity = 1.0)
            {
                var tb = new TextBlock
                {
                    Text = text,
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 26,
                    Foreground = Brushes.Black,
                    Opacity = opacity,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                TextOptions.SetIsColorFontEnabled(tb, isColor);
                return tb;
            }

            AddRow("Default (IsColorFontEnabled=False)", MakeSample("Hello 😀 🚀 🎉 ❤️ 🩷 🫠 1️⃣ 👨‍👩‍👧‍👦", isColor: false));
            AddRow("Color Enabled (Basic + Unicode 12–16)", MakeSample("Hello 😀 🚀 🎉 ❤️ 🩷 🫠 🟠 ⭐ 🦊 🌈", isColor: true));
            AddRow("VS16 (Color) vs VS15 (Monochrome)", MakeSample("VS16: ❤️ ☀️ ©️ ™️ ▶️ ㊙️   |   VS15: ❤︎ ☀︎ ©︎", isColor: true));
            AddRow("Keycaps & Fitzpatrick (SMP + BMP)", MakeSample("1️⃣ 2️⃣ 3️⃣ #️⃣ *️⃣   |   👍 👍🏻 👍🏽 👍🏿   ☝🏽", isColor: true));
            AddRow("ZWJ Ligatures (OpenType GSUB)", MakeSample("👨‍👩‍👧‍👦  👩‍💻  🏳️‍🌈  ❤️‍🔥  👨‍⚕️  🐻‍❄️", isColor: true));

            var opacityRow = new StackPanel { Orientation = Orientation.Horizontal };
            TextOptions.SetIsColorFontEnabled(opacityRow, true);
            opacityRow.Children.Add(MakeSample("1.0: 😀❤️🚀   ", true, 1.0));
            opacityRow.Children.Add(MakeSample("0.5: 😀❤️🚀   ", true, 0.5));
            opacityRow.Children.Add(MakeSample("0.25: 😀❤️🚀", true, 0.25));
            AddRow("Opacity Layer Attenuation", opacityRow);

            var inheritRow = new StackPanel { Orientation = Orientation.Horizontal };
            TextOptions.SetIsColorFontEnabled(inheritRow, true);
            inheritRow.Children.Add(new TextBlock { Text = "Parent(T): 😀❤️  ", FontFamily = new FontFamily("Segoe UI"), FontSize = 24, Foreground = Brushes.Black });
            var childOff = new TextBlock { Text = "Child(F): 😀❤️  ", FontFamily = new FontFamily("Segoe UI"), FontSize = 24, Foreground = Brushes.Black };
            TextOptions.SetIsColorFontEnabled(childOff, false);
            inheritRow.Children.Add(childOff);
            inheritRow.Children.Add(new TextBlock { Text = "Sibling(T): 😀❤️", FontFamily = new FontFamily("Segoe UI"), FontSize = 24, Foreground = Brushes.Black });
            AddRow("Subtree Inheritance & Override", inheritRow);

            var tbSample = new TextBox
            {
                Text = "TextBox: 😀 🚀 🩷 1️⃣ ❤️‍🔥",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 22,
                Foreground = Brushes.Black,
                Background = new SolidColorBrush(Color.FromRgb(252, 252, 255)),
                Padding = new Thickness(6, 2, 6, 2),
            };
            TextOptions.SetIsColorFontEnabled(tbSample, true);
            AddRow("TextBox Control", tbSample);

            var fdSample = new FlowDocumentScrollViewer
            {
                Document = new FlowDocument(new Paragraph(new Run("FlowDocument: 😀 🎉 🏳️‍🌈 ©️ 🫠 👍🏽")))
                {
                    FontFamily = new FontFamily("Segoe UI"),
                    FontSize = 22,
                    Foreground = Brushes.Black,
                    PagePadding = new Thickness(4),
                },
                Height = 40,
                VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            };
            TextOptions.SetIsColorFontEnabled(fdSample, true);
            AddRow("FlowDocument (PTS)", fdSample);

            return root;
        }

        private sealed class DirectGlyphRunElement : FrameworkElement
        {
            protected override void OnRender(DrawingContext dc)
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, ActualWidth, ActualHeight));

                var tf = new Typeface(new FontFamily("Segoe UI Emoji"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                if (!tf.TryGetGlyphTypeface(out GlyphTypeface gtf))
                    return;

                // U+1F600 (😀), U+1F680 (🚀)
                int[] codepoints = { 0x1F600, 0x1F680 };
                var glyphIndices = new List<ushort>();
                var advances = new List<double>();
                double emSize = 40.0;

                foreach (int cp in codepoints)
                {
                    if (gtf.CharacterToGlyphMap.TryGetValue(cp, out ushort gid))
                    {
                        glyphIndices.Add(gid);
                        advances.Add(gtf.AdvanceWidths[gid] * emSize);
                    }
                }

                if (glyphIndices.Count == 0)
                    return;

                var glyphRun = new GlyphRun(
                    gtf,
                    bidiLevel: 0,
                    isSideways: false,
                    renderingEmSize: emSize,
                    pixelsPerDip: 1.0f,
                    glyphIndices: glyphIndices,
                    baselineOrigin: new Point(24, 52),
                    advanceWidths: advances,
                    glyphOffsets: null,
                    characters: null,
                    deviceFontName: null,
                    clusterMap: null,
                    caretStops: null,
                    language: null);

                dc.DrawGlyphRun(Brushes.Black, glyphRun);
            }
        }
    }
}
