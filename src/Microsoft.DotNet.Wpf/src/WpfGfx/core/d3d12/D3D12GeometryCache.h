// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

#pragma once

struct D3D12GeometryComplexity
{
    UINT32 segmentCount;
    UINT32 curveCount;
    FLOAT localExtent; // max(boundsWidth, boundsHeight) in geometry local units
};

// Process-wide, thread-safe, device-independent cache for Direct2D path geometries
// and stroke styles. Because ID2D1PathGeometry and ID2D1StrokeStyle1 are factory-owned
// (device-independent), the exact same cached objects are shared seamlessly between:
//   - Composition-thread rendering (CD3D12RenderTargetBase::DrawPath / BeginLayer), and
//   - UI-thread hit-testing (MilUtility_PathGeometryHitTest / HitTestPathGeometry),
// and survive GPU device-lost / reset events without invalidation.
class CD3D12GeometryCache
{
public:
    // Pre-flattened closed filled contours built once via Direct2D Simplify(LINES) or Widen().
    // Enables O(N) L1-cache-resident ray-cast winding + exact segment-distance hit-testing
    // without re-flattening or re-widening Bezier curves on repeated UI-thread queries.
    struct FlattenedPolylines
    {
        std::vector<D2D1_POINT_2F> points;
        std::vector<uint32_t> contourOffsets; // contour i spans points[offsets[i] .. offsets[i+1])
        bool isWinding;
        FLOAT flattenTol;
    };

    struct GeometryEntry
    {
        uint64_t keyHash;
        Microsoft::WRL::ComPtr<ID2D1PathGeometry> spGeometry;
        Microsoft::WRL::ComPtr<ID2D1PathGeometry> spFillOnlyGeometry;
        Microsoft::WRL::ComPtr<ID2D1PathGeometry> spSimplifiedFillGeom;
        std::shared_ptr<const FlattenedPolylines> spFillPolylines;
        D2D1_RECT_F localBounds;
        D2D1_RECT_F fillBounds;
        D3D12GeometryComplexity complexity;
        bool hasHollows;
        bool hasGaps;
        bool hasBounds;
        bool hasFillBounds;
    };

    static constexpr FLOAT kFastFlattenTol = 0.05f;

    static CD3D12GeometryCache &GetInstance();

    // Key A: lookup/create from raw MilPathGeometry bytes (untransformed).
    // Shared directly between PathGeometryData rendering and MilUtility_PathGeometryHitTest*.
    HRESULT GetOrCreateFromMilPathGeometry(
        const MilPathGeometry *pPathData,
        UINT32 nSize,
        MilFillMode::Enum fillRule,
        GeometryEntry &outEntry
        );

    // Lazily populate pre-flattened fill polylines (built via D2D Simplify) for fast FillContains.
    HRESULT EnsureFillPolylines(
        const MilPathGeometry *pPathData,
        UINT32 nSize,
        MilFillMode::Enum fillRule,
        GeometryEntry &inOutEntry
        );

    // Lazily populate pre-simplified D2D fill geometry for fast CompareWithGeometry.
    HRESULT EnsureSimplifiedFillGeometry(
        const MilPathGeometry *pPathData,
        UINT32 nSize,
        MilFillMode::Enum fillRule,
        GeometryEntry &inOutEntry
        );

    // Lazily populate widened+flattened stroke polylines (built via D2D Widen) for fast StrokeContains.
    HRESULT GetOrCreateWidenedStrokePolylines(
        const MilPathGeometry *pPathData,
        UINT32 nSize,
        MilFillMode::Enum fillRule,
        const GeometryEntry &entry,
        const MilPenData *pPenData,
        const double *pDashArray,
        FLOAT strokeWidth,
        std::shared_ptr<const FlattenedPolylines> &spOutPolylines
        );

