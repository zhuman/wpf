// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#include "precomp.hpp"
#include "D3D12DeviceManager.h"
#include "D3D12GeometryCache.h"

using Microsoft::WRL::ComPtr;

namespace
{
    constexpr uint64_t kFnvOffsetBasis = 14695981039346656037ULL;
    constexpr uint64_t kFnvPrime       = 1099511628211ULL;

    inline uint64_t HashBytes(const void *pData, size_t cbData, uint64_t seed = kFnvOffsetBasis)
    {
        const BYTE *p = static_cast<const BYTE *>(pData);
        uint64_t h = seed;
        size_t i = 0;
        for (; i + 8 <= cbData; i += 8)
        {
            uint64_t w = 0;
            memcpy(&w, p + i, sizeof(w));
            h ^= w;
            h *= kFnvPrime;
        }
        for (; i < cbData; ++i)
        {
            h ^= static_cast<uint64_t>(p[i]);
            h *= kFnvPrime;
        }
        return h;
    }

    struct BoundsAccum
    {
        float minX =  FLT_MAX;
        float minY =  FLT_MAX;
        float maxX = -FLT_MAX;
        float maxY = -FLT_MAX;
        bool valid = false;

        inline void Include(const D2D1_POINT_2F &pt)
        {
            if (std::isfinite(pt.x) && std::isfinite(pt.y))
            {
                if (pt.x < minX) minX = pt.x;
                if (pt.x > maxX) maxX = pt.x;
                if (pt.y < minY) minY = pt.y;
                if (pt.y > maxY) maxY = pt.y;
                valid = true;
            }
        }

        inline D2D1_RECT_F ToRect() const
        {
            return valid ? D2D1::RectF(minX, minY, maxX, maxY) : D2D1::RectF(0, 0, 0, 0);
        }
    };

    // Synchronous stack-allocated ID2D1SimplifiedGeometrySink used with Direct2D
    // Simplify(D2D1_GEOMETRY_SIMPLIFICATION_OPTION_LINES) and Widen() to capture
    // closed filled contours into a flat L1-friendly vertex array.
    class CFlattenPolylineSink final : public ID2D1SimplifiedGeometrySink
    {
    public:
        explicit CFlattenPolylineSink(CD3D12GeometryCache::FlattenedPolylines &target, bool defaultWinding)
            : m_target(target)
            , m_contourStart(0)
            , m_isHollow(false)
        {
            m_target.points.clear();
            m_target.contourOffsets.clear();
            m_target.contourOffsets.push_back(0);
            m_target.isWinding = defaultWinding;
        }

        STDMETHOD(QueryInterface)(REFIID riid, void **ppv) override
        {
            if (!ppv) return E_POINTER;
            if (riid == __uuidof(IUnknown) || riid == __uuidof(ID2D1SimplifiedGeometrySink))
            {
                *ppv = static_cast<ID2D1SimplifiedGeometrySink *>(this);
                return S_OK;
            }
            *ppv = nullptr;
            return E_NOINTERFACE;
        }
        STDMETHOD_(ULONG, AddRef)() override { return 1; }
        STDMETHOD_(ULONG, Release)() override { return 1; }

        STDMETHOD_(void, SetFillMode)(D2D1_FILL_MODE fillMode) override
        {
            m_target.isWinding = (fillMode == D2D1_FILL_MODE_WINDING);
        }

        STDMETHOD_(void, SetSegmentFlags)(D2D1_PATH_SEGMENT) override {}

        STDMETHOD_(void, BeginFigure)(D2D1_POINT_2F startPoint, D2D1_FIGURE_BEGIN figureBegin) override
        {
            m_isHollow = (figureBegin == D2D1_FIGURE_BEGIN_HOLLOW);
            m_contourStart = static_cast<uint32_t>(m_target.points.size());
            if (!m_isHollow)
            {
                m_target.points.push_back(startPoint);
            }
        }

        STDMETHOD_(void, AddLines)(const D2D1_POINT_2F *points, UINT32 pointsCount) override
        {
            if (!m_isHollow && points && pointsCount > 0)
            {
                m_target.points.insert(m_target.points.end(), points, points + pointsCount);
            }
        }

        STDMETHOD_(void, AddBeziers)(const D2D1_BEZIER_SEGMENT *beziers, UINT32 beziersCount) override
        {
            if (!m_isHollow && beziers && beziersCount > 0)
            {
                for (UINT32 i = 0; i < beziersCount; ++i)
                {
                    m_target.points.push_back(beziers[i].point3);
                }
            }
        }

        STDMETHOD_(void, EndFigure)(D2D1_FIGURE_END) override
        {
            if (!m_isHollow)
            {
                size_t curSize = m_target.points.size();
                if (curSize > m_contourStart)
                {
                    // Fill/widened contours are always implicitly closed for fill hit-testing
                    if (curSize > static_cast<size_t>(m_contourStart) + 1)
                    {
                        const D2D1_POINT_2F &first = m_target.points[m_contourStart];
                        const D2D1_POINT_2F &last  = m_target.points.back();
                        if (first.x != last.x || first.y != last.y)
                        {
                            m_target.points.push_back(first);
                        }
                    }
                    m_target.contourOffsets.push_back(static_cast<uint32_t>(m_target.points.size()));
                }
            }
            m_isHollow = false;
        }

        STDMETHOD(Close)() override { return S_OK; }

    private:
        CD3D12GeometryCache::FlattenedPolylines &m_target;
        uint32_t m_contourStart;
        bool m_isHollow;
    };

    inline BOOL HitTestFlattenedPolylines(
        const CD3D12GeometryCache::FlattenedPolylines &poly,
        const D2D1_POINT_2F &hitPt,
        const D2D1_MATRIX_3X2_F *pMat,
        FLOAT margin)
    {
        const size_t contourCount = poly.contourOffsets.size() > 0 ? poly.contourOffsets.size() - 1 : 0;
        if (contourCount == 0)
        {
            return FALSE;
        }

        const double hx = static_cast<double>(hitPt.x);
        const double hy = static_cast<double>(hitPt.y);
        const double marginSq = static_cast<double>(margin) * static_cast<double>(margin);
        const D2D1_POINT_2F *pts = poly.points.data();

        int winding = 0;

        if (!pMat)
        {
            for (size_t c = 0; c < contourCount; ++c)
            {
                uint32_t start = poly.contourOffsets[c];
                uint32_t end   = poly.contourOffsets[c + 1];
                if (start >= end) continue;

                double x0 = static_cast<double>(pts[start].x);
                double y0 = static_cast<double>(pts[start].y);

                if (start + 1 == end)
                {
                    double px = hx - x0, py = hy - y0;
                    if (px * px + py * py <= marginSq) return TRUE;
                    continue;
                }

                for (uint32_t i = start + 1; i < end; ++i)
                {
                    double x1 = static_cast<double>(pts[i].x);
                    double y1 = static_cast<double>(pts[i].y);

                    double dx = x1 - x0;
                    double dy = y1 - y0;
                    double px = hx - x0;
                    double py = hy - y0;

                    // Fast per-segment bbox filter before squared distance check
                    double segMinX = (x0 < x1 ? x0 : x1) - margin;
                    double segMaxX = (x0 > x1 ? x0 : x1) + margin;
                    double segMinY = (y0 < y1 ? y0 : y1) - margin;
                    double segMaxY = (y0 > y1 ? y0 : y1) + margin;
                    if (hx >= segMinX && hx <= segMaxX && hy >= segMinY && hy <= segMaxY)
                    {
                        double lenSq = dx * dx + dy * dy;
                        double distSq;
                        if (lenSq > 0.0)
                        {
                            double t = (px * dx + py * dy) / lenSq;
                            if (t < 0.0) t = 0.0;
                            else if (t > 1.0) t = 1.0;
                            double cx = px - t * dx;
                            double cy = py - t * dy;
                            distSq = cx * cx + cy * cy;
                        }
                        else
                        {
                            distSq = px * px + py * py;
                        }
                        if (distSq <= marginSq)
                        {
                            return TRUE;
                        }
                    }

                    // Half-open Y ray-crossing winding test
                    if (y0 <= hy)
                    {
                        if (y1 > hy && (dx * py - px * dy) > 0.0)
                        {
                            ++winding;
                        }
                    }
                    else
                    {
                        if (y1 <= hy && (dx * py - px * dy) < 0.0)
                        {
                            --winding;
                        }
                    }

                    x0 = x1;
                    y0 = y1;
                }
            }
        }
        else
        {
            const double m11 = pMat->_11, m12 = pMat->_12;
            const double m21 = pMat->_21, m22 = pMat->_22;
            const double m31 = pMat->_31, m32 = pMat->_32;

            for (size_t c = 0; c < contourCount; ++c)
            {
                uint32_t start = poly.contourOffsets[c];
                uint32_t end   = poly.contourOffsets[c + 1];
                if (start >= end) continue;

                double x0 = pts[start].x * m11 + pts[start].y * m21 + m31;
                double y0 = pts[start].x * m12 + pts[start].y * m22 + m32;

                if (start + 1 == end)
                {
                    double px = hx - x0, py = hy - y0;
                    if (px * px + py * py <= marginSq) return TRUE;
                    continue;
                }

                for (uint32_t i = start + 1; i < end; ++i)
                {
                    double x1 = pts[i].x * m11 + pts[i].y * m21 + m31;
                    double y1 = pts[i].x * m12 + pts[i].y * m22 + m32;

                    double dx = x1 - x0;
                    double dy = y1 - y0;
                    double px = hx - x0;
                    double py = hy - y0;

                    double segMinX = (x0 < x1 ? x0 : x1) - margin;
                    double segMaxX = (x0 > x1 ? x0 : x1) + margin;
                    double segMinY = (y0 < y1 ? y0 : y1) - margin;
                    double segMaxY = (y0 > y1 ? y0 : y1) + margin;
                    if (hx >= segMinX && hx <= segMaxX && hy >= segMinY && hy <= segMaxY)
                    {
                        double lenSq = dx * dx + dy * dy;
                        double distSq;
                        if (lenSq > 0.0)
                        {
                            double t = (px * dx + py * dy) / lenSq;
                            if (t < 0.0) t = 0.0;
                            else if (t > 1.0) t = 1.0;
                            double cx = px - t * dx;
                            double cy = py - t * dy;
                            distSq = cx * cx + cy * cy;
                        }
                        else
                        {
                            distSq = px * px + py * py;
                        }
                        if (distSq <= marginSq)
                        {
                            return TRUE;
                        }
                    }

                    if (y0 <= hy)
                    {
                        if (y1 > hy && (dx * py - px * dy) > 0.0)
                        {
                            ++winding;
                        }
                    }
                    else
                    {
                        if (y1 <= hy && (dx * py - px * dy) < 0.0)
                        {
                            --winding;
                        }
                    }

                    x0 = x1;
                    y0 = y1;
                }
            }
        }

        return poly.isWinding ? (winding != 0 ? TRUE : FALSE) : ((winding & 1) != 0 ? TRUE : FALSE);
    }

