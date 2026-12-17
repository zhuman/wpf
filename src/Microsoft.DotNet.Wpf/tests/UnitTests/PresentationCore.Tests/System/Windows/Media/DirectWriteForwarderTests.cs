// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;
using System.Windows.Media.TextFormatting;

namespace System.Windows.Media;

public sealed class DirectWriteForwarderTests
{
    [Fact]
    public void DirectWriteForwarder_IsPureManagedAssemblyWithExpectedIdentity()
    {
        // Trigger DirectWriteForwarder load through PresentationCore
        Assert.NotEmpty(Fonts.SystemFontFamilies);

        Assembly? dwf = AppDomain.CurrentDomain
            .GetAssemblies()
            .FirstOrDefault(a => string.Equals(a.GetName().Name, "DirectWriteForwarder", StringComparison.Ordinal));

        Assert.NotNull(dwf);

        AssemblyName name = dwf.GetName();
        byte[]? publicKeyToken = name.GetPublicKeyToken();
        Assert.NotNull(publicKeyToken);
        Assert.Equal("31BF3856AD364E35", Convert.ToHexString(publicKeyToken));

        dwf.ManifestModule.GetPEKind(out PortableExecutableKinds peKind, out _);
        Assert.True((peKind & PortableExecutableKinds.ILOnly) != 0, $"Expected ILOnly pure managed assembly, got {peKind}.");

        // TypeForwardedTo(typeof(TextFormattingMode)) must resolve to WindowsBase
        Type? forwarded = dwf.GetType("System.Windows.Media.TextFormattingMode", throwOnError: false);
        Assert.Equal(typeof(TextFormattingMode), forwarded);
    }

    [Fact]
    public void SystemFonts_EnumerateAndExposeMetrics()
    {
        var families = Fonts.SystemFontFamilies;
        Assert.NotEmpty(families);

        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        Assert.True(typeface.TryGetGlyphTypeface(out GlyphTypeface glyphTypeface));
        Assert.NotNull(glyphTypeface);

        Assert.True(glyphTypeface.GlyphCount > 100);
        Assert.True(glyphTypeface.Height > 0);
        Assert.True(glyphTypeface.Baseline > 0);
        Assert.NotEmpty(glyphTypeface.FamilyNames);
        Assert.NotEmpty(glyphTypeface.FaceNames);
        Assert.True(glyphTypeface.CharacterToGlyphMap.TryGetValue('A', out ushort glyphA));
        Assert.True(glyphTypeface.AdvanceWidths[glyphA] > 0);
    }

    [StaTheory]
    [InlineData("Hello, World! AVATAR office fi fl 12345", "en-US", FlowDirection.LeftToRight, "Segoe UI", TextFormattingMode.Ideal, 1.0)]
    [InlineData("Hello, World! AVATAR office fi fl 12345", "en-US", FlowDirection.LeftToRight, "Segoe UI", TextFormattingMode.Display, 1.5)]
    [InlineData("مرحبا بالعالم 12345", "ar-SA", FlowDirection.RightToLeft, "Segoe UI", TextFormattingMode.Ideal, 1.0)]
    [InlineData("नमस्ते दुनिया क्षत्रज्ञ", "hi-IN", FlowDirection.LeftToRight, "Nirmala UI", TextFormattingMode.Ideal, 1.0)]
    [InlineData("WPF (العربية) — 100% 日本語!", "en-US", FlowDirection.LeftToRight, "Segoe UI", TextFormattingMode.Ideal, 1.0)]
    public void FormattedText_ShapesAndBuildsGeometryAcrossScripts(
        string text,
        string cultureName,
        FlowDirection flowDirection,
        string fontFamilyName,
        TextFormattingMode formattingMode,
        double pixelsPerDip)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var ft = new FormattedText(
            text,
            culture,
            flowDirection,
            new Typeface(new FontFamily(fontFamilyName), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
            18.0,
            Brushes.Black,
            new NumberSubstitution(NumberCultureSource.Text, culture, NumberSubstitutionMethod.Context),
            formattingMode,
            pixelsPerDip);

        Assert.True(ft.Width > 0);
        Assert.True(ft.Height > 0);
        Assert.True(ft.Baseline > 0);

        Geometry geometry = ft.BuildGeometry(new System.Windows.Point(0, 0));
        Assert.False(geometry.Bounds.IsEmpty);
        Assert.True(geometry.Bounds.Width > 0);
        Assert.True(geometry.Bounds.Height > 0);
    }

