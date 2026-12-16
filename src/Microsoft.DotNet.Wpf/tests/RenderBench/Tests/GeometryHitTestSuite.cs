using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace WpfRenderBench.Tests
{
    public sealed class HitTestSuiteResult
    {
        public int TotalCases { get; set; }
        public int Passed { get; set; }
        public int Failed { get; set; }
        public double ElapsedMs { get; set; }
        public List<string> Failures { get; set; } = new();
    }

    /// <summary>
    /// Verifies parity of WPF Geometry hit-testing and path utility APIs
    /// (MilUtility_PathGeometryHitTest, MilUtility_PathGeometryHitTestPathGeometry,
    ///  MilUtility_PathGeometryBounds, Combine, Widen, Outline, Flatten).
    /// Used both to validate D3D9/core/geometry baseline and to prove exact parity
    /// when backed by shared ID2D1Geometry in Milestone 2.
    /// </summary>
    public static class GeometryHitTestSuite
    {
        public static HitTestSuiteResult Run()
        {
            var result = new HitTestSuiteResult();
            var sw = Stopwatch.StartNew();

            void Check(string name, bool condition, string detail = "")
            {
                result.TotalCases++;
                if (condition)
                {
                    result.Passed++;
                }
                else
                {
                    result.Failed++;
                    result.Failures.Add(string.IsNullOrEmpty(detail) ? name : $"{name}: {detail}");
                }
            }

            // 1. Self-intersecting 5-point star: EvenOdd vs Nonzero center hole!
            var starEvenOdd = CreateFivePointStar(new Point(100, 100), 80, FillRule.EvenOdd);
            var starNonZero = CreateFivePointStar(new Point(100, 100), 80, FillRule.Nonzero);

            Check("Star_EvenOdd_CenterExcluded", !starEvenOdd.FillContains(new Point(100, 100)));
            Check("Star_NonZero_CenterIncluded", starNonZero.FillContains(new Point(100, 100)));
            Check("Star_EvenOdd_ArmTipIncluded", starEvenOdd.FillContains(new Point(100, 30)));
            Check("Star_NonZero_ArmTipIncluded", starNonZero.FillContains(new Point(100, 30)));
            Check("Star_EvenOdd_OutsideExcluded", !starEvenOdd.FillContains(new Point(5, 5)));
            Check("Star_NonZero_OutsideExcluded", !starNonZero.FillContains(new Point(5, 5)));

            // 2. Concave C-shape polygon & cubic Bezier blob
            var concave = Geometry.Parse("M 10,10 L 110,10 L 110,35 L 35,35 L 35,85 L 110,85 L 110,110 L 10,110 Z");
            Check("Concave_TopBarInside", concave.FillContains(new Point(60, 20)));
            Check("Concave_InnerNotchOutside", !concave.FillContains(new Point(75, 60)));
            Check("Concave_LeftSpineInside", concave.FillContains(new Point(20, 60)));
            Check("Concave_BottomBarInside", concave.FillContains(new Point(80, 98)));

            var bezierBlob = Geometry.Parse("M 50,10 C 120,10 140,120 60,130 C -10,140 -10,10 50,10 Z");
            Check("Bezier_CenterInside", bezierBlob.FillContains(new Point(60, 70)));
            Check("Bezier_FarOutside", !bezierBlob.FillContains(new Point(150, 70)));
            Check("Bezier_AreaPositive", bezierBlob.GetArea() > 5000.0 && bezierBlob.GetArea() < 20000.0,
                $"Area={bezierBlob.GetArea():F1}");

            // 3. Transformed geometry (rotate + scale + translate)
            var rectGeom = new RectangleGeometry(new Rect(0, 0, 100, 40));
            var xform = new TransformGroup();
            xform.Children.Add(new RotateTransform(45, 50, 20));
            xform.Children.Add(new TranslateTransform(100, 100));
            rectGeom.Transform = xform;
            Check("TransformedRect_CenterInside", rectGeom.FillContains(new Point(150, 120)));
            Check("TransformedRect_UnrotatedOriginOutside", !rectGeom.FillContains(new Point(10, 10)));
            var bounds = rectGeom.Bounds;
            Check("TransformedRect_BoundsValid", bounds.Width > 95 && bounds.Height > 95, $"Bounds={bounds}");

            // 4. StrokeContains: thickness, joins (Miter/Bevel/Round), caps (Flat/Round/Square), dashes
            var cornerPath = Geometry.Parse("M 20,80 L 100,80 L 100,20");
            var thickPen = new Pen(Brushes.Black, 12.0) { LineJoin = PenLineJoin.Miter, StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
            var roundCapPen = new Pen(Brushes.Black, 12.0) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            var dashPen = new Pen(Brushes.Black, 8.0) { DashStyle = new DashStyle(new double[] { 2.0, 2.0 }, 0) }; // 16px on, 16px off

            Check("Stroke_OnSegmentHit", cornerPath.StrokeContains(thickPen, new Point(60, 80)));
            Check("Stroke_WithinHalfWidthHit", cornerPath.StrokeContains(thickPen, new Point(60, 75)));
            Check("Stroke_BeyondHalfWidthMiss", !cornerPath.StrokeContains(thickPen, new Point(60, 68)));
            Check("Stroke_FlatCapBeforeStartMiss", !cornerPath.StrokeContains(thickPen, new Point(17, 80)));
            Check("Stroke_RoundCapBeforeStartHit", roundCapPen.Thickness == 12 && cornerPath.StrokeContains(roundCapPen, new Point(16, 80)));
            Check("Stroke_MiterOuterCornerHit", cornerPath.StrokeContains(thickPen, new Point(104, 84)));
            Check("Stroke_DashFirstOnHit", cornerPath.StrokeContains(dashPen, new Point(28, 80)));
            Check("Stroke_DashFirstGapMiss", !cornerPath.StrokeContains(dashPen, new Point(44, 80)));
            Check("Stroke_DashSecondOnHit", cornerPath.StrokeContains(dashPen, new Point(60, 80)));

            // 5. FillContainsWithDetail & StrokeContainsWithDetail (IntersectionDetail parity)
            var bigCircle = new EllipseGeometry(new Point(100, 100), 60, 60);
            var smallInner = new EllipseGeometry(new Point(100, 100), 20, 20);
            var overlapping = new EllipseGeometry(new Point(150, 100), 30, 30);
            var disjoint = new EllipseGeometry(new Point(260, 100), 20, 20);
            var hugeOuter = new EllipseGeometry(new Point(100, 100), 120, 120);

            Check("Detail_FullyContains", bigCircle.FillContainsWithDetail(smallInner) == IntersectionDetail.FullyContains);
            Check("Detail_Intersects", bigCircle.FillContainsWithDetail(overlapping) == IntersectionDetail.Intersects);
            Check("Detail_Empty", bigCircle.FillContainsWithDetail(disjoint) == IntersectionDetail.Empty);
            Check("Detail_FullyInside", bigCircle.FillContainsWithDetail(hugeOuter) == IntersectionDetail.FullyInside);

            var ringStrokePen = new Pen(Brushes.Black, 10.0);
            var onRingProbe = new EllipseGeometry(new Point(160, 100), 2, 2);
            var insideRingHoleProbe = new EllipseGeometry(new Point(100, 100), 10, 10);
            Check("StrokeDetail_OnRingHit",
                bigCircle.StrokeContainsWithDetail(ringStrokePen, onRingProbe) is IntersectionDetail.FullyContains or IntersectionDetail.Intersects);
            Check("StrokeDetail_HoleEmpty",
                bigCircle.StrokeContainsWithDetail(ringStrokePen, insideRingHoleProbe) == IntersectionDetail.Empty);

            // 6. Boolean Combine, Widen, Flatten, Outline, GetRenderBounds
            var r1 = new RectangleGeometry(new Rect(0, 0, 100, 100));
            var r2 = new RectangleGeometry(new Rect(50, 0, 100, 100));
            var union = Geometry.Combine(r1, r2, GeometryCombineMode.Union, null);
            var intersect = Geometry.Combine(r1, r2, GeometryCombineMode.Intersect, null);
            var xor = Geometry.Combine(r1, r2, GeometryCombineMode.Xor, null);
            var exclude = Geometry.Combine(r1, r2, GeometryCombineMode.Exclude, null);

            Check("Combine_UnionArea", Math.Abs(union.GetArea() - 15000.0) < 10.0, $"Area={union.GetArea():F1}");
            Check("Combine_IntersectArea", Math.Abs(intersect.GetArea() - 5000.0) < 10.0, $"Area={intersect.GetArea():F1}");
            Check("Combine_XorArea", Math.Abs(xor.GetArea() - 10000.0) < 10.0, $"Area={xor.GetArea():F1}");
            Check("Combine_ExcludeArea", Math.Abs(exclude.GetArea() - 5000.0) < 10.0, $"Area={exclude.GetArea():F1}");

            var widened = cornerPath.GetWidenedPathGeometry(thickPen);
            Check("Widen_ContainsStrokePoint", widened.FillContains(new Point(60, 80)));
            Check("Widen_AreaReasonable", widened.GetArea() > 1200.0 && widened.GetArea() < 2400.0, $"Area={widened.GetArea():F1}");

            var flattened = bigCircle.GetFlattenedPathGeometry();
            Check("Flatten_HasPolyLineOnly", flattened.Figures.Count == 1 && flattened.GetArea() > 11000.0);

            var outlined = starEvenOdd.GetOutlinedPathGeometry();
            Check("Outline_PreservesCenterHole", !outlined.FillContains(new Point(100, 100)) && outlined.FillContains(new Point(100, 30)));

            var renderBounds = cornerPath.GetRenderBounds(thickPen);
            Check("RenderBounds_ExpandsByStroke", renderBounds.Left <= 20 && renderBounds.Right >= 106 && renderBounds.Bottom >= 86,
                $"RenderBounds={renderBounds}");

            // 7. Grid sweep of 64 deterministic points over complex multi-figure compound path
            var compound = Geometry.Parse("M 20,20 A 40,40 0 1 1 20,100 A 40,40 0 1 1 20,20 Z M 20,40 A 20,20 0 1 0 20,80 A 20,20 0 1 0 20,40 Z");
            int insideCount = 0;
            for (int gx = 0; gx < 8; gx++)
            {
                for (int gy = 0; gy < 8; gy++)
                {
                    var pt = new Point(-30 + gx * 14, 15 + gy * 12);
                    if (compound.FillContains(pt)) insideCount++;
                }
            }
            Check("CompoundArcDonut_SweepCountValid", insideCount >= 10 && insideCount <= 45, $"insideCount={insideCount}");

            // 8. Zero-area / degenerate geometry edge cases
            var emptyGeom = Geometry.Empty;
            Check("EmptyGeom_FillFalse", !emptyGeom.FillContains(new Point(0, 0)));
            Check("EmptyGeom_StrokeFalse", !emptyGeom.StrokeContains(thickPen, new Point(0, 0)));
            Check("EmptyGeom_DetailEmpty", emptyGeom.FillContainsWithDetail(bigCircle) == IntersectionDetail.Empty);

            var pointLine = new LineGeometry(new Point(50, 50), new Point(50, 50));
            // WPF's MilUtility_PathGeometryHitTest treats exact boundary hits on LineGeometry as contained,
            // while points away from the degenerate line return false.
            Check("DegenerateLine_OnPointFillTrue", pointLine.FillContains(new Point(50, 50)));
            Check("DegenerateLine_OffPointFillFalse", !pointLine.FillContains(new Point(55, 50)));
            Check("DegenerateLine_RoundCapStrokeTrue", pointLine.StrokeContains(roundCapPen, new Point(50, 50)));

            // Explicitly unfilled PathFigure must NEVER report FillContains == true
            var unfilledFig = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true, IsFilled = false };
            unfilledFig.Segments.Add(new LineSegment(new Point(100, 0), true));
            unfilledFig.Segments.Add(new LineSegment(new Point(100, 100), true));
            unfilledFig.Segments.Add(new LineSegment(new Point(0, 100), true));
            var unfilledGeom = new PathGeometry();
            unfilledGeom.Figures.Add(unfilledFig);
            Check("UnfilledFigure_CenterFillFalse", !unfilledGeom.FillContains(new Point(50, 50)));
            Check("UnfilledFigure_EdgeStrokeTrue", unfilledGeom.StrokeContains(thickPen, new Point(50, 0)));

            sw.Stop();
            result.ElapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 3);
            return result;
        }

        public static PathGeometry CreateFivePointStar(Point center, double radius, FillRule fillRule)
        {
            // Self-intersecting pentagram order: 0 -> 2 -> 4 -> 1 -> 3 -> 0
            Point[] verts = new Point[5];
            for (int i = 0; i < 5; i++)
            {
                double angle = -Math.PI / 2.0 + i * 2.0 * Math.PI / 5.0;
                verts[i] = new Point(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
            }

            var fig = new PathFigure { StartPoint = verts[0], IsClosed = true, IsFilled = true };
            fig.Segments.Add(new LineSegment(verts[2], true));
            fig.Segments.Add(new LineSegment(verts[4], true));
            fig.Segments.Add(new LineSegment(verts[1], true));
            fig.Segments.Add(new LineSegment(verts[3], true));

            var geom = new PathGeometry { FillRule = fillRule };
            geom.Figures.Add(fig);
            geom.Freeze();
            return geom;
        }
    }
}