    inline bool IsPureTranslation(const D2D1_MATRIX_3X2_F &m)
    {
        return m._11 == 1.0f && m._12 == 0.0f && m._21 == 0.0f && m._22 == 1.0f;
    }

    inline uint32_t FloatToBits(float v)
    {
        // Canonicalize -0.0f to +0.0f so equivalent coordinates share cache entries
        if (v == 0.0f) v = 0.0f;
        uint32_t bits = 0;
        memcpy(&bits, &v, sizeof(bits));
        return bits;
    }

    inline void AppendU32(std::vector<BYTE> &buf, uint32_t v)
    {
        const BYTE *p = reinterpret_cast<const BYTE *>(&v);
        buf.insert(buf.end(), p, p + sizeof(v));
    }

    inline void AppendPoint(std::vector<BYTE> &buf, const D2D1_POINT_2F &pt)
    {
        AppendU32(buf, FloatToBits(pt.x));
        AppendU32(buf, FloatToBits(pt.y));
    }

    inline D2D1_POINT_2F SnapPointToWorld(
        const MilPoint2F &pt,
        const D2D1_MATRIX_3X2_F *pWorldToDevice,
        const D2D1_MATRIX_3X2_F *pDeviceToWorld,
        CSnappingFrame *pSnapping)
    {
        if (!pSnapping || !pWorldToDevice || !pDeviceToWorld)
        {
            return D2D1::Point2F(pt.X, pt.Y);
        }

        MilPoint2F dev = {
            pt.X * pWorldToDevice->m11 + pt.Y * pWorldToDevice->m21 + pWorldToDevice->dx,
            pt.X * pWorldToDevice->m12 + pt.Y * pWorldToDevice->m22 + pWorldToDevice->dy
        };
        pSnapping->SnapPoint(dev);
        return D2D1::Point2F(
            dev.X * pDeviceToWorld->m11 + dev.Y * pDeviceToWorld->m21 + pDeviceToWorld->dx,
            dev.X * pDeviceToWorld->m12 + dev.Y * pDeviceToWorld->m22 + pDeviceToWorld->dy);
    }

    inline D2D1_CAP_STYLE PenCapToD2D(MilPenCap::Enum cap)
    {
        switch (cap)
        {
        case MilPenCap::Square:   return D2D1_CAP_STYLE_SQUARE;
        case MilPenCap::Round:    return D2D1_CAP_STYLE_ROUND;
        case MilPenCap::Triangle: return D2D1_CAP_STYLE_TRIANGLE;
        case MilPenCap::Flat:
        default:                  return D2D1_CAP_STYLE_FLAT;
        }
    }

    inline D2D1_LINE_JOIN LineJoinToD2D(MilLineJoin::Enum join)
    {
        switch (join)
        {
        case MilLineJoin::Bevel: return D2D1_LINE_JOIN_BEVEL;
        case MilLineJoin::Round: return D2D1_LINE_JOIN_ROUND;
        case MilLineJoin::Miter:
        default:                 return D2D1_LINE_JOIN_MITER;
        }
    }

    inline bool IsValidBounds(const D2D1_RECT_F &rc)
    {
        return rc.left <= rc.right &&
               rc.top <= rc.bottom &&
               std::isfinite(rc.left) &&
               std::isfinite(rc.right) &&
               std::isfinite(rc.top) &&
               std::isfinite(rc.bottom);
    }

    inline bool Matrix3x2DToD2D(
        const MilMatrix3x2D *pMat,
        D2D1_MATRIX_3X2_F &outMat,
        bool &fIsIdentity)
    {
        if (!pMat)
        {
            outMat = D2D1::Matrix3x2F::Identity();
            fIsIdentity = true;
            return true;
        }

        if (!std::isfinite(pMat->S_11) || !std::isfinite(pMat->S_12) ||
            !std::isfinite(pMat->S_21) || !std::isfinite(pMat->S_22) ||
            !std::isfinite(pMat->DX)   || !std::isfinite(pMat->DY))
        {
            return false;
        }

        outMat = D2D1::Matrix3x2F(
            static_cast<FLOAT>(pMat->S_11), static_cast<FLOAT>(pMat->S_12),
            static_cast<FLOAT>(pMat->S_21), static_cast<FLOAT>(pMat->S_22),
            static_cast<FLOAT>(pMat->DX),   static_cast<FLOAT>(pMat->DY));

        fIsIdentity =
            outMat._11 == 1.0f && outMat._12 == 0.0f &&
            outMat._21 == 0.0f && outMat._22 == 1.0f &&
            outMat._31 == 0.0f && outMat._32 == 0.0f;
        return true;
    }

    inline D2D1_RECT_F TransformBounds(const D2D1_RECT_F &rc, const D2D1_MATRIX_3X2_F &m, bool fIsIdentity)
    {
        if (fIsIdentity)
        {
            return rc;
        }

        const float xs[4] = { rc.left, rc.right, rc.right, rc.left };
        const float ys[4] = { rc.top,  rc.top,   rc.bottom, rc.bottom };

        float minX =  FLT_MAX, minY =  FLT_MAX;
        float maxX = -FLT_MAX, maxY = -FLT_MAX;
        for (int i = 0; i < 4; ++i)
        {
            float tx = xs[i] * m._11 + ys[i] * m._21 + m._31;
            float ty = xs[i] * m._12 + ys[i] * m._22 + m._32;
            if (tx < minX) minX = tx;
            if (tx > maxX) maxX = tx;
            if (ty < minY) minY = ty;
            if (ty > maxY) maxY = ty;
        }
        return D2D1::RectF(minX, minY, maxX, maxY);
    }

    inline bool InvertMatrix3x2(const D2D1_MATRIX_3X2_F &m, D2D1_MATRIX_3X2_F &inv)
    {
        double det = static_cast<double>(m._11) * m._22 - static_cast<double>(m._12) * m._21;
        if (fabs(det) < 1e-12)
        {
            return false;
        }
        double invDet = 1.0 / det;
        inv._11 = static_cast<FLOAT>( m._22 * invDet);
        inv._12 = static_cast<FLOAT>(-m._12 * invDet);
        inv._21 = static_cast<FLOAT>(-m._21 * invDet);
        inv._22 = static_cast<FLOAT>( m._11 * invDet);
        inv._31 = static_cast<FLOAT>((static_cast<double>(m._21) * m._32 - static_cast<double>(m._22) * m._31) * invDet);
        inv._32 = static_cast<FLOAT>((static_cast<double>(m._12) * m._31 - static_cast<double>(m._11) * m._32) * invDet);
        return true;
    }

    inline D2D1_MATRIX_3X2_F MultiplyMatrix3x2(const D2D1_MATRIX_3X2_F &a, const D2D1_MATRIX_3X2_F &b)
    {
        D2D1_MATRIX_3X2_F r;
        r._11 = a._11 * b._11 + a._12 * b._21;
        r._12 = a._11 * b._12 + a._12 * b._22;
        r._21 = a._21 * b._11 + a._22 * b._21;
        r._22 = a._21 * b._12 + a._22 * b._22;
        r._31 = a._31 * b._11 + a._32 * b._21 + b._31;
        r._32 = a._31 * b._12 + a._32 * b._22 + b._32;
        return r;
    }

    inline double ComputeAbsoluteTolerance(double rTolerance, bool fRelative, const D2D1_RECT_F &bounds)
    {
        constexpr double kFuzzDouble = 1e-6;
        double w = static_cast<double>(bounds.right) - static_cast<double>(bounds.left);
        double h = static_cast<double>(bounds.bottom) - static_cast<double>(bounds.top);
        double extent = std::max<double>(0.0, std::max<double>(w, h));
        if (fRelative)
        {
            return std::max<double>(rTolerance, kFuzzDouble) * extent;
        }
        return std::max<double>(rTolerance, extent * kFuzzDouble);
    }

