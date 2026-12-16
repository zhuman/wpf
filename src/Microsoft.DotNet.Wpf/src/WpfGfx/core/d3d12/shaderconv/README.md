# Vendored D3D9On12 ShaderConverter

This directory contains the MIT-licensed D3D9-to-SM5 shader bytecode translator vendored from [microsoft/D3D9On12](https://github.com/microsoft/D3D9On12):

- **Upstream repository**: `https://github.com/microsoft/D3D9On12`
- **Upstream commit**: `8edda2de8a2118eaeb900a4daaa3a306e4021deb`
- **License**: MIT (see `LICENSE` in this directory)
- **Purpose**: Translates WPF `ShaderEffect` `ps_2_0` / `ps_3_0` D3D9 bytecode directly into SM5 (`ps_5_0`) bytecode for native GPU execution on WPF's D3D12 + D3D11On12 backend (and WARP12 software fallback).

## Local adaptations for WPF build integration
- `ShaderConv/pch.h` and `ShaderBinary/pch.hpp`:
  - Undefine `override` (WPF `Graphics.props` defines `/Doverride=__override`).
  - Replace `<atlbase.h>` `CComPtr` with WRL `Microsoft::WRL::ComPtr` alias to eliminate ATL dependency.
  - Include `<d3d10TokenizedProgramFormat.hpp>`, `<d3d11TokenizedProgramFormat.hpp>`, and `<d3d12TokenizedProgramFormat.hpp>` directly instead of `<d3d10umddi.h>` and `<d3dhal.h>`.