    // Key B: lookup/create from arbitrary IShapeData (CShape, PathGeometryData, Ellipse, etc.).
    // Automatically takes the Key A fast path when pShape exposes untransformed raw MilPathGeometry.
    HRESULT GetOrCreateFromShapeData(
        const IShapeData *pShape,
        const D2D1_MATRIX_3X2_F *pWorldToDevice,
        const D2D1_MATRIX_3X2_F *pDeviceToWorld,
        CSnappingFrame *pSnapping,
        Microsoft::WRL::ComPtr<ID2D1PathGeometry> &spOutGeometry,
        D3D12GeometryComplexity *pOutComplexity = nullptr
        );

    // Cached device-independent ID2D1StrokeStyle1 from CPlainPen (rendering path).
    HRESULT GetOrCreateStrokeStyle(
        const CPlainPen *pPen,
        Microsoft::WRL::ComPtr<ID2D1StrokeStyle> &spOutStrokeStyle
        );

    // Cached device-independent ID2D1StrokeStyle1 from MilPenData + double dash array (hit-test path).
    HRESULT GetOrCreateStrokeStyleFromPenData(
        const MilPenData *pPenData,
        const double *pDashArray,
        Microsoft::WRL::ComPtr<ID2D1StrokeStyle> &spOutStrokeStyle
        );

    // Cached round-cap/round-join solid stroke style used for WPF HitTestFill boundary-threshold hits.
    HRESULT GetRoundBoundaryStrokeStyle(
        Microsoft::WRL::ComPtr<ID2D1StrokeStyle> &spOutStrokeStyle
        );

    void Clear();

private:
    struct WidenedStrokeEntry
    {
        uint32_t strokeWidthBits;
        uint64_t styleHash;
        std::vector<uint32_t> styleKeyWords;
        std::shared_ptr<const FlattenedPolylines> spPolylines;
    };

    struct CachedGeometryNode
    {
        uint64_t hash;
        bool isRawMilPath;
        MilFillMode::Enum fillMode;
        std::vector<BYTE> keyBytes;
        GeometryEntry entry;
        std::vector<WidenedStrokeEntry> widenedStrokes;
        mutable std::atomic<uint64_t> lastUsed;
    };

    struct CachedStrokeStyleNode
    {
        uint64_t hash;
        std::vector<uint32_t> keyWords;
        Microsoft::WRL::ComPtr<ID2D1StrokeStyle> spStyle;
        mutable std::atomic<uint64_t> lastUsed;
    };

    CD3D12GeometryCache();
    ~CD3D12GeometryCache();

    CD3D12GeometryCache(const CD3D12GeometryCache &) = delete;
    CD3D12GeometryCache &operator=(const CD3D12GeometryCache &) = delete;

    HRESULT LookupOrInsertStrokeStyle(
        const std::vector<uint32_t> &keyWords,
        D2D1_CAP_STYLE startCap,
        D2D1_CAP_STYLE endCap,
        D2D1_CAP_STYLE dashCap,
        D2D1_LINE_JOIN lineJoin,
        FLOAT miterLimit,
        FLOAT dashOffset,
        const FLOAT *pDashes,
        UINT dashCount,
        Microsoft::WRL::ComPtr<ID2D1StrokeStyle> &spOutStrokeStyle
        );

    void EvictOldestGeometryLocked();
    void EvictOldestStrokeStyleLocked();

private:
    static const size_t kMaxGeometryEntries = 8192;
    static const size_t kMaxStrokeStyleEntries = 256;
    static const size_t kMaxWidenedStrokesPerGeometry = 4;

    SRWLOCK m_geomLock;
    SRWLOCK m_styleLock;
    std::atomic<uint64_t> m_clock;

    std::unordered_multimap<uint64_t, std::unique_ptr<CachedGeometryNode>> m_geomCache;
    std::unordered_multimap<uint64_t, std::unique_ptr<CachedStrokeStyleNode>> m_styleCache;
    Microsoft::WRL::ComPtr<ID2D1StrokeStyle> m_spRoundBoundaryStyle;
};