    // Build an ID2D1PathGeometry from any IShapeData while accumulating exact conservative
    // control-point bounding boxes (works for hollow figures and degenerate lines, unlike
    // ID2D1Geometry::GetBounds which omits D2D1_FIGURE_BEGIN_HOLLOW figures).
    HRESULT BuildD2DPathGeometryFromShape(
        ID2D1Factory1 *pFactory,
        const IShapeData *pShape,
        const D2D1_MATRIX_3X2_F *pWorldToDevice,
        const D2D1_MATRIX_3X2_F *pDeviceToWorld,
        CSnappingFrame *pSnapping,
        bool fFillOnlyMode,
        ComPtr<ID2D1PathGeometry> &spOutGeom,
        bool &fOutHasHollows,
        bool &fOutHasGaps,
        UINT &uOutFillableFigureCount,
        BoundsAccum *pOutAllBounds = nullptr,
        BoundsAccum *pOutFillBounds = nullptr,
        UINT32 *pOutSegmentCount = nullptr,
        UINT32 *pOutCurveCount = nullptr)
    {
        fOutHasHollows = false;
        fOutHasGaps = false;
        uOutFillableFigureCount = 0;
        if (pOutSegmentCount) *pOutSegmentCount = 0;
        if (pOutCurveCount) *pOutCurveCount = 0;

        HRESULT hr = pFactory->CreatePathGeometry(&spOutGeom);
        if (FAILED(hr))
        {
            return hr;
        }

        ComPtr<ID2D1GeometrySink> spSink;
        hr = spOutGeom->Open(&spSink);
        if (FAILED(hr))
        {
            return hr;
        }

        spSink->SetFillMode(
            (pShape->GetFillMode() == MilFillMode::Winding)
                ? D2D1_FILL_MODE_WINDING
                : D2D1_FILL_MODE_ALTERNATE);

        UINT figureCount = pShape->GetFigureCount();
        for (UINT i = 0; i < figureCount; ++i)
        {
            const IFigureData &fig = pShape->GetFigure(i);
            if (fig.IsEmpty())
            {
                continue;
            }

            bool fFillable = fig.IsFillable();
            if (!fFillable)
            {
                fOutHasHollows = true;
                if (fFillOnlyMode)
                {
                    continue;
                }
            }
            else
            {
                ++uOutFillableFigureCount;
            }

            bool fHasGaps = fig.HasGaps();
            if (fHasGaps)
            {
                fOutHasGaps = true;
            }

            const MilPoint2F &ptStart = fig.GetStartPoint();
            D2D1_POINT_2F startPt = SnapPointToWorld(ptStart, pWorldToDevice, pDeviceToWorld, pSnapping);
            if (pOutAllBounds) pOutAllBounds->Include(startPt);
            if (pOutFillBounds && fFillable) pOutFillBounds->Include(startPt);

            spSink->BeginFigure(
                startPt,
                fFillable ? D2D1_FIGURE_BEGIN_FILLED : D2D1_FIGURE_BEGIN_HOLLOW);

            if (fig.SetToFirstSegment())
            {
                do
                {
                    D2D1_PATH_SEGMENT segFlags = D2D1_PATH_SEGMENT_NONE;
                    if (!fFillOnlyMode && fHasGaps && fig.IsAtAGap())
                    {
                        segFlags = static_cast<D2D1_PATH_SEGMENT>(segFlags | D2D1_PATH_SEGMENT_FORCE_UNSTROKED);
                    }
                    if (fig.IsAtASmoothJoin())
                    {
                        segFlags = static_cast<D2D1_PATH_SEGMENT>(segFlags | D2D1_PATH_SEGMENT_FORCE_ROUND_LINE_JOIN);
                    }
                    spSink->SetSegmentFlags(segFlags);

                    BYTE bType = 0;
                    const MilPoint2F *pts = nullptr;
                    fig.GetCurrentSegment(bType, pts);

                    if (bType == MilCoreSeg::TypeLine)
                    {
                        D2D1_POINT_2F p0 = SnapPointToWorld(pts[0], pWorldToDevice, pDeviceToWorld, pSnapping);
                        if (pOutAllBounds) pOutAllBounds->Include(p0);
                        if (pOutFillBounds && fFillable) pOutFillBounds->Include(p0);
                        if (pOutSegmentCount) ++(*pOutSegmentCount);
                        spSink->AddLine(p0);
                    }
                    else if (bType == MilCoreSeg::TypeBezier)
                    {
                        D2D1_POINT_2F p0 = SnapPointToWorld(pts[0], pWorldToDevice, pDeviceToWorld, pSnapping);
                        D2D1_POINT_2F p1 = SnapPointToWorld(pts[1], pWorldToDevice, pDeviceToWorld, pSnapping);
                        D2D1_POINT_2F p2 = SnapPointToWorld(pts[2], pWorldToDevice, pDeviceToWorld, pSnapping);
                        if (pOutAllBounds)
                        {
                            pOutAllBounds->Include(p0);
                            pOutAllBounds->Include(p1);
                            pOutAllBounds->Include(p2);
                        }
                        if (pOutFillBounds && fFillable)
                        {
                            pOutFillBounds->Include(p0);
                            pOutFillBounds->Include(p1);
                            pOutFillBounds->Include(p2);
                        }
                        if (pOutSegmentCount) ++(*pOutSegmentCount);
                        if (pOutCurveCount) ++(*pOutCurveCount);
                        spSink->AddBezier(D2D1::BezierSegment(p0, p1, p2));
                    }
                }
                while (fig.SetToNextSegment());
            }

            spSink->EndFigure(fig.IsClosed() ? D2D1_FIGURE_END_CLOSED : D2D1_FIGURE_END_OPEN);
        }

        return spSink->Close();
    }

    // Serialize any IShapeData into a compact canonical byte stream for Key B content hashing.
    void SerializeShapeKey(
        const IShapeData *pShape,
        const D2D1_MATRIX_3X2_F *pWorldToDevice,
        const D2D1_MATRIX_3X2_F *pDeviceToWorld,
        CSnappingFrame *pSnapping,
        std::vector<BYTE> &outKey)
    {
        outKey.clear();
        UINT figureCount = pShape->GetFigureCount();
        AppendU32(outKey, static_cast<uint32_t>(pShape->GetFillMode()));
        AppendU32(outKey, figureCount);

        for (UINT i = 0; i < figureCount; ++i)
        {
            const IFigureData &fig = pShape->GetFigure(i);
            if (fig.IsEmpty())
            {
                AppendU32(outKey, 0xE0000000u);
                continue;
            }

            uint32_t figFlags =
                (fig.IsFillable() ? 1u : 0u) |
                (fig.IsClosed()   ? 2u : 0u) |
                (fig.HasGaps()    ? 4u : 0u);
            AppendU32(outKey, figFlags);
            AppendPoint(outKey, SnapPointToWorld(fig.GetStartPoint(), pWorldToDevice, pDeviceToWorld, pSnapping));

            bool fHasGaps = fig.HasGaps();
            if (fig.SetToFirstSegment())
            {
                do
                {
                    BYTE bType = 0;
                    const MilPoint2F *pts = nullptr;
                    fig.GetCurrentSegment(bType, pts);

                    uint32_t segHeader =
                        static_cast<uint32_t>(bType) |
                        ((fHasGaps && fig.IsAtAGap()) ? 0x100u : 0u) |
                        (fig.IsAtASmoothJoin()        ? 0x200u : 0u);
                    AppendU32(outKey, segHeader);

                    if (bType == MilCoreSeg::TypeLine)
                    {
                        AppendPoint(outKey, SnapPointToWorld(pts[0], pWorldToDevice, pDeviceToWorld, pSnapping));
                    }
                    else if (bType == MilCoreSeg::TypeBezier)
                    {
                        AppendPoint(outKey, SnapPointToWorld(pts[0], pWorldToDevice, pDeviceToWorld, pSnapping));
                        AppendPoint(outKey, SnapPointToWorld(pts[1], pWorldToDevice, pDeviceToWorld, pSnapping));
                        AppendPoint(outKey, SnapPointToWorld(pts[2], pWorldToDevice, pDeviceToWorld, pSnapping));
                    }
                }
                while (fig.SetToNextSegment());
            }

            AppendU32(outKey, 0xFFFFFFFFu); // figure terminator
        }
    }
}

CD3D12GeometryCache &CD3D12GeometryCache::GetInstance()
{
    static CD3D12GeometryCache s_instance;
    return s_instance;
}

CD3D12GeometryCache::CD3D12GeometryCache()
    : m_clock(1)
{
    InitializeSRWLock(&m_geomLock);
    InitializeSRWLock(&m_styleLock);
}

CD3D12GeometryCache::~CD3D12GeometryCache()
{
    // Avoid touching COM factories under OS loader lock during process exit;
    // explicit teardown runs via Clear() from D3D12ShutdownBackend().
}

void CD3D12GeometryCache::Clear()
{
    AcquireSRWLockExclusive(&m_geomLock);
    m_geomCache.clear();
    ReleaseSRWLockExclusive(&m_geomLock);

    AcquireSRWLockExclusive(&m_styleLock);
    m_styleCache.clear();
    m_spRoundBoundaryStyle.Reset();
    ReleaseSRWLockExclusive(&m_styleLock);
}

void CD3D12GeometryCache::EvictOldestGeometryLocked()
{
    if (m_geomCache.empty())
    {
        return;
    }

    // Batch-evict the oldest 25% so overflow eviction stays amortized O(1).
    size_t evictCount = std::max<size_t>(1u, m_geomCache.size() / 4u);
    std::vector<std::pair<uint64_t, decltype(m_geomCache)::iterator>> entries;
    entries.reserve(m_geomCache.size());
    for (auto it = m_geomCache.begin(); it != m_geomCache.end(); ++it)
    {
        entries.emplace_back(it->second->lastUsed.load(std::memory_order_relaxed), it);
    }

    auto split = entries.begin() + evictCount;
    std::nth_element(
        entries.begin(),
        split,
        entries.end(),
        [](const auto &a, const auto &b) { return a.first < b.first; });

    for (auto it = entries.begin(); it != split; ++it)
    {
        m_geomCache.erase(it->second);
    }
}

