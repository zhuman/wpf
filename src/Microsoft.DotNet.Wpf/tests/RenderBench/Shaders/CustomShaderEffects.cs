using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace WpfRenderBench.Shaders
{
    /// <summary>
    /// Compiled ps_2_0 ShaderEffect exercising register(s0), register(c0) Color, and register(c1) double.
    /// </summary>
    public sealed class InvertTintEffect : ShaderEffect
    {
        private static readonly PixelShader s_shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/WpfRenderBench;component/Shaders/InvertTint.ps")
        };

        public static readonly DependencyProperty InputProperty =
            RegisterPixelShaderSamplerProperty(nameof(Input), typeof(InvertTintEffect), 0);

        public static readonly DependencyProperty TintColorProperty =
            DependencyProperty.Register(
                nameof(TintColor),
                typeof(Color),
                typeof(InvertTintEffect),
                new UIPropertyMetadata(Color.FromArgb(255, 255, 220, 140), PixelShaderConstantCallback(0)));

        public static readonly DependencyProperty StrengthProperty =
            DependencyProperty.Register(
                nameof(Strength),
                typeof(double),
                typeof(InvertTintEffect),
                new UIPropertyMetadata(0.85, PixelShaderConstantCallback(1)));

        public InvertTintEffect()
        {
            PixelShader = s_shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(TintColorProperty);
            UpdateShaderValue(StrengthProperty);
        }

        public Brush Input
        {
            get => (Brush)GetValue(InputProperty);
            set => SetValue(InputProperty, value);
        }

        public Color TintColor
        {
            get => (Color)GetValue(TintColorProperty);
            set => SetValue(TintColorProperty, value);
        }

        public double Strength
        {
            get => (double)GetValue(StrengthProperty);
            set => SetValue(StrengthProperty, value);
        }
    }

    /// <summary>
    /// Compiled ps_3_0 ShaderEffect exercising trigonometric UV distortion and multi-tap chromatic sampling.
    /// </summary>
    public sealed class WaveDistortEffect : ShaderEffect
    {
        private static readonly PixelShader s_shader = new PixelShader
        {
            UriSource = new Uri("pack://application:,,,/WpfRenderBench;component/Shaders/WaveDistort.ps")
        };

        public static readonly DependencyProperty InputProperty =
            RegisterPixelShaderSamplerProperty(nameof(Input), typeof(WaveDistortEffect), 0);

        public static readonly DependencyProperty PhaseProperty =
            DependencyProperty.Register(
                nameof(Phase),
                typeof(double),
                typeof(WaveDistortEffect),
                new UIPropertyMetadata(0.7, PixelShaderConstantCallback(0)));

        public static readonly DependencyProperty AmplitudeProperty =
            DependencyProperty.Register(
                nameof(Amplitude),
                typeof(double),
                typeof(WaveDistortEffect),
                new UIPropertyMetadata(0.012, PixelShaderConstantCallback(1)));

        public static readonly DependencyProperty FrequencyProperty =
            DependencyProperty.Register(
                nameof(Frequency),
                typeof(double),
                typeof(WaveDistortEffect),
                new UIPropertyMetadata(18.0, PixelShaderConstantCallback(2)));

        public static readonly DependencyProperty ChromaticShiftProperty =
            DependencyProperty.Register(
                nameof(ChromaticShift),
                typeof(double),
                typeof(WaveDistortEffect),
                new UIPropertyMetadata(0.004, PixelShaderConstantCallback(3)));

        public WaveDistortEffect()
        {
            PixelShader = s_shader;
            UpdateShaderValue(InputProperty);
            UpdateShaderValue(PhaseProperty);
            UpdateShaderValue(AmplitudeProperty);
            UpdateShaderValue(FrequencyProperty);
            UpdateShaderValue(ChromaticShiftProperty);
        }

        public Brush Input
        {
            get => (Brush)GetValue(InputProperty);
            set => SetValue(InputProperty, value);
        }

        public double Phase
        {
            get => (double)GetValue(PhaseProperty);
            set => SetValue(PhaseProperty, value);
        }

        public double Amplitude
        {
            get => (double)GetValue(AmplitudeProperty);
            set => SetValue(AmplitudeProperty, value);
        }

        public double Frequency
        {
            get => (double)GetValue(FrequencyProperty);
            set => SetValue(FrequencyProperty, value);
        }

        public double ChromaticShift
        {
            get => (double)GetValue(ChromaticShiftProperty);
            set => SetValue(ChromaticShiftProperty, value);
        }
    }
}
