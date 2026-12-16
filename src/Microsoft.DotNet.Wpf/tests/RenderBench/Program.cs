using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WpfRenderBench.Benchmarks;
using WpfRenderBench.Imaging;
using WpfRenderBench.Scenes;
using WpfRenderBench.Tests;

namespace WpfRenderBench
{
    public sealed class RunReport
    {
        public string Backend { get; init; } = "";
        public string TimestampUtc { get; init; } = "";
        public string LoadedWpfGfxPath { get; init; } = "";
        public int RenderingTier { get; init; }
        public string ProcessRenderMode { get; init; } = "";
        public string OsVersion { get; init; } = "";
        public HitTestSuiteResult? HitTest { get; set; }
        public WucVerificationResult? WucVerification { get; set; }
        public MediaVerificationResult? MediaVerification { get; set; }
        public ColorFontVerificationResult? ColorFontVerification { get; set; }
        public List<string> CapturedScenes { get; set; } = new();
        public List<ImageDiffResult> VisualDiffs { get; set; } = new();
        public List<BenchmarkMetric> Benchmarks { get; set; } = new();
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            string mode = "all";
            string backend = "d3d12";
            string? wpfgfxPath = null;
            string outputDir = Path.Combine(Environment.CurrentDirectory, "renderbench-out");
            string? compareDir = null;
            string? filter = null;
            int frames = 75;
            bool childColdStart = false;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i].ToLowerInvariant())
                {
                    case "--mode" when i + 1 < args.Length: mode = args[++i].ToLowerInvariant(); break;
                    case "--backend" when i + 1 < args.Length: backend = args[++i].ToLowerInvariant(); break;
                    case "--wpfgfx" when i + 1 < args.Length: wpfgfxPath = args[++i]; break;
                    case "--output" when i + 1 < args.Length: outputDir = args[++i]; break;
                    case "--compare" when i + 1 < args.Length: compareDir = args[++i]; break;
                    case "--filter" when i + 1 < args.Length: filter = args[++i]; break;
                    case "--frames" when i + 1 < args.Length: frames = int.Parse(args[++i]); break;
                    case "--child-coldstart": childColdStart = true; break;
                }
            }

            // CRITICAL: Configure backend env var AND preload private wpfgfx_cor3.dll BEFORE any WPF type loads!
            ConfigureBackendBeforeWpfInit(backend, wpfgfxPath);

            return RunWpfSession(mode, backend, wpfgfxPath, outputDir, compareDir, filter, frames, childColdStart);
        }

        private static void ConfigureBackendBeforeWpfInit(string backend, string? wpfgfxPath)
        {
            // Ensure WPF still renders offscreen/RTB and software/D3D12 targets even if RDP is disconnected (WinDisc).
            AppContext.SetSwitch("Switch.System.Windows.Media.ShouldRenderEvenWhenNoDisplayDevicesAreAvailable", true);

            switch (backend)
            {
                case "d3d9":
                case "sw":
                    Environment.SetEnvironmentVariable("DOTNET_WPF_RENDER_BACKEND", "d3d9");
                    break;
                case "d3d12":
                    Environment.SetEnvironmentVariable("DOTNET_WPF_RENDER_BACKEND", "d3d12");
                    break;
                case "d3d12-warp":
                    Environment.SetEnvironmentVariable("DOTNET_WPF_RENDER_BACKEND", "d3d12-warp");
                    break;
                default:
                    Environment.SetEnvironmentVariable("DOTNET_WPF_RENDER_BACKEND", backend);
                    break;
            }

            if (!string.IsNullOrEmpty(wpfgfxPath))
            {
                string fullPath = Path.GetFullPath(wpfgfxPath);
                if (!File.Exists(fullPath))
                    throw new FileNotFoundException($"Specified --wpfgfx DLL not found: {fullPath}", fullPath);

                IntPtr customWpfGfxHandle = NativeLibrary.Load(fullPath);

                static IntPtr ResolveWpfGfx(string libraryName, System.Reflection.Assembly assembly, DllImportSearchPath? searchPath, IntPtr handle)
                {
                    if (string.Equals(libraryName, "wpfgfx_cor3.dll", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(libraryName, "wpfgfx_cor3", StringComparison.OrdinalIgnoreCase))
                    {
                        return handle;
                    }
                    return IntPtr.Zero;
                }

                // Register resolver on WPF assemblies before any P/Invoke executes so CoreCLR does NOT
                // load a second copy of wpfgfx_cor3.dll from the Microsoft.WindowsDesktop.App directory.
                var registered = new HashSet<System.Reflection.Assembly>();
                void RegisterForAssembly(System.Reflection.Assembly asm)
                {
                    if (registered.Add(asm))
                    {
                        try
                        {
                            NativeLibrary.SetDllImportResolver(asm, (name, a, sp) => ResolveWpfGfx(name, a, sp, customWpfGfxHandle));
                        }
                        catch (InvalidOperationException)
                        {
                            // Already has a resolver
                        }
                    }
                }

                // Pre-load assembly metadata (no P/Invoke runs during Assembly.Load)
                RegisterForAssembly(typeof(Program).Assembly);
                foreach (string asmName in new[] { "DirectWriteForwarder", "PresentationCore", "WindowsBase", "PresentationFramework" })
                {
                    try { RegisterForAssembly(System.Reflection.Assembly.Load(asmName)); } catch { }
                }

                AppDomain.CurrentDomain.AssemblyLoad += (_, e) => RegisterForAssembly(e.LoadedAssembly);
            }
        }

        // Kept in a separate method so JIT does not load PresentationCore until ConfigureBackendBeforeWpfInit finishes!
        private static int RunWpfSession(
            string mode,
            string backend,
            string? wpfgfxPath,
            string outputDir,
            string? compareDir,
            string? filter,
            int frames,
            bool childColdStart)
        {
            if (backend == "sw")
            {
                RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            }

            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            if (childColdStart)
            {
                var win = new Window
                {
                    Width = 800, Height = 600, Left = 60, Top = 60,
                    WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                    Content = CorrectnessScenes.GetAll()[0].BuildContent(),
                };
                win.ContentRendered += (_, _) =>
                {
                    EventHandler? onRender = null;
                    onRender = (_, _) =>
                    {
                        CompositionTarget.Rendering -= onRender;
                        win.Close();
                        app.Shutdown(0);
                    };
                    CompositionTarget.Rendering += onRender;
                };
                win.Show();
                return app.Run();
            }

            if (mode == "interactive")
            {
                RunInteractiveViewer(app, backend);
                return 0;
            }

            Directory.CreateDirectory(outputDir);
            string scenesDir = Path.Combine(outputDir, "scenes");
            string diffsDir = Path.Combine(outputDir, "diffs");
            Directory.CreateDirectory(scenesDir);

            // Force wpfgfx initialization by reading RenderCapability.Tier
            int tier = RenderCapability.Tier >> 16;
            var allLoadedGfx = FindAllLoadedModules("wpfgfx_cor3.dll");
            string loadedGfx = allLoadedGfx.FirstOrDefault() ?? "(not loaded)";

            var dwfAsm = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, "DirectWriteForwarder", StringComparison.OrdinalIgnoreCase));
            string dwfInfo = "(not loaded)";
            if (dwfAsm != null)
            {
                dwfAsm.ManifestModule.GetPEKind(out var peKind, out var machine);
                dwfInfo = $"{dwfAsm.Location} (PE={peKind}, Machine={machine})";
            }
            var ijwModules = FindAllLoadedModules("ijwhost.dll");

            Console.WriteLine($"=== WpfRenderBench ===");
            Console.WriteLine($"Backend          : {backend} (DOTNET_WPF_RENDER_BACKEND={Environment.GetEnvironmentVariable("DOTNET_WPF_RENDER_BACKEND")})");
            Console.WriteLine($"ProcessRenderMode: {RenderOptions.ProcessRenderMode}");
            Console.WriteLine($"Rendering Tier   : {tier}");
            Console.WriteLine($"Loaded wpfgfx    : {string.Join(" ; ", allLoadedGfx)}");
            Console.WriteLine($"DirectWriteFwd   : {dwfInfo}");
            Console.WriteLine($"ijwhost.dll      : {(ijwModules.Count == 0 ? "NOT LOADED (pure managed)" : string.Join(" ; ", ijwModules))}");
            Console.WriteLine($"PresentationCore : {typeof(GraphicsSurfaceImage).Assembly.Location}");
            Console.WriteLine($"PresentationFw   : {typeof(SwapChainSurfaceHost).Assembly.Location}");
            Console.WriteLine($"Output Dir       : {Path.GetFullPath(outputDir)}");

            if (!string.IsNullOrEmpty(wpfgfxPath))
            {
                string expected = Path.GetFullPath(wpfgfxPath);
                if (allLoadedGfx.Count != 1 ||
                    !string.Equals(expected, Path.GetFullPath(loadedGfx), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Expected ONLY '{expected}' to be loaded, but found {allLoadedGfx.Count} copy(ies): {string.Join(", ", allLoadedGfx)}");
                }
            }

            var report = new RunReport
            {
                Backend = backend,
                TimestampUtc = DateTime.UtcNow.ToString("O"),
                LoadedWpfGfxPath = loadedGfx,
                RenderingTier = tier,
                ProcessRenderMode = RenderOptions.ProcessRenderMode.ToString(),
                OsVersion = Environment.OSVersion.VersionString,
            };

            int exitCode = 0;

            if (mode is "all" or "hittest")
            {
                Console.WriteLine("\n--- Geometry Hit-Test Parity Suite ---");
                report.HitTest = GeometryHitTestSuite.Run();
                Console.WriteLine($"  Passed: {report.HitTest.Passed}/{report.HitTest.TotalCases} ({report.HitTest.ElapsedMs:F2} ms)");
                if (report.HitTest.Failed > 0)
                {
                    exitCode = 1;
                    foreach (var f in report.HitTest.Failures)
                        Console.Error.WriteLine($"  FAIL: {f}");
                }
            }

            if (mode is "all" or "wuc")
            {
                Console.WriteLine("\n--- Milestone 6 WUC Stage 2 & No-Redirection Verification Suite ---");
                report.WucVerification = WucStage2VerificationSuite.Run(backend, outputDir);
                Console.WriteLine($"  Passed: {report.WucVerification.Passed}/{report.WucVerification.TotalCases} ({report.WucVerification.ElapsedMs:F2} ms)");
                foreach (var d in report.WucVerification.Details)
                    Console.WriteLine($"  {d}");
                if (report.WucVerification.Failed > 0)
                {
                    exitCode = 1;
                    foreach (var f in report.WucVerification.Failures)
                        Console.Error.WriteLine($"  {f}");
                }
            }

            if (mode is "all" or "media")
            {
                Console.WriteLine("\n--- IMFMediaEngine Dual-Mode Verification Suite ---");
                report.MediaVerification = MediaEngineVerificationSuite.Run(backend, outputDir);
                Console.WriteLine($"  Passed: {report.MediaVerification.Passed}/{report.MediaVerification.TotalCases} ({report.MediaVerification.ElapsedMs:F2} ms)");
                foreach (var d in report.MediaVerification.Details)
                    Console.WriteLine($"  {d}");
                if (report.MediaVerification.Failed > 0)
                {
                    exitCode = 1;
                    foreach (var f in report.MediaVerification.Failures)
                        Console.Error.WriteLine($"  {f}");
                }
            }

            if (mode is "all" or "colorfont")
            {
                Console.WriteLine("\n--- Color Font & DirectWrite Fallback Verification Suite ---");
                report.ColorFontVerification = ColorFontVerificationSuite.Run(backend, outputDir);
                Console.WriteLine($"  Passed: {report.ColorFontVerification.Passed}/{report.ColorFontVerification.TotalCases} ({report.ColorFontVerification.ElapsedMs:F2} ms)");
                if (report.ColorFontVerification.Failed > 0)
                {
                    exitCode = 1;
                    foreach (var f in report.ColorFontVerification.Failures)
                        Console.Error.WriteLine($"  FAIL: {f}");
                }
            }

            if (mode is "all" or "visual")
            {
                Console.WriteLine("\n--- Visual Correctness Captures ---");
                foreach (var scene in CorrectnessScenes.GetAll())
                {
                    if (!string.IsNullOrWhiteSpace(filter) &&
                        !scene.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                        continue;

                    CaptureScene(scene, scenesDir, report.CapturedScenes);
                }

                if (!string.IsNullOrEmpty(compareDir))
                {
                    Console.WriteLine($"\n--- Visual Comparison vs Baseline ({compareDir}) ---");
                    Directory.CreateDirectory(diffsDir);
                    string baselineScenesDir = Path.Combine(compareDir, "scenes");
                    foreach (var captureName in report.CapturedScenes)
                    {
                        string basePng = Path.Combine(baselineScenesDir, captureName + ".png");
                        string candPng = Path.Combine(scenesDir, captureName + ".png");
                        if (!File.Exists(basePng) || !File.Exists(candPng)) continue;

                        string diffPng = Path.Combine(diffsDir, captureName + "_diff.png");
                        var diff = ImageCaptureAndCompare.ComparePngs(captureName, basePng, candPng, diffPng);
                        report.VisualDiffs.Add(diff);
                        Console.WriteLine($"  {captureName,-40} SSIM={diff.Ssim:F5}  PSNR={diff.PsnrDb,5:F1} dB  MaxDelta={diff.MaxChannelDelta,3}  DiffPx={diff.DifferingPixelPercent:F2}%");
                    }
                }
            }

            if (mode is "all" or "bench")
            {
                Console.WriteLine("\n--- Performance Benchmarks ---");
                report.Benchmarks = PerformanceBenchmarks.RunAll(frames, filter, backend, wpfgfxPath);
                foreach (var b in report.Benchmarks)
                {
                    Console.WriteLine($"  {b.Name,-32} Mean={b.MeanFrameMs,7:F2} ms  P50={b.P50FrameMs,7:F2} ms  P95={b.P95FrameMs,7:F2} ms  FPS={b.Fps,7:F1}  CPU={b.ProcessCpuMsPerFrame,6:F2} ms/f  Mem={b.PrivateMemoryMb,5:F1} MB");
                }
            }

            string jsonPath = Path.Combine(outputDir, "results.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));

            string mdPath = Path.Combine(outputDir, "report.md");
            File.WriteAllText(mdPath, FormatMarkdownReport(report));

            var d3d12Errors = WpfRenderBench.Interop.NativeD3D.CheckWpfD3D12InfoQueueErrors();
            Console.WriteLine($"D3D12 Debug Layer: {d3d12Errors.Count} error/corruption message(s)");
            foreach (var err in d3d12Errors)
            {
                Console.Error.WriteLine($"  D3D12 ERROR: {err}");
                exitCode = 1;
            }

            Console.WriteLine($"\nSaved report: {mdPath}");
            app.Shutdown(exitCode);
            return exitCode;
        }

        private static void CaptureScene(VisualSceneDefinition scene, string scenesDir, List<string> capturedNames)
        {
            Window? backdrop = null;
            if (scene.IsLayeredTransparentWindow)
            {
                backdrop = new Window
                {
                    Width = scene.Width, Height = scene.Height,
                    Left = 80, Top = 80,
                    WindowStyle = WindowStyle.None,
                    ResizeMode = ResizeMode.NoResize,
                    ShowInTaskbar = false,
                    Background = new LinearGradientBrush(Color.FromRgb(255, 195, 70), Color.FromRgb(65, 195, 225), 0),
                };
                backdrop.Show();
                PumpFrames(3);
            }

            var content = scene.BuildContent();
            var win = new Window
            {
                Title = scene.Name,
                Width = scene.Width,
                Height = scene.Height,
                Left = 80,
                Top = 80,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = scene.IsLayeredTransparentWindow,
                Background = scene.IsLayeredTransparentWindow ? Brushes.Transparent : Brushes.White,
                ShowInTaskbar = false,
                Topmost = true,
                Content = content,
            };

            win.Show();
            PumpFrames(6);
            Thread.Sleep(60); // allow DWM composition flip to settle
            PumpFrames(2);

            // 1. Capture live composited HWND screen pixels (exercises DWM/WUC SwapChain & AllowsTransparency!)
            var hwndBmp = ImageCaptureAndCompare.CaptureWindowScreen(win);
            if (hwndBmp != null)
            {
                string hwndName = scene.Name + "_hwnd";
                ImageCaptureAndCompare.SavePng(hwndBmp, Path.Combine(scenesDir, hwndName + ".png"));
                capturedNames.Add(hwndName);
            }

            // 2. Capture RenderTargetBitmap (exercises offscreen BitmapRenderTarget!)
            if (scene.IsLayeredTransparentWindow)
            {
                // Also render the layered scene composited over its gradient backdrop into an RTB for deterministic golden comparison
                var comp = new Grid
                {
                    Width = scene.Width,
                    Height = scene.Height,
                    Background = new LinearGradientBrush(Color.FromRgb(255, 195, 70), Color.FromRgb(65, 195, 225), 0),
                };
                win.Content = null;
                comp.Children.Add(content);
                comp.Measure(new Size(scene.Width, scene.Height));
                comp.Arrange(new Rect(0, 0, scene.Width, scene.Height));
                comp.UpdateLayout();
                var rtbBmp = ImageCaptureAndCompare.RenderVisualToBitmap(comp, scene.Width, scene.Height);
                string rtbName = scene.Name + "_rtb";
                ImageCaptureAndCompare.SavePng(rtbBmp, Path.Combine(scenesDir, rtbName + ".png"));
                capturedNames.Add(rtbName);
            }
            else
            {
                var rtbBmp = ImageCaptureAndCompare.RenderVisualToBitmap(content, scene.Width, scene.Height);
                string rtbName = scene.Name + "_rtb";
                ImageCaptureAndCompare.SavePng(rtbBmp, Path.Combine(scenesDir, rtbName + ".png"));
                capturedNames.Add(rtbName);
            }

            Console.WriteLine($"  Captured {scene.Name} (hwnd={(hwndBmp != null ? "ok" : "skip")}, rtb=ok)");

            win.Close();
            backdrop?.Close();
            PumpFrames(2);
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

        private static void RunInteractiveViewer(Application app, string backend)
        {
            var scenes = CorrectnessScenes.GetAll();
            var list = new ListBox { Width = 260, Margin = new Thickness(8) };
            foreach (var s in scenes) list.Items.Add(s.Name);

            var host = new ContentControl { Margin = new Thickness(8) };
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedIndex >= 0)
                    host.Content = scenes[list.SelectedIndex].BuildContent();
            };

            var root = new DockPanel();
            DockPanel.SetDock(list, Dock.Left);
            root.Children.Add(list);
            root.Children.Add(new Viewbox { Child = host });

            var win = new Window
            {
                Title = $"WpfRenderBench Interactive ({backend}) - {FindLoadedModule("wpfgfx_cor3.dll")}",
                Width = 1120,
                Height = 680,
                Content = root,
            };
            list.SelectedIndex = 0;
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            app.Run(win);
        }

        private static List<string> FindAllLoadedModules(string dllName)
        {
            var result = new List<string>();
            using var proc = Process.GetCurrentProcess();
            foreach (ProcessModule mod in proc.Modules)
            {
                if (string.Equals(Path.GetFileName(mod.FileName), dllName, StringComparison.OrdinalIgnoreCase))
                    result.Add(mod.FileName);
            }
            return result;
        }

        private static string FindLoadedModule(string dllName)
        {
            return FindAllLoadedModules(dllName).FirstOrDefault() ?? "(not loaded)";
        }

        private static string FormatMarkdownReport(RunReport r)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# WpfRenderBench Report — `{r.Backend}`");
            sb.AppendLine();
            sb.AppendLine($"- **Timestamp (UTC)**: `{r.TimestampUtc}`");
            sb.AppendLine($"- **Loaded `wpfgfx_cor3.dll`**: `{r.LoadedWpfGfxPath}`");
            sb.AppendLine($"- **Rendering Tier**: `{r.RenderingTier}` | **ProcessRenderMode**: `{r.ProcessRenderMode}`");
            sb.AppendLine($"- **OS**: `{r.OsVersion}`");
            sb.AppendLine();

            if (r.HitTest != null)
            {
                sb.AppendLine("## Geometry Hit-Test Parity");
                sb.AppendLine($"- Passed: **{r.HitTest.Passed} / {r.HitTest.TotalCases}** in `{r.HitTest.ElapsedMs:F2} ms`");
                foreach (var fail in r.HitTest.Failures)
                    sb.AppendLine($"  - FAIL: `{fail}`");
                sb.AppendLine();
            }

            if (r.WucVerification != null)
            {
                sb.AppendLine("## WUC Stage 2 & No-Redirection Verification");
                sb.AppendLine($"- Passed: **{r.WucVerification.Passed} / {r.WucVerification.TotalCases}** in `{r.WucVerification.ElapsedMs:F2} ms`");
                foreach (var detail in r.WucVerification.Details)
                    sb.AppendLine($"  - {detail}");
                foreach (var fail in r.WucVerification.Failures)
                    sb.AppendLine($"  - **{fail}**");
                sb.AppendLine();
            }

            if (r.MediaVerification != null)
            {
                sb.AppendLine("## IMFMediaEngine Dual-Mode Verification");
                sb.AppendLine($"- Passed: **{r.MediaVerification.Passed} / {r.MediaVerification.TotalCases}** in `{r.MediaVerification.ElapsedMs:F2} ms`");
                foreach (var detail in r.MediaVerification.Details)
                    sb.AppendLine($"  - {detail}");
                foreach (var fail in r.MediaVerification.Failures)
                    sb.AppendLine($"  - **{fail}**");
                sb.AppendLine();
            }

            if (r.VisualDiffs.Count > 0)
            {
                sb.AppendLine("## Visual Comparison vs Baseline");
                sb.AppendLine("| Scene | SSIM | PSNR (dB) | MAE | Max Δ | Diff Pixels % |");
                sb.AppendLine("|---|---:|---:|---:|---:|---:|");
                foreach (var d in r.VisualDiffs)
                {
                    sb.AppendLine($"| `{d.SceneName}` | {d.Ssim:F5} | {d.PsnrDb:F2} | {d.MeanAbsError:F3} | {d.MaxChannelDelta} | {d.DifferingPixelPercent:F3}% |");
                }
                sb.AppendLine();
            }

            if (r.Benchmarks.Count > 0)
            {
                sb.AppendLine("## Performance Benchmarks");
                sb.AppendLine("| Benchmark | Category | Mean (ms) | P50 (ms) | P95 (ms) | P99 (ms) | FPS / Rate | CPU (ms/f) | Mem (MB) |");
                sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---:|");
                foreach (var b in r.Benchmarks)
                {
                    sb.AppendLine($"| `{b.Name}` | {b.Category} | {b.MeanFrameMs:F2} | {b.P50FrameMs:F2} | {b.P95FrameMs:F2} | {b.P99FrameMs:F2} | {b.Fps:F1} | {b.ProcessCpuMsPerFrame:F2} | {b.PrivateMemoryMb:F1} |");
                }
            }

            return sb.ToString();
        }
    }
}