void CD3D12GeometryCache::EvictOldestStrokeStyleLocked()
{
    if (m_styleCache.empty())
    {
        return;
    }

    auto oldestIt = m_styleCache.begin();
    uint64_t oldestTick = oldestIt->second->lastUsed.load(std::memory_order_relaxed);
    for (auto it = std::next(oldestIt); it != m_styleCache.end(); ++it)
    {
        uint64_t t = it->second->lastUsed.load(std::memory_order_relaxed);
        if (t < oldestTick)
        {
            oldestTick = t;
            oldestIt = it;
        }
    }
    m_styleCache.erase(oldestIt);
}

HRESULT CD3D12GeometryCache::GetOrCreateFromMilPathGeometry(
    const MilPathGeometry *pPathData,
    UINT32 nSize,
    MilFillMode::Enum fillRule,
    GeometryEntry &outEntry)
{
    if (!pPathData || nSize < sizeof(MilPathGeometry))
    {
        return E_INVALIDARG;
    }

    uint32_t modeTag = static_cast<uint32_t>(fillRule) | 0x80000000u; // bit 31 = raw MilPathGeometry
    uint64_t hash = HashBytes(&modeTag, sizeof(modeTag));
    hash = HashBytes(pPathData, nSize, hash);

    // Fast path: concurrent shared-lock lookup
    AcquireSRWLockShared(&m_geomLock);
    auto range = m_geomCache.equal_range(hash);
    for (auto it = range.first; it != range.second; ++it)
    {
        const CachedGeometryNode *pNode = it->second.get();
        if (pNode->isRawMilPath &&
            pNode->fillMode == fillRule &&
            pNode->keyBytes.size() == nSize &&
            memcmp(pNode->keyBytes.data(), pPathData, nSize) == 0)
        {
            outEntry = pNode->entry;
            if (m_geomCache.size() >= kMaxGeometryEntries / 2)
            {
                pNode->lastUsed.store(m_clock.fetch_add(1, std::memory_order_relaxed), std::memory_order_relaxed);
            }
            ReleaseSRWLockShared(&m_geomLock);
            return S_OK;
        }
    }
    ReleaseSRWLockShared(&m_geomLock);

    // Cache miss: build untransformed ID2D1PathGeometry outside the lock
    ComPtr<ID2D1Factory1> spFactory = CD3D12DeviceManager::GetInstance().GetOrCreateD2DFactory();
    if (!spFactory)
    {
        return E_UNEXPECTED;
    }

    PathGeometryData pathWrapper(
        const_cast<MilPathGeometry *>(pPathData),
        nSize,
        fillRule,
        nullptr);

    GeometryEntry built = {};
    built.keyHash = hash;
    UINT fillableCount = 0;
    BoundsAccum allBounds;
    BoundsAccum fillBounds;
    HRESULT hr = BuildD2DPathGeometryFromShape(
        spFactory.Get(),
        &pathWrapper,
        nullptr,
        nullptr,
        nullptr,
        /*fFillOnlyMode*/ false,
        built.spGeometry,
        built.hasHollows,
        built.hasGaps,
        fillableCount,
        &allBounds,
        &fillBounds,
        &built.complexity.segmentCount,
        &built.complexity.curveCount);
    if (FAILED(hr))
    {
        return hr;
    }

    built.localBounds = allBounds.ToRect();
    built.hasBounds   = allBounds.valid;
    built.complexity.localExtent = allBounds.valid
        ? std::max<FLOAT>(0.0f, std::max<FLOAT>(built.localBounds.right - built.localBounds.left, built.localBounds.bottom - built.localBounds.top))
        : 0.0f;
    built.fillBounds  = fillBounds.ToRect();
    built.hasFillBounds = (fillableCount > 0) && fillBounds.valid;

    if (built.hasFillBounds && (built.hasHollows || built.hasGaps))
    {
        bool dummyH = false, dummyG = false;
        UINT dummyF = 0;
        hr = BuildD2DPathGeometryFromShape(
            spFactory.Get(),
            &pathWrapper,
            nullptr,
            nullptr,
            nullptr,
            /*fFillOnlyMode*/ true,
            built.spFillOnlyGeometry,
            dummyH,
            dummyG,
            dummyF);
        if (FAILED(hr))
        {
            return hr;
        }
    }

    auto pNewNode = std::make_unique<CachedGeometryNode>();
    pNewNode->hash = hash;
    pNewNode->isRawMilPath = true;
    pNewNode->fillMode = fillRule;
    pNewNode->keyBytes.resize(nSize);
    memcpy(pNewNode->keyBytes.data(), pPathData, nSize);
    pNewNode->entry = built;
    pNewNode->lastUsed.store(m_clock.fetch_add(1, std::memory_order_relaxed), std::memory_order_relaxed);

    AcquireSRWLockExclusive(&m_geomLock);
    // Deduplicate in case another thread raced on the same miss
    bool alreadyPresent = false;
    auto exRange = m_geomCache.equal_range(hash);
    for (auto it = exRange.first; it != exRange.second; ++it)
    {
        const CachedGeometryNode *pNode = it->second.get();
        if (pNode->isRawMilPath &&
            pNode->fillMode == fillRule &&
            pNode->keyBytes.size() == nSize &&
            memcmp(pNode->keyBytes.data(), pPathData, nSize) == 0)
        {
            outEntry = pNode->entry;
            alreadyPresent = true;
            break;
        }
    }
    if (!alreadyPresent)
    {
        if (m_geomCache.size() >= kMaxGeometryEntries)
        {
            EvictOldestGeometryLocked();
        }
        outEntry = built;
        m_geomCache.emplace(hash, std::move(pNewNode));
    }
    ReleaseSRWLockExclusive(&m_geomLock);
    return S_OK;
}

HRESULT CD3D12GeometryCache::EnsureFillPolylines(
    const MilPathGeometry *pPathData,
    UINT32 nSize,
    MilFillMode::Enum fillRule,
    GeometryEntry &inOutEntry)
{
    if (inOutEntry.spFillPolylines)
    {
        return S_OK;
    }

    ID2D1PathGeometry *pFillGeom = inOutEntry.spFillOnlyGeometry
        ? inOutEntry.spFillOnlyGeometry.Get()
        : inOutEntry.spGeometry.Get();
    if (!pFillGeom)
    {
        return E_UNEXPECTED;
    }

    auto spBuilt = std::make_shared<FlattenedPolylines>();
    spBuilt->flattenTol = kFastFlattenTol;
    CFlattenPolylineSink sink(*spBuilt, fillRule == MilFillMode::Winding);
    HRESULT hr = pFillGeom->Simplify(
        D2D1_GEOMETRY_SIMPLIFICATION_OPTION_LINES,
        nullptr,
        kFastFlattenTol,
        &sink);
    if (FAILED(hr))
    {
        return hr;
    }

    std::shared_ptr<const FlattenedPolylines> spConst = spBuilt;
    AcquireSRWLockExclusive(&m_geomLock);
    auto range = m_geomCache.equal_range(inOutEntry.keyHash);
    for (auto it = range.first; it != range.second; ++it)
    {
        CachedGeometryNode *pNode = it->second.get();
        if (pNode->isRawMilPath &&
            pNode->fillMode == fillRule &&
            pNode->keyBytes.size() == nSize &&
            memcmp(pNode->keyBytes.data(), pPathData, nSize) == 0)
        {
            if (!pNode->entry.spFillPolylines)
            {
                pNode->entry.spFillPolylines = spConst;
            }
            inOutEntry.spFillPolylines = pNode->entry.spFillPolylines;
            ReleaseSRWLockExclusive(&m_geomLock);
            return S_OK;
        }
    }
    ReleaseSRWLockExclusive(&m_geomLock);
    inOutEntry.spFillPolylines = spConst;
    return S_OK;
}

HRESULT CD3D12GeometryCache::EnsureSimplifiedFillGeometry(
    const MilPathGeometry *pPathData,
    UINT32 nSize,
    MilFillMode::Enum fillRule,
    GeometryEntry &inOutEntry)
{
    if (inOutEntry.spSimplifiedFillGeom)
    {
        return S_OK;
    }

    ID2D1PathGeometry *pFillGeom = inOutEntry.spFillOnlyGeometry
        ? inOutEntry.spFillOnlyGeometry.Get()
        : inOutEntry.spGeometry.Get();
    if (!pFillGeom)
    {
        return E_UNEXPECTED;
    }

    ComPtr<ID2D1Factory1> spFactory = CD3D12DeviceManager::GetInstance().GetOrCreateD2DFactory();
    if (!spFactory)
    {
        return E_UNEXPECTED;
    }

    ComPtr<ID2D1PathGeometry> spBuilt;
    HRESULT hr = spFactory->CreatePathGeometry(&spBuilt);
    if (FAILED(hr)) return hr;

    ComPtr<ID2D1GeometrySink> spSink;
    hr = spBuilt->Open(&spSink);
    if (FAILED(hr)) return hr;

    spSink->SetFillMode(
        (fillRule == MilFillMode::Winding)
            ? D2D1_FILL_MODE_WINDING
            : D2D1_FILL_MODE_ALTERNATE);

    hr = pFillGeom->Simplify(
        D2D1_GEOMETRY_SIMPLIFICATION_OPTION_LINES,
        nullptr,
        kFastFlattenTol,
        spSink.Get());
    if (FAILED(hr)) return hr;

    hr = spSink->Close();
    if (FAILED(hr)) return hr;

    AcquireSRWLockExclusive(&m_geomLock);
    auto range = m_geomCache.equal_range(inOutEntry.keyHash);
    for (auto it = range.first; it != range.second; ++it)
    {
        CachedGeometryNode *pNode = it->second.get();
        if (pNode->isRawMilPath &&
            pNode->fillMode == fillRule &&
            pNode->keyBytes.size() == nSize &&
            memcmp(pNode->keyBytes.data(), pPathData, nSize) == 0)
        {
            if (!pNode->entry.spSimplifiedFillGeom)
            {
                pNode->entry.spSimplifiedFillGeom = spBuilt;
            }
            inOutEntry.spSimplifiedFillGeom = pNode->entry.spSimplifiedFillGeom;
            ReleaseSRWLockExclusive(&m_geomLock);
            return S_OK;
        }
    }
    ReleaseSRWLockExclusive(&m_geomLock);
    inOutEntry.spSimplifiedFillGeom = spBuilt;
    return S_OK;
}

