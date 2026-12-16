using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace WpfRenderBench.Imaging
{
    public sealed class ImageDiffResult
    {
        public string SceneName { get; init; } = "";
        public int Width { get; init; }
        public int Height { get; init; }
        public double Ssim { get; init; }
        public double PsnrDb { get; init; }
        public double MeanAbsError { get; init; }
        public int MaxChannelDelta { get; init; }
        public double DifferingPixelPercent { get; init; }
        public bool DimensionsMatch { get; init; }
        public string? DiffImagePath { get; init; }
    }

    public static class ImageCaptureAndCompare
    {
        public static BitmapSource RenderVisualToBitmap(Visual visual, int width, int height, double dpi = 96.0)
        {
            var rtb = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
            rtb.Render(visual);
            rtb.Freeze();
            return rtb;
        }

        /// <summary>
        /// Captures the actual composited desktop pixels of a live HWND (including DWM / WUC composition)
        /// using BitBlt from the desktop screen DC at the window's client screen rect.
        /// </summary>
        public static BitmapSource? CaptureWindowScreen(Window window)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return null;

            if (!GetClientRect(hwnd, out var clientRect))
                return null;

            int width = clientRect.Right - clientRect.Left;
            int height = clientRect.Bottom - clientRect.Top;
            if (width <= 0 || height <= 0)
                return null;

            var topLeft = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(hwnd, ref topLeft))
                return null;

            IntPtr screenDc = GetDC(IntPtr.Zero);
            IntPtr memDc = CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldObj = IntPtr.Zero;
            try
            {
                var bmi = new BITMAPINFO
                {
                    bmiHeader = new BITMAPINFOHEADER
                    {
                        biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                        biWidth = width,
                        biHeight = -height, // top-down DIB
                        biPlanes = 1,
                        biBitCount = 32,
                        biCompression = 0, // BI_RGB
                    }
                };

                hBitmap = CreateDIBSection(screenDc, ref bmi, 0, out IntPtr bits, IntPtr.Zero, 0);
                if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
                    return null;

                oldObj = SelectObject(memDc, hBitmap);
                if (IsInteractiveDesktopAvailable())
                {
                    BitBlt(memDc, 0, 0, width, height, screenDc, topLeft.X, topLeft.Y, SRCCOPY | CAPTUREBLT);
                }
                else
                {
                    // Disconnected/locked RDP session: GDI screen DC BitBlt returns solid black;
                    // PrintWindow with PW_CLIENTONLY | PW_RENDERFULLCONTENT reads DWM/WUC surface directly.
                    PrintWindow(hwnd, memDc, PW_CLIENTONLY | PW_RENDERFULLCONTENT);
                }

                int stride = width * 4;
                byte[] buffer = new byte[stride * height];
                Marshal.Copy(bits, buffer, 0, buffer.Length);

                // Force opaque alpha for screen capture PNG readability
                for (int i = 3; i < buffer.Length; i += 4)
                    buffer[i] = 255;

                var bmp = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, buffer, stride);
                bmp.Freeze();
                return bmp;
            }
            finally
            {
                if (oldObj != IntPtr.Zero) SelectObject(memDc, oldObj);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        public static void SavePng(BitmapSource bitmap, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
            encoder.Save(fs);
        }

        public static BitmapSource LoadPng(string path)
        {
            var decoder = new PngBitmapDecoder(new Uri(Path.GetFullPath(path)), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var converted = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            return converted;
        }

        public static ImageDiffResult ComparePngs(string sceneName, string baselinePath, string candidatePath, string? diffOutputPath)
        {
            var baseBmp = LoadPng(baselinePath);
            var candBmp = LoadPng(candidatePath);

            if (baseBmp.PixelWidth != candBmp.PixelWidth || baseBmp.PixelHeight != candBmp.PixelHeight)
            {
                return new ImageDiffResult
                {
                    SceneName = sceneName,
                    Width = candBmp.PixelWidth,
                    Height = candBmp.PixelHeight,
                    DimensionsMatch = false,
                    Ssim = 0.0,
                    PsnrDb = 0.0,
                    MaxChannelDelta = 255,
                    DifferingPixelPercent = 100.0,
                };
            }

            int w = baseBmp.PixelWidth;
            int h = baseBmp.PixelHeight;
            int stride = w * 4;
            byte[] a = new byte[stride * h];
            byte[] b = new byte[stride * h];
            baseBmp.CopyPixels(a, stride, 0);
            candBmp.CopyPixels(b, stride, 0);

            double mseSum = 0.0;
            double absSum = 0.0;
            int maxDelta = 0;
            int diffPixels = 0;

            double[] lumA = new double[w * h];
            double[] lumB = new double[w * h];

            for (int y = 0; y < h; y++)
            {
                int rowOff = y * stride;
                for (int x = 0; x < w; x++)
                {
                    int i = rowOff + x * 4;
                    int db = Math.Abs(a[i + 0] - b[i + 0]);
                    int dg = Math.Abs(a[i + 1] - b[i + 1]);
                    int dr = Math.Abs(a[i + 2] - b[i + 2]);
                    int da = Math.Abs(a[i + 3] - b[i + 3]);

                    int pxMax = Math.Max(Math.Max(dr, dg), Math.Max(db, da));
                    if (pxMax > maxDelta) maxDelta = pxMax;
                    if (pxMax > 2) diffPixels++;

                    mseSum += (dr * dr + dg * dg + db * db + da * da) / 4.0;
                    absSum += (dr + dg + db + da) / 4.0;

                    int p = y * w + x;
                    lumA[p] = 0.299 * a[i + 2] + 0.587 * a[i + 1] + 0.114 * a[i + 0];
                    lumB[p] = 0.299 * b[i + 2] + 0.587 * b[i + 1] + 0.114 * b[i + 0];
                }
            }

            int totalPixels = w * h;
            double mse = mseSum / totalPixels;
            double psnr = mse <= 1e-12 ? 99.99 : 10.0 * Math.Log10((255.0 * 255.0) / mse);
            double mae = absSum / totalPixels;
            double ssim = ComputeWindowedSsim(lumA, lumB, w, h);

            if (!string.IsNullOrEmpty(diffOutputPath))
            {
                SaveSideBySideDiff(a, b, w, h, diffOutputPath);
            }

            return new ImageDiffResult
            {
                SceneName = sceneName,
                Width = w,
                Height = h,
                DimensionsMatch = true,
                Ssim = Math.Round(ssim, 6),
                PsnrDb = Math.Round(psnr, 2),
                MeanAbsError = Math.Round(mae, 4),
                MaxChannelDelta = maxDelta,
                DifferingPixelPercent = Math.Round(100.0 * diffPixels / totalPixels, 4),
                DiffImagePath = diffOutputPath,
            };
        }

        private static double ComputeWindowedSsim(double[] x, double[] y, int w, int h)
        {
            const int win = 8;
            const double c1 = 6.5025;   // (0.01 * 255)^2
            const double c2 = 58.5225;  // (0.03 * 255)^2

            double sumSsim = 0.0;
            int windows = 0;

            for (int wy = 0; wy + win <= h; wy += win)
            {
                for (int wx = 0; wx + win <= w; wx += win)
                {
                    double meanX = 0, meanY = 0;
                    for (int dy = 0; dy < win; dy++)
                    {
                        int off = (wy + dy) * w + wx;
                        for (int dx = 0; dx < win; dx++)
                        {
                            meanX += x[off + dx];
                            meanY += y[off + dx];
                        }
                    }
                    const double n = win * win;
                    meanX /= n;
                    meanY /= n;

                    double varX = 0, varY = 0, covXY = 0;
                    for (int dy = 0; dy < win; dy++)
                    {
                        int off = (wy + dy) * w + wx;
                        for (int dx = 0; dx < win; dx++)
                        {
                            double vx = x[off + dx] - meanX;
                            double vy = y[off + dx] - meanY;
                            varX += vx * vx;
                            varY += vy * vy;
                            covXY += vx * vy;
                        }
                    }
                    varX /= (n - 1.0);
                    varY /= (n - 1.0);
                    covXY /= (n - 1.0);

                    double num = (2.0 * meanX * meanY + c1) * (2.0 * covXY + c2);
                    double den = (meanX * meanX + meanY * meanY + c1) * (varX + varY + c2);
                    sumSsim += num / den;
                    windows++;
                }
            }

            return windows > 0 ? sumSsim / windows : 1.0;
        }

        private static void SaveSideBySideDiff(byte[] a, byte[] b, int w, int h, string path)
        {
            int outW = w * 3;
            int outStride = outW * 4;
            byte[] outBuf = new byte[outStride * h];

            for (int y = 0; y < h; y++)
            {
                int srcRow = y * w * 4;
                int dstRow = y * outStride;
                Buffer.BlockCopy(a, srcRow, outBuf, dstRow, w * 4);
                Buffer.BlockCopy(b, srcRow, outBuf, dstRow + w * 4, w * 4);

                for (int x = 0; x < w; x++)
                {
                    int si = srcRow + x * 4;
                    int di = dstRow + (2 * w + x) * 4;
                    int db = Math.Abs(a[si + 0] - b[si + 0]);
                    int dg = Math.Abs(a[si + 1] - b[si + 1]);
                    int dr = Math.Abs(a[si + 2] - b[si + 2]);
                    int da = Math.Abs(a[si + 3] - b[si + 3]);
                    int amp = Math.Min(255, Math.Max(Math.Max(dr, dg), Math.Max(db, da)) * 10);

                    // Heat map: black = identical, red/yellow = 10x amplified diff
                    outBuf[di + 0] = (byte)(amp > 180 ? (amp - 180) * 3 : 0); // B
                    outBuf[di + 1] = (byte)(amp > 90 ? Math.Min(255, (amp - 90) * 2) : 0); // G
                    outBuf[di + 2] = (byte)amp; // R
                    outBuf[di + 3] = 255;
                }
            }

            var bmp = BitmapSource.Create(outW, h, 96, 96, PixelFormats.Bgra32, null, outBuf, outStride);
            bmp.Freeze();
            SavePng(bmp, path);
        }

        private const uint SRCCOPY = 0x00CC0020;
        private const uint CAPTUREBLT = 0x40000000;
        private const uint PW_CLIENTONLY = 0x00000001;
        private const uint PW_RENDERFULLCONTENT = 0x00000002;

        public static bool IsInteractiveDesktopAvailable()
        {
            IntPtr hDesk = OpenInputDesktop(0, false, 0x0001);
            if (hDesk == IntPtr.Zero) return false;
            CloseDesktop(hDesk);
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFOHEADER
        {
            public uint biSize;
            public int biWidth;
            public int biHeight;
            public ushort biPlanes;
            public ushort biBitCount;
            public uint biCompression;
            public uint biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public uint biClrUsed;
            public uint biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BITMAPINFO
        {
            public BITMAPINFOHEADER bmiHeader;
            public uint bmiColors;
        }

        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);
        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
        [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);
        [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr hDesktop);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr hdc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr ho);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
        [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy, IntPtr hdcSrc, int x1, int y1, uint rop);
    }
}
