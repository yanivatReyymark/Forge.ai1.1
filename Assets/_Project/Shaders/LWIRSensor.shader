Shader "Hidden/LWIRSensor"
{
    // Sensor model for the LWIR camera. Two passes, both run with Graphics.Blit:
    //
    //   Pass 0  scene temperature (float, supersampled)  ->  RAW counts (float, sensor resolution)
    //           optics PSF + pixel integration, fixed-pattern noise, temporal noise (NETD),
    //           bad pixels, quantisation to the ADC range.
    //   Pass 1  RAW counts  ->  8-bit display
    //           central crop (the display window), AGC window, polarity, optional palette.
    //   Pass 2  RAW counts  ->  RAW counts with bad pixels replaced (optional, before AGC/display)
    //           the camera's bad-pixel replacement: each stuck pixel takes the mean of its working
    //           8-neighbours. Uses the same per-pixel hash as pass 0, i.e. the factory bad-pixel map.
    //
    // No radiometry yet: counts are a linear function of apparent temperature
    // (_TminC, _CountsPerK). The radiometry stage replaces that one line with a Planck integral
    // over the 8-12 um band.
    Properties
    {
        _MainTex ("Source", 2D) = "black" {}
        _PaletteLUT ("Palette", 2D) = "white" {}
    }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // ------------------------------------------------------------------ pass 0: sensor
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragSensor
            #pragma target 3.5
            #include "UnityCG.cginc"

            sampler2D _MainTex;

            float4 _SensorRes;        // xy = width, height in pixels
            float  _Supersample;
            float  _PsfSigmaPx;
            float  _NetdK;
            float  _FpnOffsetK;
            float  _ColumnNoiseK;
            float  _GainSigma;
            float  _BadPixelFraction;
            float  _FrameSeed;
            float  _TminC;
            float  _CountsPerK;
            float  _MaxCounts;
            float  _RefTempC;
            float  _FlipY;

            uint Hash(uint x)
            {
                x ^= x >> 16; x *= 0x7feb352du;
                x ^= x >> 15; x *= 0x846ca68bu;
                x ^= x >> 16;
                return x;
            }

            // Uniform in [0,1)
            float Rand01(uint s) { return (Hash(s) >> 8) * (1.0 / 16777216.0); }

            // Standard normal (Box-Muller)
            float Gauss(uint s)
            {
                float u1 = max(Rand01(s), 1e-6);
                float u2 = Rand01(s ^ 0x9e3779b9u);
                return sqrt(-2.0 * log(u1)) * cos(6.2831853 * u2);
            }

            float4 fragSensor(v2f_img i) : SV_Target
            {
                float2 uvIn = float2(i.uv.x, lerp(i.uv.y, 1.0 - i.uv.y, _FlipY));

                float2 pix = floor(uvIn * _SensorRes.xy);
                float2 centre = pix + 0.5;

                // Optics + detector: Gaussian PSF convolved with the pixel's own area. The taps
                // sit on the supersampled grid, so the tap spacing already integrates over the
                // pixel and only the PSF's variance has to be widened by the box's 1/12.
                int n = (int)clamp(3.0 * _Supersample, 1.0, 12.0);
                float step = 1.0 / _Supersample;
                float sigma2 = _PsfSigmaPx * _PsfSigmaPx + (1.0 / 12.0);
                float sum = 0.0;
                float wsum = 0.0;
                for (int ix = 0; ix < n; ix++)
                {
                    for (int iy = 0; iy < n; iy++)
                    {
                        float2 off = (float2(ix, iy) - 0.5 * (n - 1)) * step;
                        float w = exp(-dot(off, off) / (2.0 * sigma2));
                        float2 uv = (centre + off) / _SensorRes.xy;
                        sum += w * tex2Dlod(_MainTex, float4(uv, 0, 0)).r;
                        wsum += w;
                    }
                }
                float T = sum / wsum;

                // Noise. The "fixed" terms are seeded by pixel / column only, so they are the same
                // every frame; the temporal term is re-seeded each frame.
                uint pid = (uint)pix.y * (uint)_SensorRes.x + (uint)pix.x;
                float offsetK = Gauss(pid ^ 0x68bc21ebu) * _FpnOffsetK;
                float columnK = Gauss((uint)pix.x ^ 0x02e5be93u) * _ColumnNoiseK;
                float gain    = 1.0 + Gauss(pid ^ 0x967a889bu) * _GainSigma;
                float temporalK = Gauss(pid + (uint)_FrameSeed * 2654435761u) * _NetdK;

                float Tm = _RefTempC + (T - _RefTempC) * gain + offsetK + columnK + temporalK;

                // ADC
                float counts = round(clamp((Tm - _TminC) * _CountsPerK, 0.0, _MaxCounts));

                // Uncorrected bad pixels: stuck cold or stuck hot, fixed per pixel.
                if (Rand01(pid ^ 0x1b873593u) < _BadPixelFraction)
                    counts = (Rand01(pid ^ 0xcc9e2d51u) > 0.5) ? _MaxCounts : 0.0;

                return float4(counts, 0, 0, 1);
            }
            ENDCG
        }

        // ------------------------------------------------------------------ pass 1: display
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragDisplay
            #pragma target 3.5
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _PaletteLUT;
            sampler2D _EqLut;
            float  _EqStrength;

            float4 _DisplayCrop;      // xy = fraction of the sensor frame the display window covers
            float  _AgcLow;
            float  _AgcHigh;
            float  _WhiteHot;
            float  _UsePalette;
            float  _EncodeSRGB;       // 1 when the display target is sRGB in a linear-colour project

            float4 fragDisplay(v2f_img i) : SV_Target
            {
                float2 uv = 0.5 + (i.uv - 0.5) * _DisplayCrop.xy;
                float counts = tex2D(_MainTex, uv).r;

                float g = saturate((counts - _AgcLow) / max(_AgcHigh - _AgcLow, 1.0));
                g = lerp(g, tex2Dlod(_EqLut, float4(g * 255.0 / 256.0 + 0.5 / 256.0, 0.5, 0, 0)).r, _EqStrength);
                g = lerp(1.0 - g, g, _WhiteHot);

                float3 col;
                if (_UsePalette > 0.5)
                    col = tex2D(_PaletteLUT, float2(g, 0.5)).rgb;
                else
                {
                    col = g.xxx;
                    // Grey levels are meant as stored byte values; an sRGB target would
                    // re-encode them, so pre-decode.
                    if (_EncodeSRGB > 0.5) col = GammaToLinearSpace(col);
                }
                return float4(col, 1.0);
            }
            ENDCG
        }

        // ------------------------------------------------------------------ pass 2: bad-pixel correction
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment fragCorrect
            #pragma target 3.5
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _SensorRes;        // xy = width, height in pixels
            float  _BadPixelFraction;

            // Same hash as pass 0, so the bad-pixel map matches exactly.
            uint Hash(uint x)
            {
                x ^= x >> 16; x *= 0x7feb352du;
                x ^= x >> 15; x *= 0x846ca68bu;
                x ^= x >> 16;
                return x;
            }
            float Rand01(uint s) { return (Hash(s) >> 8) * (1.0 / 16777216.0); }

            bool IsBad(int2 p)
            {
                uint pid = (uint)p.y * (uint)_SensorRes.x + (uint)p.x;
                return Rand01(pid ^ 0x1b873593u) < _BadPixelFraction;
            }

            float Fetch(int2 p)
            {
                return tex2Dlod(_MainTex, float4((p + 0.5) / _SensorRes.xy, 0, 0)).r;
            }

            float4 fragCorrect(v2f_img i) : SV_Target
            {
                int2 res = (int2)_SensorRes.xy;
                int2 p = (int2)floor(i.uv * _SensorRes.xy);
                float c = Fetch(p);
                if (!IsBad(p))
                    return float4(c, 0, 0, 1);

                float sum = 0.0;
                float n = 0.0;
                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int2 q = p + int2(dx, dy);
                        if ((dx == 0 && dy == 0) || q.x < 0 || q.y < 0 || q.x >= res.x || q.y >= res.y || IsBad(q))
                            continue;
                        sum += Fetch(q);
                        n += 1.0;
                    }
                }
                return float4(n > 0.0 ? round(sum / n) : c, 0, 0, 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