HRESULT CD3D12GeometryCache::GetOrCreateWidenedStrokePolylines(
    const MilPathGeometry *pPathData,
    UINT32 nSize,
    MilFillMode::Enum fillRule,
    const GeometryEntry &entry,
    const MilPenData *pPenData,
    const double *pDashArray,
    FLOAT strokeWidth,
    std::shared_ptr<const FlattenedPolylines> &spOutPolylines)
{
    if (!pPenData || !entry.spGeometry)
    {
        return E_INVALIDARG;
    }

    D2D1_CAP_STYLE startCap = PenCapToD2D(pPenData->StartLineCap);
    D2D1_CAP_STYLE endCap   = PenCapToD2D(pPenData->EndLineCap);
    D2D1_CAP_STYLE dashCap  = PenCapToD2D(pPenData->DashCap);
    D2D1_LINE_JOIN lineJoin = LineJoinToD2D(static_cast<MilLineJoin::Enum>(pPenData->LineJoin));
    FLOAT miterLimit = std::max<FLOAT>(1.0f, static_cast<FLOAT>(pPenData->MiterLimit));
    FLOAT dashOffset = static_cast<FLOAT>(pPenData->DashOffset);
    UINT cDash = pPenData->DashArraySize / sizeof(double);
    UINT cFinalDash = (cDash > 0 && pDashArray) ? ((cDash & 1u) ? (cDash * 2u) : cDash) : 0u;

    thread_local std::vector<uint32_t> tlsStyleWords;
    tlsStyleWords.clear();
    tlsStyleWords.reserve(7 + cFinalDash);
    tlsStyleWords.push_back(static_cast<uint32_t>(startCap));
    tlsStyleWords.push_back(static_cast<uint32_t>(endCap));
    tlsStyleWords.push_back(static_cast<uint32_t>(dashCap));
    tlsStyleWords.push_back(static_cast<uint32_t>(lineJoin));
    tlsStyleWords.push_back(FloatToBits(miterLimit));
    tlsStyleWords.push_back(FloatToBits(dashOffset));
    tlsStyleWords.push_back(cFinalDash);
    for (UINT i = 0; i < cDash && cFinalDash > 0; ++i)
    {
        tlsStyleWords.push_back(FloatToBits(static_cast<FLOAT>(pDashArray[i])));
    }
    if (cFinalDash != cDash)
    {
        for (UINT i = 0; i < cDash; ++i)
        {
            tlsStyleWords.push_back(FloatToBits(static_cast<FLOAT>(pDashArray[i])));
        }
    }

    uint32_t widthBits = FloatToBits(strokeWidth);
    uint64_t styleHash = HashBytes(tlsStyleWords.data(), tlsStyleWords.size() * sizeof(uint32_t));

    // Fast shared-lock lookup on the owning geometry node
    AcquireSRWLockShared(&m_geomLock);
    auto range = m_geomCache.equal_range(entry.keyHash);
    for (auto it = range.first; it != range.second; ++it)
    {
        const CachedGeometryNode *pNode = it->second.get();
        if (pNode->isRawMilPath &&
            pNode->fillMode == fillRule &&
            pNode->keyBytes.size() == nSize &&
            memcmp(pNode->keyBytes.data(), pPathData, nSize) == 0)
        {
            for (const auto &ws : pNode->widenedStrokes)
            {
                if (ws.strokeWidthBits == widthBits &&
                    ws.styleHash == styleHash &&
                    ws.styleKeyWords == tlsStyleWords)
                {
                    spOutPolylines = ws.spPolylines;
                    ReleaseSRWLockShared(&m_geomLock);
                    return S_OK;
                }
            }
            break;
        }
    }
    ReleaseSRWLockShared(&m_geomLock);

    // Cache miss: widen via Direct2D outside the lock
    ComPtr<ID2D1StrokeStyle> spStyle;
    HRESULT hr = GetOrCreateStrokeStyleFromPenData(pPenData, pDashArray, spStyle);
    if (FAILED(hr))
    {
        return hr;
    }

    auto spBuilt = std::make_shared<FlattenedPolylines>();
    spBuilt->flattenTol = kFastFlattenTol;
    // Direct2D Widen emits non-zero winding outlines
    CFlattenPolylineSink sink(*spBuilt, /*defaultWinding*/ true);
    hr = entry.spGeometry->Widen(
        strokeWidth,
        spStyle.Get(),
        nullptr,
        kFastFlattenTol,
        &sink);
    if (FAILED(hr))
    {
        return hr;
    }

    std::shared_ptr<const FlattenedPolylines> spConst = spBuilt;

    AcquireSRWLockExclusive(&m_geomLock);
    auto exRange = m_geomCache.equal_range(entry.keyHash);
    for (auto it = exRange.first; it != exRange.second; ++it)
    {
        CachedGeometryNode *pNode = it->second.get();
        if (pNode->isRawMilPath &&
            pNode->fillMode == fillRule &&
            pNode->keyBytes.size() == nSize &&
            memcmp(pNode->keyBytes.data(), pPathData, nSize) == 0)
        {
            for (const auto &ws : pNode->widenedStrokes)
            {
                if (ws.strokeWidthBits == widthBits &&
                    ws.styleHash == styleHash &&
                    ws.styleKeyWords == tlsStyleWords)
                {
                    spOutPolylines = ws.spPolylines;
                    ReleaseSRWLockExclusive(&m_geomLock);
                    return S_OK;
                }
            }
            if (pNode->widenedStrokes.size() >= kMaxWidenedStrokesPerGeometry)
            {
                pNode->widenedStrokes.erase(pNode->widenedStrokes.begin());
            }
            WidenedStrokeEntry wse;
            wse.strokeWidthBits = widthBits;
            wse.styleHash = styleHash;
            wse.styleKeyWords = tlsStyleWords;
            wse.spPolylines = spConst;
            pNode->widenedStrokes.push_back(std::move(wse));
            break;
        }
    }
    ReleaseSRWLockExclusive(&m_geomLock);
    spOutPolylines = spConst;
    return S_OK;
}

HRESULT CD3D12GeometryCache::GetOrCreateFromShapeData(
    const IShapeData *pShape,
    const D2D1_MATRIX_3X2_F *pWorldToDevice,
    const D2D1_MATRIX_3X2_F *pDeviceToWorld,
    CSnappingFrame *pSnapping,
    ComPtr<ID2D1PathGeometry> &spOutGeometry,
    D3D12GeometryComplexity *pOutComplexity)
{
    if (!pShape)
    {
        return E_INVALIDARG;
    }

    // Fast Key A path: untransformed PathGeometryData shares the exact same cache entry
    // as MilUtility_PathGeometryHitTest (zero vertex serialization!).
    const MilPathGeometry *pRawPath = nullptr;
    UINT nRawSize = 0;
    const CMILMatrix *pRawMatrix = nullptr;
    if (!pSnapping && pShape->TryGetRawPathData(&pRawPath, &nRawSize, &pRawMatrix) &&
        pRawPath && nRawSize >= sizeof(MilPathGeometry) &&
        (!pRawMatrix || pRawMatrix->IsIdentity()))
    {
        GeometryEntry entry;
        HRESULT hr = GetOrCreateFromMilPathGeometry(pRawPath, nRawSize, pShape->GetFillMode(), entry);
        if (SUCCEEDED(hr))
        {
            spOutGeometry = entry.spGeometry;
            if (pOutComplexity)
            {
                *pOutComplexity = entry.complexity;
            }
        }
        return hr;
    }

    // Key B path: serialize figure/segment vertices into reusable thread-local buffer
    thread_local std::vector<BYTE> tlsKey;
    SerializeShapeKey(pShape, pWorldToDevice, pDeviceToWorld, pSnapping, tlsKey);

    MilFillMode::Enum fillMode = pShape->GetFillMode();
    uint64_t hash = HashBytes(tlsKey.data(), tlsKey.size());

    AcquireSRWLockShared(&m_geomLock);
    auto range = m_geomCache.equal_range(hash);
    for (auto it = range.first; it != range.second; ++it)
    {
        const CachedGeometryNode *pNode = it->second.get();
        if (!pNode->isRawMilPath &&
            pNode->fillMode == fillMode &&
            pNode->keyBytes.size() == tlsKey.size() &&
            memcmp(pNode->keyBytes.data(), tlsKey.data(), tlsKey.size()) == 0)
        {
            spOutGeometry = pNode->entry.spGeometry;
            if (pOutComplexity)
            {
                *pOutComplexity = pNode->entry.complexity;
            }
            pNode->lastUsed.store(m_clock.fetch_add(1, std::memory_order_relaxed), std::memory_order_relaxed);
            ReleaseSRWLockShared(&m_geomLock);
            return S_OK;
        }
    }
    ReleaseSRWLockShared(&m_geomLock);

    ComPtr<ID2D1Factory1> spFactory = CD3D12DeviceManager::GetInstance().GetOrCreateD2DFactory();
    if (!spFactory)
    {
        return E_UNEXPECTED;
    }

    GeometryEntry built = {};
    UINT fillableCount = 0;
    BoundsAccum allBounds;
    HRESULT hr = BuildD2DPathGeometryFromShape(
        spFactory.Get(),
        pShape,
        pWorldToDevice,
        pDeviceToWorld,
        pSnapping,
        /*fFillOnlyMode*/ false,
        built.spGeometry,
        built.hasHollows,
        built.hasGaps,
        fillableCount,
        &allBounds,
        nullptr,
        &built.complexity.segmentCount,
        &built.complexity.curveCount);
    if (FAILED(hr))
    {
        return hr;
    }

    built.localBounds = allBounds.ToRect();
    built.hasBounds   = allBounds.valid;
    built.complexity.localExtent = allBounds.valid
        ? std::max<FLOAT>(0.0f, std::max<FLOAT>(built.localBounds.right - built.localBounds.left, built.localBounds.bottom - built.localBounds.top))
        : 0.0f;

    auto pNewNode = std::make_unique<CachedGeometryNode>();
    pNewNode->hash = hash;
    pNewNode->isRawMilPath = false;
    pNewNode->fillMode = fillMode;
    pNewNode->keyBytes = tlsKey;
    pNewNode->entry = built;
    pNewNode->lastUsed.store(m_clock.fetch_add(1, std::memory_order_relaxed), std::memory_order_relaxed);

    AcquireSRWLockExclusive(&m_geomLock);
    bool alreadyPresent = false;
    auto exRange = m_geomCache.equal_range(hash);
    for (auto it = exRange.first; it != exRange.second; ++it)
    {
        const CachedGeometryNode *pNode = it->second.get();
        if (!pNode->isRawMilPath &&
            pNode->fillMode == fillMode &&
            pNode->keyBytes.size() == pNewNode->keyBytes.size() &&
            memcmp(pNode->keyBytes.data(), pNewNode->keyBytes.data(), pNewNode->keyBytes.size()) == 0)
        {
            spOutGeometry = pNode->entry.spGeometry;
            if (pOutComplexity)
            {
                *pOutComplexity = pNode->entry.complexity;
            }
            alreadyPresent = true;
            break;
        }
    }
    if (!alreadyPresent)
    {
        if (m_geomCache.size() >= kMaxGeometryEntries)
        {
            EvictOldestGeometryLocked();
        }
        spOutGeometry = built.spGeometry;
        if (pOutComplexity)
        {
            *pOutComplexity = built.complexity;
        }
        m_geomCache.emplace(hash, std::move(pNewNode));
    }
    ReleaseSRWLockExclusive(&m_geomLock);
    return S_OK;
}