    [StaFact]
    public void TextFormatter_ShapesOpenTypeFeaturesAndBiDiAndHitTests()
    {
        foreach (TextFormattingMode mode in new[] { TextFormattingMode.Ideal, TextFormattingMode.Display })
        {
            using TextFormatter formatter = TextFormatter.Create(mode);

            var runProps = new SimpleTextRunProperties(
                new Typeface("Calibri"),
                20.0,
                CultureInfo.GetCultureInfo("en-US"),
                new OpenTypeFeatureProperties(),
                null);
            var paraProps = new SimpleTextParagraphProperties(FlowDirection.LeftToRight, runProps);
            var source = new SimpleTextSource("Official difficult 0123456789 AVATAR", runProps);

            using TextLine line = formatter.FormatLine(source, 0, 1000.0, paraProps, null);
            Assert.True(line.Width > 0);
            Assert.True(line.Height > 0);

            var glyphRuns = line.GetIndexedGlyphRuns().ToList();
            Assert.NotEmpty(glyphRuns);
            Assert.All(glyphRuns, igr =>
            {
                Assert.NotEmpty(igr.GlyphRun.GlyphIndices);
                Assert.Equal(igr.GlyphRun.GlyphIndices.Count, igr.GlyphRun.AdvanceWidths.Count);
            });

            CharacterHit midHit = line.GetCharacterHitFromDistance(line.Width / 2.0);
            double hitDist = line.GetDistanceFromCharacterHit(midHit);
            Assert.InRange(hitDist, 0.0, line.Width + 1.0);
        }
    }