HRESULT CD3D12GeometryCache::LookupOrInsertStrokeStyle(
    const std::vector<uint32_t> &keyWords,
    D2D1_CAP_STYLE startCap,
    D2D1_CAP_STYLE endCap,
    D2D1_CAP_STYLE dashCap,
    D2D1_LINE_JOIN lineJoin,
    FLOAT miterLimit,
    FLOAT dashOffset,
    const FLOAT *pDashes,
    UINT dashCount,
    ComPtr<ID2D1StrokeStyle> &spOutStrokeStyle)
{
    uint64_t hash = HashBytes(keyWords.data(), keyWords.size() * sizeof(uint32_t));

    AcquireSRWLockShared(&m_styleLock);
    auto range = m_styleCache.equal_range(hash);
    for (auto it = range.first; it != range.second; ++it)
    {
        const CachedStrokeStyleNode *pNode = it->second.get();
        if (pNode->keyWords == keyWords)
        {
            spOutStrokeStyle = pNode->spStyle;
            pNode->lastUsed.store(m_clock.fetch_add(1, std::memory_order_relaxed), std::memory_order_relaxed);
            ReleaseSRWLockShared(&m_styleLock);
            return S_OK;
        }
    }
    ReleaseSRWLockShared(&m_styleLock);

    ComPtr<ID2D1Factory1> spFactory = CD3D12DeviceManager::GetInstance().GetOrCreateD2DFactory();
    if (!spFactory)
    {
        return E_UNEXPECTED;
    }

    D2D1_STROKE_STYLE_PROPERTIES props = D2D1::StrokeStyleProperties(
        startCap,
        endCap,
        dashCap,
        lineJoin,
        miterLimit,
        dashCount > 0 ? D2D1_DASH_STYLE_CUSTOM : D2D1_DASH_STYLE_SOLID,
        dashOffset);

    ComPtr<ID2D1StrokeStyle> spBuilt;
    HRESULT hr = spFactory->CreateStrokeStyle(props, dashCount > 0 ? pDashes : nullptr, dashCount, &spBuilt);
    if (FAILED(hr))
    {
        return hr;
    }

    auto pNewNode = std::make_unique<CachedStrokeStyleNode>();
    pNewNode->hash = hash;
    pNewNode->keyWords = keyWords;
    pNewNode->spStyle = spBuilt;
    pNewNode->lastUsed.store(m_clock.fetch_add(1, std::memory_order_relaxed), std::memory_order_relaxed);

    AcquireSRWLockExclusive(&m_styleLock);
    bool alreadyPresent = false;
    auto exRange = m_styleCache.equal_range(hash);
    for (auto it = exRange.first; it != exRange.second; ++it)
    {
        if (it->second->keyWords == keyWords)
        {
            spOutStrokeStyle = it->second->spStyle;
            alreadyPresent = true;
            break;
        }
    }
    if (!alreadyPresent)
    {
        if (m_styleCache.size() >= kMaxStrokeStyleEntries)
        {
            EvictOldestStrokeStyleLocked();
        }
        spOutStrokeStyle = spBuilt;
        m_styleCache.emplace(hash, std::move(pNewNode));
    }
    ReleaseSRWLockExclusive(&m_styleLock);
    return S_OK;
}

HRESULT CD3D12GeometryCache::GetOrCreateStrokeStyle(
    const CPlainPen *pPen,
    ComPtr<ID2D1StrokeStyle> &spOutStrokeStyle)
{
    if (!pPen)
    {
        return E_INVALIDARG;
    }

    D2D1_CAP_STYLE startCap = PenCapToD2D(pPen->GetStartCap());
    D2D1_CAP_STYLE endCap   = PenCapToD2D(pPen->GetEndCap());
    D2D1_CAP_STYLE dashCap  = PenCapToD2D(pPen->GetDashCap());
    D2D1_LINE_JOIN lineJoin = LineJoinToD2D(pPen->GetJoin());
    FLOAT miterLimit = std::max<FLOAT>(1.0f, pPen->GetMiterLimit());
    FLOAT dashOffset = pPen->GetDashOffset();
    UINT dashCount   = pPen->GetDashCount();

    thread_local std::vector<uint32_t> tlsWords;
    thread_local std::vector<FLOAT> tlsDashes;
    tlsWords.clear();
    tlsWords.reserve(7 + dashCount);
    tlsWords.push_back(static_cast<uint32_t>(startCap));
    tlsWords.push_back(static_cast<uint32_t>(endCap));
    tlsWords.push_back(static_cast<uint32_t>(dashCap));
    tlsWords.push_back(static_cast<uint32_t>(lineJoin));
    tlsWords.push_back(FloatToBits(miterLimit));
    tlsWords.push_back(FloatToBits(dashOffset));
    tlsWords.push_back(dashCount);

    tlsDashes.clear();
    if (dashCount > 0)
    {
        tlsDashes.resize(dashCount);
        for (UINT i = 0; i < dashCount; ++i)
        {
            FLOAT d = pPen->GetDash(i);
            tlsDashes[i] = d;
            tlsWords.push_back(FloatToBits(d));
        }
    }

    return LookupOrInsertStrokeStyle(
        tlsWords, startCap, endCap, dashCap, lineJoin, miterLimit, dashOffset,
        dashCount > 0 ? tlsDashes.data() : nullptr, dashCount, spOutStrokeStyle);
}

HRESULT CD3D12GeometryCache::GetOrCreateStrokeStyleFromPenData(
    const MilPenData *pPenData,
    const double *pDashArray,
    ComPtr<ID2D1StrokeStyle> &spOutStrokeStyle)
{
    if (!pPenData)
    {
        return E_INVALIDARG;
    }

    D2D1_CAP_STYLE startCap = PenCapToD2D(pPenData->StartLineCap);
    D2D1_CAP_STYLE endCap   = PenCapToD2D(pPenData->EndLineCap);
    D2D1_CAP_STYLE dashCap  = PenCapToD2D(pPenData->DashCap);
    D2D1_LINE_JOIN lineJoin = LineJoinToD2D(static_cast<MilLineJoin::Enum>(pPenData->LineJoin));
    FLOAT miterLimit = std::max<FLOAT>(1.0f, static_cast<FLOAT>(pPenData->MiterLimit));
    FLOAT dashOffset = static_cast<FLOAT>(pPenData->DashOffset);

    UINT cDash = pPenData->DashArraySize / sizeof(double);
    // WPF duplicates odd-length dash arrays (matches SetPenDoubleDashArray in geometry_api.cpp).
    UINT cFinalDash = (cDash > 0 && pDashArray) ? ((cDash & 1u) ? (cDash * 2u) : cDash) : 0u;

    // Fast path: default solid flat/miter pen requires no ID2D1StrokeStyle at all
    if (cFinalDash == 0 &&
        startCap == D2D1_CAP_STYLE_FLAT &&
        endCap == D2D1_CAP_STYLE_FLAT &&
        dashCap == D2D1_CAP_STYLE_FLAT &&
        lineJoin == D2D1_LINE_JOIN_MITER &&
        fabsf(miterLimit - 10.0f) < 1e-4f)
    {
        spOutStrokeStyle.Reset();
        return S_OK;
    }

    thread_local std::vector<uint32_t> tlsWords;
    thread_local std::vector<FLOAT> tlsDashes;
    tlsWords.clear();
    tlsWords.reserve(7 + cFinalDash);
    tlsWords.push_back(static_cast<uint32_t>(startCap));
    tlsWords.push_back(static_cast<uint32_t>(endCap));
    tlsWords.push_back(static_cast<uint32_t>(dashCap));
    tlsWords.push_back(static_cast<uint32_t>(lineJoin));
    tlsWords.push_back(FloatToBits(miterLimit));
    tlsWords.push_back(FloatToBits(dashOffset));
    tlsWords.push_back(cFinalDash);

    tlsDashes.clear();
    if (cFinalDash > 0)
    {
        tlsDashes.resize(cFinalDash);
        for (UINT i = 0; i < cDash; ++i)
        {
            FLOAT d = static_cast<FLOAT>(pDashArray[i]);
            tlsDashes[i] = d;
            tlsWords.push_back(FloatToBits(d));
        }
        if (cFinalDash != cDash)
        {
            for (UINT i = 0; i < cDash; ++i)
            {
                FLOAT d = tlsDashes[i];
                tlsDashes[cDash + i] = d;
                tlsWords.push_back(FloatToBits(d));
            }
        }
    }

    return LookupOrInsertStrokeStyle(
        tlsWords, startCap, endCap, dashCap, lineJoin, miterLimit, dashOffset,
        cFinalDash > 0 ? tlsDashes.data() : nullptr, cFinalDash, spOutStrokeStyle);
}

HRESULT CD3D12GeometryCache::GetRoundBoundaryStrokeStyle(ComPtr<ID2D1StrokeStyle> &spOutStrokeStyle)
{
    AcquireSRWLockShared(&m_styleLock);
    if (m_spRoundBoundaryStyle)
    {
        spOutStrokeStyle = m_spRoundBoundaryStyle;
        ReleaseSRWLockShared(&m_styleLock);
        return S_OK;
    }
    ReleaseSRWLockShared(&m_styleLock);

    ComPtr<ID2D1Factory1> spFactory = CD3D12DeviceManager::GetInstance().GetOrCreateD2DFactory();
    if (!spFactory)
    {
        return E_UNEXPECTED;
    }

    D2D1_STROKE_STYLE_PROPERTIES props = D2D1::StrokeStyleProperties(
        D2D1_CAP_STYLE_ROUND,
        D2D1_CAP_STYLE_ROUND,
        D2D1_CAP_STYLE_ROUND,
        D2D1_LINE_JOIN_ROUND,
        10.0f,
        D2D1_DASH_STYLE_SOLID,
        0.0f);

    ComPtr<ID2D1StrokeStyle> spBuilt;
    HRESULT hr = spFactory->CreateStrokeStyle(props, nullptr, 0, &spBuilt);
    if (FAILED(hr))
    {
        return hr;
    }

    AcquireSRWLockExclusive(&m_styleLock);
    if (!m_spRoundBoundaryStyle)
    {
        m_spRoundBoundaryStyle = spBuilt;
    }
    spOutStrokeStyle = m_spRoundBoundaryStyle;
    ReleaseSRWLockExclusive(&m_styleLock);
    return S_OK;
}

// ============================================================================
// Direct2D Hit-Testing Bridge (called from core/uce/geometry_api.cpp)
// ============================================================================

HRESULT D3D12HitTestPathGeometry(
    __in_ecount_opt(1) const MilMatrix3x2D *pMatrix,
    __in_ecount_opt(1) const MilPenData *pPenData,
    __in_bcount_opt(pPenData ? pPenData->DashArraySize : 0) const double *pDashArray,
    MilFillMode::Enum fillRule,
    __in_bcount(nSize) const MilPathGeometry *pPathData,
    UINT32 nSize,
    double rThreshold,
    bool fRelative,
    __in_ecount(1) const MilPoint2D *pHitPoint,
    __out_ecount(1) BOOL *pfIsHit)
{
    if (!pPathData || !pHitPoint || !pfIsHit || nSize < sizeof(MilPathGeometry))
    {
        return E_INVALIDARG;
    }

    if (!std::isfinite(pHitPoint->X) || !std::isfinite(pHitPoint->Y) || !std::isfinite(rThreshold))
    {
        return S_FALSE; // let legacy core/geometry handle NaN/Inf error semantics
    }

    D2D1_MATRIX_3X2_F d2dMat;
    bool fIsIdentity = true;
    if (!Matrix3x2DToD2D(pMatrix, d2dMat, fIsIdentity))
    {
        return S_FALSE;
    }

    CD3D12GeometryCache &cache = CD3D12GeometryCache::GetInstance();
    CD3D12GeometryCache::GeometryEntry entry;
    HRESULT hr = cache.GetOrCreateFromMilPathGeometry(pPathData, nSize, fillRule, entry);
    if (FAILED(hr) || !entry.spGeometry)
    {
        return S_FALSE;
    }

    const D2D1_POINT_2F hitPt = D2D1::Point2F(
        static_cast<FLOAT>(pHitPoint->X),
        static_cast<FLOAT>(pHitPoint->Y));

    if (!pPenData)
    {
        // Fill hit-test
        if (!entry.hasFillBounds)
        {
            *pfIsHit = FALSE;
            return S_OK;
        }

        D2D1_RECT_F worldBounds = TransformBounds(entry.fillBounds, d2dMat, fIsIdentity);
        double rAbs = ComputeAbsoluteTolerance(rThreshold, fRelative, worldBounds);
        FLOAT margin = static_cast<FLOAT>(rAbs);

        // Fast AABB rejection
        if (hitPt.x < worldBounds.left - margin || hitPt.x > worldBounds.right + margin ||
            hitPt.y < worldBounds.top  - margin || hitPt.y > worldBounds.bottom + margin)
        {
            *pfIsHit = FALSE;
            return S_OK;
        }

        // Fast cached-polyline path: single L1-cache scan computing exact winding + boundary
        // distance (avoids re-flattening Beziers and avoids StrokeContainsPoint widening).
        // Only used when local flattening accuracy (kFastFlattenTol) is at least as tight as
        // the caller's tolerance after accounting for any transform scale.
        double maxScale = fIsIdentity ? 1.0 : std::max<double>(
            hypot(static_cast<double>(d2dMat._11), static_cast<double>(d2dMat._12)),
            hypot(static_cast<double>(d2dMat._21), static_cast<double>(d2dMat._22)));
        if (rAbs >= static_cast<double>(CD3D12GeometryCache::kFastFlattenTol) * std::max<double>(1.0, maxScale))
        {
            if (SUCCEEDED(cache.EnsureFillPolylines(pPathData, nSize, fillRule, entry)) &&
                entry.spFillPolylines)
            {
                *pfIsHit = HitTestFlattenedPolylines(
                    *entry.spFillPolylines,
                    hitPt,
                    fIsIdentity ? nullptr : &d2dMat,
                    margin);
                return S_OK;
            }
        }

        ID2D1PathGeometry *pFillGeom = entry.spFillOnlyGeometry
            ? entry.spFillOnlyGeometry.Get()
            : entry.spGeometry.Get();

        FLOAT flattenTol = std::max<FLOAT>(1e-4f, std::min<FLOAT>(D2D1_DEFAULT_FLATTENING_TOLERANCE, margin > 0.0f ? margin : D2D1_DEFAULT_FLATTENING_TOLERANCE));
        BOOL fHit = FALSE;
        hr = pFillGeom->FillContainsPoint(
            hitPt,
            fIsIdentity ? nullptr : &d2dMat,
            flattenTol,
            &fHit);
        if (FAILED(hr))
        {
            return S_FALSE;
        }

        // Match WPF CShapeBase::HitTestFill boundary-proximity semantics for tight tolerances:
        if (!fHit && margin > 0.0f)
        {
            ComPtr<ID2D1StrokeStyle> spBoundaryStyle;
            if (SUCCEEDED(cache.GetRoundBoundaryStrokeStyle(spBoundaryStyle)))
            {
                if (fIsIdentity)
                {
                    pFillGeom->StrokeContainsPoint(
                        hitPt,
                        margin * 2.0f,
                        spBoundaryStyle.Get(),
                        nullptr,
                        flattenTol,
                        &fHit);
                }
                else
                {
                    ComPtr<ID2D1Factory1> spFactory = CD3D12DeviceManager::GetInstance().GetOrCreateD2DFactory();
                    ComPtr<ID2D1TransformedGeometry> spXform;
                    if (spFactory && SUCCEEDED(spFactory->CreateTransformedGeometry(pFillGeom, &d2dMat, &spXform)))
                    {
                        spXform->StrokeContainsPoint(
                            hitPt,
                            margin * 2.0f,
                            spBoundaryStyle.Get(),
                            nullptr,
                            flattenTol,
                            &fHit);
                    }
                }
            }
        }

        *pfIsHit = fHit;
        return S_OK;
    }
    else
    {
        // Stroke hit-test (pMatrix transforms geometry ONLY, never the pen thickness)
        if (!entry.hasBounds || !std::isfinite(pPenData->Thickness))
        {
            *pfIsHit = FALSE;
            return S_OK;
        }

        FLOAT strokeWidth = static_cast<FLOAT>(fabs(pPenData->Thickness));
        if (!(strokeWidth > 0.0f))
        {
            *pfIsHit = FALSE;
            return S_OK;
        }

        D2D1_RECT_F worldBounds = TransformBounds(entry.localBounds, d2dMat, fIsIdentity);
        double rAbs = ComputeAbsoluteTolerance(rThreshold, fRelative, worldBounds);
        FLOAT miterScale = (pPenData->LineJoin == MilPenJoin::Miter)
            ? std::max<FLOAT>(1.0f, static_cast<FLOAT>(pPenData->MiterLimit))
            : 1.0f;
        FLOAT pad = strokeWidth * 0.5f * miterScale + static_cast<FLOAT>(rAbs) + 1.0f;

        if (hitPt.x < worldBounds.left - pad || hitPt.x > worldBounds.right + pad ||
            hitPt.y < worldBounds.top  - pad || hitPt.y > worldBounds.bottom + pad)
        {
            *pfIsHit = FALSE;
            return S_OK;
        }

        // Fast cached widened-stroke path (identity or pure translation, since translation
        // commutes with pen widening). Eliminates repeated Bezier stroke widening on hot paths
        // and preserves exact dash spacing while honoring boundary proximity rAbs.
        if ((fIsIdentity || IsPureTranslation(d2dMat)) &&
            rAbs >= static_cast<double>(CD3D12GeometryCache::kFastFlattenTol))
        {
            std::shared_ptr<const CD3D12GeometryCache::FlattenedPolylines> spWidened;
            if (SUCCEEDED(cache.GetOrCreateWidenedStrokePolylines(
                    pPathData, nSize, fillRule, entry, pPenData, pDashArray, strokeWidth, spWidened)) &&
                spWidened)
            {
                D2D1_POINT_2F localPt = fIsIdentity
                    ? hitPt
                    : D2D1::Point2F(hitPt.x - d2dMat._31, hitPt.y - d2dMat._32);
                *pfIsHit = HitTestFlattenedPolylines(
                    *spWidened,
                    localPt,
                    nullptr,
                    static_cast<FLOAT>(rAbs));
                return S_OK;
            }
        }

        // Large proximity tolerance on dashed pens under non-translation transforms alters
        // dash scaling if folded into strokeWidth; defer that rare edge case to legacy widening.
        UINT cDash = pPenData->DashArraySize / sizeof(double);
        if (cDash > 0 && rAbs > 0.05)
        {
            return S_FALSE;
        }

        ComPtr<ID2D1StrokeStyle> spStyle;
        hr = cache.GetOrCreateStrokeStyleFromPenData(pPenData, pDashArray, spStyle);
        if (FAILED(hr))
        {
            return S_FALSE;
        }

        ID2D1Geometry *pTestGeom = entry.spGeometry.Get();
        ComPtr<ID2D1TransformedGeometry> spXform;
        if (!fIsIdentity)
        {
            ComPtr<ID2D1Factory1> spFactory = CD3D12DeviceManager::GetInstance().GetOrCreateD2DFactory();
            if (!spFactory || FAILED(spFactory->CreateTransformedGeometry(entry.spGeometry.Get(), &d2dMat, &spXform)))
            {
                return S_FALSE;
            }
            pTestGeom = spXform.Get();
        }

        FLOAT flattenTol = std::max<FLOAT>(1e-4f, std::min<FLOAT>(D2D1_DEFAULT_FLATTENING_TOLERANCE, rAbs > 0.0 ? static_cast<FLOAT>(rAbs) : D2D1_DEFAULT_FLATTENING_TOLERANCE));
        BOOL fHit = FALSE;
        hr = pTestGeom->StrokeContainsPoint(
            hitPt,
            strokeWidth,
            spStyle.Get(),
            nullptr,
            flattenTol,
            &fHit);
        if (FAILED(hr))
        {
            return S_FALSE;
        }

        if (!fHit && cDash == 0 && rAbs > 0.0)
        {
            pTestGeom->StrokeContainsPoint(
                hitPt,
                strokeWidth + static_cast<FLOAT>(2.0 * rAbs),
                spStyle.Get(),
                nullptr,
                flattenTol,
                &fHit);
        }

        *pfIsHit = fHit;
        return S_OK;
    }
}