    [StaFact]
    public void RenderTargetBitmap_RendersDirectWriteText()
    {
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 320, 80));
            var ft = new FormattedText(
                "DirectWrite C# 123 مرحبا",
                CultureInfo.GetCultureInfo("en-US"),
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                20.0,
                Brushes.Black,
                1.0);
            dc.DrawText(ft, new System.Windows.Point(8, 16));
        }

        var rtb = new RenderTargetBitmap(320, 80, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        byte[] pixels = new byte[320 * 80 * 4];
        rtb.CopyPixels(pixels, 320 * 4, 0);

        int nonWhitePixels = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 255 || pixels[i + 1] != 255 || pixels[i + 2] != 255)
            {
                nonWhitePixels++;
            }
        }

        Assert.True(nonWhitePixels > 100, $"Expected rendered text pixels, found only {nonWhitePixels} non-white pixels.");
    }

    [Theory]
    [InlineData(@"C:\Windows\Fonts\arial.ttf", -1)]
    [InlineData(@"C:\Windows\Fonts\segoeui.ttf", -1)]
    [InlineData(@"C:\Windows\Fonts\msgothic.ttc", 0)]
    [InlineData(@"C:\Windows\Fonts\msgothic.ttc", 1)]
    [InlineData(@"C:\Windows\Fonts\msyh.ttc", 0)]
    [InlineData(@"C:\Windows\Fonts\msyh.ttc", 1)]
    public void GlyphTypeface_ComputeSubset_ProducesValidReloadableOpenTypeFont(string fontPath, int faceIndex)
    {
        if (!File.Exists(fontPath))
        {
            return;
        }

        string uriString = "file:///" + fontPath.Replace('\\', '/') + (faceIndex >= 0 ? $"#{faceIndex}" : string.Empty);
        var gtf = new GlyphTypeface(new Uri(uriString));

        var glyphs = new SortedSet<ushort> { 0 };
        foreach (char ch in "Hello, World! 0123456789 éñü")
        {
            if (gtf.CharacterToGlyphMap.TryGetValue(ch, out ushort gid))
            {
                glyphs.Add(gid);
            }
        }

        byte[] subset = gtf.ComputeSubset(glyphs);
        Assert.NotNull(subset);
        Assert.True(subset.Length > 128);

        // Verify valid SFNT header, sorted directory tags, and OpenType whole-file checksum (0xB1B0AFBA)
        ushort numTables = ReadBE16(subset, 4);
        Assert.True(numTables >= 6);

        string prevTag = string.Empty;
        for (int i = 0; i < numTables; i++)
        {
            int dirOffset = 12 + i * 16;
            string tag = Encoding.ASCII.GetString(subset, dirOffset, 4);
            uint tableOffset = ReadBE32(subset, dirOffset + 8);
            uint tableLength = ReadBE32(subset, dirOffset + 12);

            Assert.True(string.CompareOrdinal(prevTag, tag) < 0, $"Table tags out of order: {prevTag} >= {tag}");
            Assert.True(tableOffset + tableLength <= (uint)subset.Length, $"Table {tag} exceeds subset length.");
            prevTag = tag;
        }

        uint fileChecksum = 0;
        for (int i = 0; i < subset.Length; i += 4)
        {
            uint word = 0;
            for (int k = 0; k < 4 && i + k < subset.Length; k++)
            {
                word |= (uint)subset[i + k] << (24 - 8 * k);
            }
            fileChecksum += word;
        }
        Assert.Equal(0xB1B0AFBAu, fileChecksum);

        // Reload the subsetted font through DirectWrite / GlyphTypeface in an isolated directory
        // so DirectWrite's folder-keyed font collection cache sees this file.
        string tempDir = Path.Combine(Path.GetTempPath(), $"wpf-dwf-subset-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string tempFont = Path.Combine(tempDir, "subset.ttf");
        try
        {
            File.WriteAllBytes(tempFont, subset);
            var reloaded = new GlyphTypeface(new Uri(tempFont));
            Assert.True(reloaded.GlyphCount > 0);
            Assert.True(reloaded.CharacterToGlyphMap.ContainsKey('H'));
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void GlyphTypeface_ComputeSubset_StripsOpenTypeColorTables()
    {
        string fontPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
        if (!File.Exists(fontPath))
        {
            return;
        }

        var gtf = new GlyphTypeface(new Uri("file:///" + fontPath.Replace('\\', '/')));

        // Include base emoji codepoints plus decomposed COLR v0 sub-glyphs to match XPS serialization.
        var glyphs = new SortedSet<ushort> { 0 };
        var baseGlyphs = new List<ushort>();
        var advances = new List<double>();
        foreach (int cp in new[] { 0x1F600, 0x1F680, 0x1F389 })
        {
            if (gtf.CharacterToGlyphMap.TryGetValue(cp, out ushort gid))
            {
                glyphs.Add(gid);
                baseGlyphs.Add(gid);
                advances.Add(gtf.AdvanceWidths[gid] * 24.0);
            }
        }

        Assert.NotEmpty(baseGlyphs);

        var run = new GlyphRun(
            gtf,
            bidiLevel: 0,
            isSideways: false,
            renderingEmSize: 24.0,
            pixelsPerDip: 1.0f,
            glyphIndices: baseGlyphs,
            baselineOrigin: new Point(0, 24),
            advanceWidths: advances,
            glyphOffsets: null,
            characters: null,
            deviceFontName: null,
            clusterMap: null,
            caretStops: null,
            language: null);

        if (run.TryTranslateColorGlyphRun(out ColorGlyphRunLayer[] layers) == ColorGlyphRunDecomposeStatus.VectorLayers)
        {
            foreach (ColorGlyphRunLayer layer in layers)
            {
                foreach (ushort subGid in layer.GlyphRun.GlyphIndices)
                {
                    glyphs.Add(subGid);
                }
            }
        }

        byte[] subset = gtf.ComputeSubset(glyphs);
        Assert.NotNull(subset);
        Assert.True(subset.Length is > 128 and < 512 * 1024, $"Unexpected subset size: {subset.Length}");

        ushort numTables = ReadBE16(subset, 4);
        Assert.True(numTables >= 6);

        var strippedTags = new HashSet<string>(StringComparer.Ordinal) { "COLR", "CPAL", "SVG ", "CBDT", "CBLC", "sbix" };
        string prevTag = string.Empty;
        for (int i = 0; i < numTables; i++)
        {
            int dirOffset = 12 + i * 16;
            string tag = Encoding.ASCII.GetString(subset, dirOffset, 4);
            uint tableOffset = ReadBE32(subset, dirOffset + 8);
            uint tableLength = ReadBE32(subset, dirOffset + 12);

            Assert.DoesNotContain(tag, strippedTags);
            Assert.True(string.CompareOrdinal(prevTag, tag) < 0, $"Table tags out of order: {prevTag} >= {tag}");
            Assert.True(tableOffset + tableLength <= (uint)subset.Length, $"Table {tag} exceeds subset length.");
            prevTag = tag;
        }

        uint fileChecksum = 0;
        for (int i = 0; i < subset.Length; i += 4)
        {
            uint word = 0;
            for (int k = 0; k < 4 && i + k < subset.Length; k++)
            {
                word |= (uint)subset[i + k] << (24 - 8 * k);
            }
            fileChecksum += word;
        }
        Assert.Equal(0xB1B0AFBAu, fileChecksum);

        string tempDir = Path.Combine(Path.GetTempPath(), $"wpf-dwf-colr-subset-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string tempFont = Path.Combine(tempDir, "subset.ttf");
        try
        {
            File.WriteAllBytes(tempFont, subset);
            var reloaded = new GlyphTypeface(new Uri(tempFont));
            Assert.True(reloaded.GlyphCount > 0);
            Assert.False(reloaded.GetGlyphOutline(baseGlyphs[0], 24.0, 24.0).IsEmpty());
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void GlyphRun_TryTranslateColorGlyphRun_DecomposesColrLayersAndDeduplicatesCharacters()
    {
        string emojiPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
        string regularPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "segoeui.ttf");
        if (!File.Exists(emojiPath) || !File.Exists(regularPath))
        {
            return;
        }

        var emojiFace = new GlyphTypeface(new Uri("file:///" + emojiPath.Replace('\\', '/')));
        Assert.True(emojiFace.CharacterToGlyphMap.TryGetValue(0x1F600, out ushort grinningGid));
        Assert.True(emojiFace.CharacterToGlyphMap.TryGetValue(0x1F680, out ushort rocketGid));

        // Two surrogate-pair emoji clusters: clusterMap maps UTF-16 code units [0,1]->glyph 0, [2,3]->glyph 1.
        char[] emojiChars = "😀🚀".ToCharArray();
        var emojiRun = new GlyphRun(
            emojiFace,
            bidiLevel: 0,
            isSideways: false,
            renderingEmSize: 32.0,
            pixelsPerDip: 1.0f,
            glyphIndices: new[] { grinningGid, rocketGid },
            baselineOrigin: new Point(0, 32),
            advanceWidths: new[] { emojiFace.AdvanceWidths[grinningGid] * 32.0, emojiFace.AdvanceWidths[rocketGid] * 32.0 },
            glyphOffsets: null,
            characters: emojiChars,
            deviceFontName: null,
            clusterMap: new ushort[] { 0, 0, 1, 1 },
            caretStops: null,
            language: null);

        ColorGlyphRunDecomposeStatus status = emojiRun.TryTranslateColorGlyphRun(out ColorGlyphRunLayer[] layers);
        Assert.Equal(ColorGlyphRunDecomposeStatus.VectorLayers, status);
        Assert.NotNull(layers);
        Assert.True(layers.Length >= 6, $"Expected multiple stacked COLR layers across two emoji, got {layers.Length}.");

        var distinctColors = new HashSet<Color>();
        var collectedText = new List<string>();
        foreach (ColorGlyphRunLayer layer in layers)
        {
            Assert.NotNull(layer.GlyphRun);
            Assert.NotEmpty(layer.GlyphRun.GlyphIndices);
            if (!layer.UseForegroundBrush)
            {
                distinctColors.Add(layer.Color);
            }

            if (layer.GlyphRun.Characters is { Count: > 0 } chars)
            {
                collectedText.Add(new string(chars.ToArray()));
            }
        }

        Assert.True(distinctColors.Count >= 3, $"Expected >= 3 distinct palette colors, got {distinctColors.Count}.");
        string joined = string.Concat(collectedText);
        Assert.Equal("😀🚀", joined);

        // Non-color font should report NotColor without emitting layers.
        var regularFace = new GlyphTypeface(new Uri("file:///" + regularPath.Replace('\\', '/')));
        ushort hGid = regularFace.CharacterToGlyphMap['H'];
        var regularRun = new GlyphRun(
            regularFace,
            bidiLevel: 0,
            isSideways: false,
            renderingEmSize: 20.0,
            pixelsPerDip: 1.0f,
            glyphIndices: new[] { hGid },
            baselineOrigin: new Point(0, 20),
            advanceWidths: new[] { regularFace.AdvanceWidths[hGid] * 20.0 },
            glyphOffsets: null,
            characters: new[] { 'H' },
            deviceFontName: null,
            clusterMap: null,
            caretStops: null,
            language: null);

        Assert.Equal(ColorGlyphRunDecomposeStatus.NotColor, regularRun.TryTranslateColorGlyphRun(out ColorGlyphRunLayer[] regularLayers));
        Assert.Null(regularLayers);
    }

    [Fact]
    public void GlyphTypeface_InvalidSources_ThrowExpectedExceptions()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"wpf-dwf-invalid-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string missingPath = Path.Combine(tempDir, "missing.ttf");
            Assert.Throws<FileNotFoundException>(() => new GlyphTypeface(new Uri(missingPath)));

            string invalidPath = Path.Combine(tempDir, "invalid.ttf");
            File.WriteAllBytes(invalidPath, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 0x00, 0x01, 0x02, 0x03 });
            Assert.Throws<FileFormatException>(() => new GlyphTypeface(new Uri(invalidPath)));
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Theory]
    [InlineData(unchecked((int)0x88985000), typeof(FileFormatException))]       // DWRITE_E_FILEFORMAT
    [InlineData(unchecked((int)0x88985002), typeof(COMException))]              // DWRITE_E_NOFONT
    [InlineData(unchecked((int)0x88985003), typeof(FileNotFoundException))]     // DWRITE_E_FILENOTFOUND
    [InlineData(unchecked((int)0x88985004), typeof(UnauthorizedAccessException))] // DWRITE_E_FILEACCESS
    public void DirectWrite_ConvertHresultToException_MapsExpectedExceptionTypes(int hr, Type expectedExceptionType)
    {
        _ = Fonts.SystemFontFamilies;
        Assembly dwf = AppDomain.CurrentDomain
            .GetAssemblies()
            .First(a => string.Equals(a.GetName().Name, "DirectWriteForwarder", StringComparison.Ordinal));

        Type? utilType = dwf.GetType("MS.Internal.Text.TextInterface.Native.Util", throwOnError: false);
        Assert.NotNull(utilType);

        MethodInfo? convert = utilType.GetMethod(
            "ConvertHresultToException",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            types: new[] { typeof(int) },
            modifiers: null);
        Assert.NotNull(convert);

        TargetInvocationException tie = Assert.Throws<TargetInvocationException>(() => convert.Invoke(null, new object[] { hr }));
        Assert.IsType(expectedExceptionType, tie.InnerException);
    }

    private static ushort ReadBE16(byte[] buffer, int offset) =>
        (ushort)((buffer[offset] << 8) | buffer[offset + 1]);

    private static uint ReadBE32(byte[] buffer, int offset) =>
        ((uint)buffer[offset] << 24) |
        ((uint)buffer[offset + 1] << 16) |
        ((uint)buffer[offset + 2] << 8) |
        buffer[offset + 3];

    private sealed class SimpleTextRunProperties : TextRunProperties
    {
        private readonly Typeface _typeface;
        private readonly double _size;
        private readonly CultureInfo _culture;
        private readonly TextRunTypographyProperties? _typography;
        private readonly NumberSubstitution? _numberSubstitution;

        public SimpleTextRunProperties(
            Typeface typeface,
            double size,
            CultureInfo culture,
            TextRunTypographyProperties? typography,
            NumberSubstitution? numberSubstitution)
        {
            _typeface = typeface;
            _size = size;
            _culture = culture;
            _typography = typography;
            _numberSubstitution = numberSubstitution;
        }

        public override Typeface Typeface => _typeface;
        public override double FontRenderingEmSize => _size;
        public override double FontHintingEmSize => _size;
        public override TextDecorationCollection? TextDecorations => null;
        public override Brush ForegroundBrush => Brushes.Black;
        public override Brush? BackgroundBrush => null;
        public override CultureInfo CultureInfo => _culture;
        public override TextEffectCollection? TextEffects => null;
        public override TextRunTypographyProperties? TypographyProperties => _typography;
        public override NumberSubstitution? NumberSubstitution => _numberSubstitution;
    }

    private sealed class SimpleTextParagraphProperties : TextParagraphProperties
    {
        private readonly FlowDirection _flowDirection;
        private readonly TextRunProperties _defaultProps;

        public SimpleTextParagraphProperties(FlowDirection flowDirection, TextRunProperties defaultProps)
        {
            _flowDirection = flowDirection;
            _defaultProps = defaultProps;
        }

        public override FlowDirection FlowDirection => _flowDirection;
        public override TextAlignment TextAlignment => TextAlignment.Left;
        public override double LineHeight => 0;
        public override bool FirstLineInParagraph => true;
        public override TextRunProperties DefaultTextRunProperties => _defaultProps;
        public override TextWrapping TextWrapping => TextWrapping.NoWrap;
        public override TextMarkerProperties? TextMarkerProperties => null;
        public override double Indent => 0;
    }

    private sealed class SimpleTextSource : TextSource
    {
        private readonly string _text;
        private readonly TextRunProperties _props;

        public SimpleTextSource(string text, TextRunProperties props)
        {
            _text = text;
            _props = props;
        }

        public override TextRun GetTextRun(int textSourceCharacterIndex) =>
            textSourceCharacterIndex < _text.Length
                ? new TextCharacters(_text, textSourceCharacterIndex, _text.Length - textSourceCharacterIndex, _props)
                : new TextEndOfParagraph(1);

        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int textSourceCharacterIndexLimit) =>
            new(0, new CultureSpecificCharacterBufferRange(_props.CultureInfo, new CharacterBufferRange(string.Empty, 0, 0)));

        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int textSourceCharacterIndex) =>
            textSourceCharacterIndex;
    }

    private sealed class OpenTypeFeatureProperties : TextRunTypographyProperties
    {
        public override FontVariants Variants => FontVariants.Normal;
        public override FontCapitals Capitals => FontCapitals.SmallCaps;
        public override FontFraction Fraction => FontFraction.Normal;
        public override FontNumeralStyle NumeralStyle => FontNumeralStyle.OldStyle;
        public override FontNumeralAlignment NumeralAlignment => FontNumeralAlignment.Proportional;
        public override FontEastAsianWidths EastAsianWidths => FontEastAsianWidths.Normal;
        public override FontEastAsianLanguage EastAsianLanguage => FontEastAsianLanguage.Normal;
        public override bool StandardLigatures => true;
        public override bool ContextualLigatures => true;
        public override bool DiscretionaryLigatures => true;
        public override bool HistoricalLigatures => false;
        public override int AnnotationAlternates => 0;
        public override bool ContextualAlternates => true;
        public override bool HistoricalForms => false;
        public override bool Kerning => true;
        public override bool CapitalSpacing => true;
        public override bool CaseSensitiveForms => false;
        public override bool StylisticSet1 => false;
        public override bool StylisticSet2 => false;
        public override bool StylisticSet3 => false;
        public override bool StylisticSet4 => false;
        public override bool StylisticSet5 => false;
        public override bool StylisticSet6 => false;
        public override bool StylisticSet7 => false;
        public override bool StylisticSet8 => false;
        public override bool StylisticSet9 => false;
        public override bool StylisticSet10 => false;
        public override bool StylisticSet11 => false;
        public override bool StylisticSet12 => false;
        public override bool StylisticSet13 => false;
        public override bool StylisticSet14 => false;
        public override bool StylisticSet15 => false;
        public override bool StylisticSet16 => false;
        public override bool StylisticSet17 => false;
        public override bool StylisticSet18 => false;
        public override bool StylisticSet19 => false;
        public override bool StylisticSet20 => false;
        public override bool EastAsianExpertForms => false;
        public override bool SlashedZero => true;
        public override bool MathematicalGreek => false;
        public override int StandardSwashes => 0;
        public override int ContextualSwashes => 0;
        public override int StylisticAlternates => 0;
    }
}