HRESULT D3D12HitTestPathGeometryRelation(
    __in_ecount_opt(1) const MilMatrix3x2D *pMatrix1,
    MilFillMode::Enum fillRule1,
    __in_bcount(nSize1) const MilPathGeometry *pPathData1,
    UINT32 nSize1,
    __in_ecount_opt(1) const MilMatrix3x2D *pMatrix2,
    MilFillMode::Enum fillRule2,
    __in_bcount(nSize2) const MilPathGeometry *pPathData2,
    UINT32 nSize2,
    double rTolerance,
    bool fRelative,
    __out_ecount(1) MilPathsRelation::Enum *pRelation)
{
    if (!pPathData1 || !pPathData2 || !pRelation ||
        nSize1 < sizeof(MilPathGeometry) || nSize2 < sizeof(MilPathGeometry))
    {
        return E_INVALIDARG;
    }

    if (!std::isfinite(rTolerance))
    {
        return S_FALSE;
    }

    D2D1_MATRIX_3X2_F mat1, mat2;
    bool id1 = true, id2 = true;
    if (!Matrix3x2DToD2D(pMatrix1, mat1, id1) || !Matrix3x2DToD2D(pMatrix2, mat2, id2))
    {
        return S_FALSE;
    }

    CD3D12GeometryCache &cache = CD3D12GeometryCache::GetInstance();
    CD3D12GeometryCache::GeometryEntry e1, e2;
    if (FAILED(cache.GetOrCreateFromMilPathGeometry(pPathData1, nSize1, fillRule1, e1)) ||
        FAILED(cache.GetOrCreateFromMilPathGeometry(pPathData2, nSize2, fillRule2, e2)))
    {
        return S_FALSE;
    }

    if (!e1.hasFillBounds || !e2.hasFillBounds)
    {
        *pRelation = MilPathsRelation::Disjoint;
        return S_OK;
    }

    D2D1_RECT_F wb1 = TransformBounds(e1.fillBounds, mat1, id1);
    D2D1_RECT_F wb2 = TransformBounds(e2.fillBounds, mat2, id2);
    double rAbs = std::max<double>(
        ComputeAbsoluteTolerance(rTolerance, fRelative, wb1),
        ComputeAbsoluteTolerance(rTolerance, fRelative, wb2));
    FLOAT tol = static_cast<FLOAT>(rAbs);

    // Fast AABB disjoint rejection
    if (wb1.right + tol < wb2.left || wb2.right + tol < wb1.left ||
        wb1.bottom + tol < wb2.top || wb2.bottom + tol < wb1.top)
    {
        *pRelation = MilPathsRelation::Disjoint;
        return S_OK;
    }

    ID2D1PathGeometry *pFill1 = e1.spFillOnlyGeometry ? e1.spFillOnlyGeometry.Get() : e1.spGeometry.Get();
    ID2D1PathGeometry *pFill2 = e2.spFillOnlyGeometry ? e2.spFillOnlyGeometry.Get() : e2.spGeometry.Get();

    D2D1_MATRIX_3X2_F relMat = D2D1::Matrix3x2F::Identity();
    const D2D1_MATRIX_3X2_F *pRelMat = nullptr;
    if (id1)
    {
        if (!id2)
        {
            relMat = mat2;
            pRelMat = &relMat;
        }
    }
    else
    {
        D2D1_MATRIX_3X2_F inv1;
        if (!InvertMatrix3x2(mat1, inv1))
        {
            return S_FALSE; // singular matrix -> fallback to core/geometry
        }
        relMat = id2 ? inv1 : MultiplyMatrix3x2(mat2, inv1);
        pRelMat = &relMat;
    }

    FLOAT flattenTol = std::max<FLOAT>(1e-4f, tol > 0.0f ? tol : D2D1_DEFAULT_FLATTENING_TOLERANCE);

    // Use pre-simplified line geometries when both transforms are identity/pure translation
    // and caller tolerance is >= kFastFlattenTol, avoiding per-call cubic Bezier flattening.
    if (flattenTol >= CD3D12GeometryCache::kFastFlattenTol &&
        (id1 || IsPureTranslation(mat1)) &&
        (id2 || IsPureTranslation(mat2)))
    {
        if (SUCCEEDED(cache.EnsureSimplifiedFillGeometry(pPathData1, nSize1, fillRule1, e1)) &&
            e1.spSimplifiedFillGeom)
        {
            pFill1 = e1.spSimplifiedFillGeom.Get();
        }
        if (SUCCEEDED(cache.EnsureSimplifiedFillGeometry(pPathData2, nSize2, fillRule2, e2)) &&
            e2.spSimplifiedFillGeom)
        {
            pFill2 = e2.spSimplifiedFillGeom.Get();
        }
    }

    D2D1_GEOMETRY_RELATION d2dRel = D2D1_GEOMETRY_RELATION_UNKNOWN;
    HRESULT hr = pFill1->CompareWithGeometry(pFill2, pRelMat, flattenTol, &d2dRel);
    if (FAILED(hr))
    {
        return S_FALSE;
    }

    switch (d2dRel)
    {
    case D2D1_GEOMETRY_RELATION_DISJOINT:
        *pRelation = MilPathsRelation::Disjoint;
        return S_OK;
    case D2D1_GEOMETRY_RELATION_IS_CONTAINED:
        *pRelation = MilPathsRelation::IsContained;
        return S_OK;
    case D2D1_GEOMETRY_RELATION_CONTAINS:
        *pRelation = MilPathsRelation::Contains;
        return S_OK;
    case D2D1_GEOMETRY_RELATION_OVERLAP:
        *pRelation = MilPathsRelation::Overlap;
        return S_OK;
    default:
        return S_FALSE;
    }
}
