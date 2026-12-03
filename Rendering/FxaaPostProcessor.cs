using Gearlight.Localization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Gearlight.Rendering;

/// <summary>
/// Lean DirectX 11 GPU Anti-Aliasing &amp; Super-Resolution pipeline:
///   1) PSPureContourAA (1:1 native, 1-2 passes): 16-step FXAA 3.11 + 45-deg diagonal contour smoothing
///   2) PSEdgeDirectedUpscale (outW x outH): AMD FSR 1.0 EASU 12-tap anisotropic Lanczos2 upscale
///   3) PSFinalPolish (outW x outH): 16-step + diagonal polish, interior-only CAS sharpening, and horizontal edge feathering
/// </summary>
public sealed unsafe class FxaaPostProcessor : IDisposable
{
    private const string ShaderSource = """
        Texture2D srcTex : register(t0);
        SamplerState linearSampler : register(s0);

        cbuffer FxaaParams : register(b0)
        {
            float2 rcpNative;
            float2 rcpOut;
            float subpixQuality;
            float edgeThreshold;
            float edgeThresholdMin;
            float sharpen;
            float featherWidth;
            float3 _pad;
        };

        struct VSOut
        {
            float4 pos : SV_POSITION;
            float2 uv  : TEXCOORD0;
        };

        VSOut VSMain(uint id : SV_VertexID)
        {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.uv = uv;
            o.pos = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
            return o;
        }

        float CatmullRom(float x)
        {
            x = abs(x);
            if (x < 1.0) return (1.5 * x - 2.5) * x * x + 1.0;
            if (x < 2.0) return ((-0.5 * x + 2.5) * x - 4.0) * x + 2.0;
            return 0.0;
        }

        // Supersample resolve (native N× CharaView -> display size): Catmull-Rom downscale kernel stretched by the
        // downscale ratio (radius 2 output px), evaluated on every source texel. Keeps small details crisp when the camera
        // is far away, while the extra real samples provide geometric AA. Anti-ringing clamp to the +/-1 output px
        // neighbourhood removes halos around the silhouette.
        float4 PSSupersampleResolve(VSOut inp) : SV_TARGET
        {
            float2 srcSize = 1.0 / rcpNative;
            float2 ratio = max(rcpOut / rcpNative, float2(1.0, 1.0));
            float2 srcPos = inp.uv * srcSize - 0.5;
            float2 radius = min(2.0 * ratio, float2(12.0, 12.0));
            int2 lo = int2(ceil(srcPos - radius));
            int2 hi = int2(floor(srcPos + radius));
            int2 maxTexel = int2(srcSize) - 1;

            float3 sum = float3(0.0, 0.0, 0.0);
            float wSum = 0.0;
            float3 nMin = float3(1e9, 1e9, 1e9);
            float3 nMax = float3(-1e9, -1e9, -1e9);

            [loop] for (int y = lo.y; y <= hi.y; y++)
            {
                float dy = (y - srcPos.y) / ratio.y;
                float wy = CatmullRom(dy);
                [loop] for (int x = lo.x; x <= hi.x; x++)
                {
                    float dx = (x - srcPos.x) / ratio.x;
                    float3 c = srcTex.Load(int3(clamp(int2(x, y), int2(0, 0), maxTexel), 0)).rgb;
                    float w = CatmullRom(dx) * wy;
                    sum += c * w;
                    wSum += w;
                    if (abs(dx) < 1.0 && abs(dy) < 1.0)
                    {
                        nMin = min(nMin, c);
                        nMax = max(nMax, c);
                    }
                }
            }

            float3 col = sum / max(wSum, 1e-4);
            return float4(clamp(col, nMin, nMax), 1.0);
        }

        float FxaaLuma(float3 rgb)
        {
            return sqrt(max(0.0, dot(rgb, float3(0.299, 0.587, 0.114))));
        }

        float3 RunFxaaCore(float2 uv, float2 rcpStep, int maxSteps, bool doDiagonal)
        {
            float3 rgbM = srcTex.SampleLevel(linearSampler, uv, 0).rgb;

            float3 rgbNW = srcTex.SampleLevel(linearSampler, uv + float2(-1.0, -1.0) * rcpStep, 0).rgb;
            float3 rgbNE = srcTex.SampleLevel(linearSampler, uv + float2( 1.0, -1.0) * rcpStep, 0).rgb;
            float3 rgbSW = srcTex.SampleLevel(linearSampler, uv + float2(-1.0,  1.0) * rcpStep, 0).rgb;
            float3 rgbSE = srcTex.SampleLevel(linearSampler, uv + float2( 1.0,  1.0) * rcpStep, 0).rgb;

            float3 rgbN = srcTex.SampleLevel(linearSampler, uv + float2( 0.0, -1.0) * rcpStep, 0).rgb;
            float3 rgbS = srcTex.SampleLevel(linearSampler, uv + float2( 0.0,  1.0) * rcpStep, 0).rgb;
            float3 rgbW = srcTex.SampleLevel(linearSampler, uv + float2(-1.0,  0.0) * rcpStep, 0).rgb;
            float3 rgbE = srcTex.SampleLevel(linearSampler, uv + float2( 1.0,  0.0) * rcpStep, 0).rgb;

            float lumaM  = FxaaLuma(rgbM);
            float lumaN  = FxaaLuma(rgbN);
            float lumaS  = FxaaLuma(rgbS);
            float lumaW  = FxaaLuma(rgbW);
            float lumaE  = FxaaLuma(rgbE);
            float lumaNW = FxaaLuma(rgbNW);
            float lumaNE = FxaaLuma(rgbNE);
            float lumaSW = FxaaLuma(rgbSW);
            float lumaSE = FxaaLuma(rgbSE);

            float rangeMin = min(lumaM, min(min(lumaN, lumaS), min(lumaW, lumaE)));
            float rangeMax = max(lumaM, max(max(lumaN, lumaS), max(lumaW, lumaE)));
            float lumaRange = rangeMax - rangeMin;

            float3 cMin = min(rgbM, min(min(rgbN, rgbS), min(rgbW, rgbE)));
            float3 cMax = max(rgbM, max(max(rgbN, rgbS), max(rgbW, rgbE)));
            float3 cDiff = cMax - cMin;
            float chromaRange = max(cDiff.r, max(cDiff.g, cDiff.b));
            float range = max(lumaRange, chromaRange * 0.85);

            if (range < max(edgeThresholdMin, rangeMax * edgeThreshold))
                return rgbM;

            float lumaL = (lumaN + lumaS + lumaW + lumaE) * 0.25;
            float blendL = max(0.0, (abs(lumaL - lumaM) / max(range, 1e-5)) - 0.08) * (1.0 / 0.92);
            blendL = min(subpixQuality, blendL * blendL);

            float edgeHorz =
                abs((0.25 * lumaNW) + (-0.5 * lumaN) + (0.25 * lumaNE)) +
                abs((0.50 * lumaW ) + (-1.0 * lumaM) + (0.50 * lumaE )) +
                abs((0.25 * lumaSW) + (-0.5 * lumaS) + (0.25 * lumaSE));
            float edgeVert =
                abs((0.25 * lumaNW) + (-0.5 * lumaW) + (0.25 * lumaSW)) +
                abs((0.50 * lumaN ) + (-1.0 * lumaM) + (0.50 * lumaS )) +
                abs((0.25 * lumaNE) + (-0.5 * lumaE) + (0.25 * lumaSE));

            bool isHorizontal = edgeHorz >= edgeVert;
            float luma1 = isHorizontal ? lumaN : lumaW;
            float luma2 = isHorizontal ? lumaS : lumaE;
            float grad1 = abs(luma1 - lumaM);
            float grad2 = abs(luma2 - lumaM);
            bool is1Steepest = grad1 >= grad2;
            float gradScaled = 0.25 * max(grad1, grad2);

            float stepLength = isHorizontal ? rcpStep.y : rcpStep.x;
            float lumaLocalAvg = is1Steepest ? 0.5 * (luma1 + lumaM) : 0.5 * (luma2 + lumaM);
            if (is1Steepest) stepLength = -stepLength;

            float2 currentUv = uv;
            if (isHorizontal) currentUv.y += stepLength * 0.5;
            else              currentUv.x += stepLength * 0.5;

            float2 offset = isHorizontal ? float2(rcpStep.x, 0.0) : float2(0.0, rcpStep.y);
            float2 uv1 = currentUv - offset;
            float2 uv2 = currentUv + offset;

            float lumaEnd1 = FxaaLuma(srcTex.SampleLevel(linearSampler, uv1, 0).rgb) - lumaLocalAvg;
            float lumaEnd2 = FxaaLuma(srcTex.SampleLevel(linearSampler, uv2, 0).rgb) - lumaLocalAvg;
            bool reached1 = abs(lumaEnd1) >= gradScaled;
            bool reached2 = abs(lumaEnd2) >= gradScaled;

            for (int i = 0; i < maxSteps; i++)
            {
                float mult = (i < 5) ? 1.0 : (i < 10 ? 1.5 : 2.0);
                if (!reached1)
                {
                    uv1 -= offset * mult;
                    lumaEnd1 = FxaaLuma(srcTex.SampleLevel(linearSampler, uv1, 0).rgb) - lumaLocalAvg;
                    reached1 = abs(lumaEnd1) >= gradScaled;
                }
                if (!reached2)
                {
                    uv2 += offset * mult;
                    lumaEnd2 = FxaaLuma(srcTex.SampleLevel(linearSampler, uv2, 0).rgb) - lumaLocalAvg;
                    reached2 = abs(lumaEnd2) >= gradScaled;
                }
                if (reached1 && reached2) break;
            }

            float dist1 = isHorizontal ? (uv.x - uv1.x) : (uv.y - uv1.y);
            float dist2 = isHorizontal ? (uv2.x - uv.x) : (uv2.y - uv.y);
            bool dir1 = dist1 < dist2;
            float distFinal = min(dist1, dist2);
            float edgeThickness = dist1 + dist2;
            float pixelOffset = -distFinal / max(edgeThickness, 1e-5) + 0.5;

            bool isLumaCenterSmaller = lumaM < lumaLocalAvg;
            bool correctVariation = ((dir1 ? lumaEnd1 : lumaEnd2) < 0.0) != isLumaCenterSmaller;
            float finalOffset = max(correctVariation ? pixelOffset : 0.0, blendL);

            float2 finalUv = uv;
            if (isHorizontal) finalUv.y += finalOffset * stepLength;
            else              finalUv.x += finalOffset * stepLength;

            float3 outCol = srcTex.SampleLevel(linearSampler, finalUv, 0).rgb;

            if (doDiagonal)
            {
                float crossDiag1 = abs(0.5 * lumaN + 0.5 * lumaE - 0.5 * lumaW - 0.5 * lumaS)
                                 + 0.5 * abs(lumaNE - lumaM) + 0.5 * abs(lumaSW - lumaM);
                float crossDiag2 = abs(0.5 * lumaN + 0.5 * lumaW - 0.5 * lumaE - 0.5 * lumaS)
                                 + 0.5 * abs(lumaNW - lumaM) + 0.5 * abs(lumaSE - lumaM);
                float maxDiag = max(crossDiag1, crossDiag2);
                float maxOrtho = max(edgeHorz, edgeVert);

                if (maxDiag > maxOrtho * 1.15)
                {
                    float2 diagDir = (crossDiag1 >= crossDiag2) ? float2(1.0, 1.0) : float2(1.0, -1.0);
                    float3 d1 = srcTex.SampleLevel(linearSampler, uv - diagDir * (0.45 * rcpStep), 0).rgb;
                    float3 d2 = srcTex.SampleLevel(linearSampler, uv + diagDir * (0.45 * rcpStep), 0).rgb;
                    float3 diagBlend = (d1 + d2) * 0.5;
                    float diagW = min(0.50, saturate((maxDiag - maxOrtho * 1.15) / max(maxDiag, 1e-5)) * 0.55);
                    outCol = lerp(outCol, diagBlend, diagW);
                }
            }

            return outCol;
        }

        float4 PSPureContourAA(VSOut inp) : SV_TARGET
        {
            return float4(RunFxaaCore(inp.uv, rcpNative, 16, true), 1.0);
        }

        void EasuAccumEdge(
            inout float2 dir,
            inout float lenSum,
            float bilW,
            float lP,
            float lL,
            float lR,
            float lT,
            float lB)
        {
            float dirX = lR - lL;
            float dirY = lB - lT;
            float lenX = clamp(abs(dirX) / max(max(abs(lR - lP), abs(lP - lL)), 1e-4), 0.0, 1.0);
            float lenY = clamp(abs(dirY) / max(max(abs(lB - lP), abs(lP - lT)), 1e-4), 0.0, 1.0);
            float contrastGate = smoothstep(0.03, 0.14, max(abs(dirX), abs(dirY)));
            float localLen = max(lenX * lenX, lenY * lenY) * contrastGate;

            dir += float2(dirX, dirY) * bilW;
            lenSum += localLen * bilW;
        }

        void EasuTap(
            inout float3 sum,
            inout float wSum,
            float2 off,
            float3 col,
            float2 normDir,
            float2 tanDir,
            float scaleNormal,
            float scaleTangent)
        {
            float dn = dot(off, normDir) * scaleNormal;
            float dt = dot(off, tanDir) * scaleTangent;
            float d2 = min(dn * dn + dt * dt, 2.0);
            float wB = 0.4 * d2 - 1.0;
            float wA = 0.5 * d2 - 1.0;
            float w = ((25.0 / 16.0) * (wB * wB) - (9.0 / 16.0)) * (wA * wA);
            sum += col * w;
            wSum += w;
        }

        float4 PSEdgeDirectedUpscale(VSOut inp) : SV_TARGET
        {
            float2 uv = inp.uv;
            float2 texSize = 1.0 / rcpNative;
            float2 p = uv * texSize - 0.5;
            float2 iBase = floor(p);
            float2 f = p - iBase;

            float3 cB = srcTex.SampleLevel(linearSampler, (iBase + float2( 0.5, -0.5)) * rcpNative, 0).rgb;
            float3 cC = srcTex.SampleLevel(linearSampler, (iBase + float2( 1.5, -0.5)) * rcpNative, 0).rgb;
            float3 cE = srcTex.SampleLevel(linearSampler, (iBase + float2(-0.5,  0.5)) * rcpNative, 0).rgb;
            float3 cF = srcTex.SampleLevel(linearSampler, (iBase + float2( 0.5,  0.5)) * rcpNative, 0).rgb;
            float3 cG = srcTex.SampleLevel(linearSampler, (iBase + float2( 1.5,  0.5)) * rcpNative, 0).rgb;
            float3 cH = srcTex.SampleLevel(linearSampler, (iBase + float2( 2.5,  0.5)) * rcpNative, 0).rgb;
            float3 cI = srcTex.SampleLevel(linearSampler, (iBase + float2(-0.5,  1.5)) * rcpNative, 0).rgb;
            float3 cJ = srcTex.SampleLevel(linearSampler, (iBase + float2( 0.5,  1.5)) * rcpNative, 0).rgb;
            float3 cK = srcTex.SampleLevel(linearSampler, (iBase + float2( 1.5,  1.5)) * rcpNative, 0).rgb;
            float3 cL = srcTex.SampleLevel(linearSampler, (iBase + float2( 2.5,  1.5)) * rcpNative, 0).rgb;
            float3 cN = srcTex.SampleLevel(linearSampler, (iBase + float2( 0.5,  2.5)) * rcpNative, 0).rgb;
            float3 cO = srcTex.SampleLevel(linearSampler, (iBase + float2( 1.5,  2.5)) * rcpNative, 0).rgb;

            float3 min4 = min(min(cF, cG), min(cJ, cK));
            float3 max4 = max(max(cF, cG), max(cJ, cK));

            float2 normDir = float2(1.0, 0.0);
            float2 tanDir  = float2(0.0, 1.0);
            float scaleNormal = 1.0;
            float scaleTangent = 1.0;

            if (edgeThreshold < 0.5)
            {
                float lF = FxaaLuma(cF);
                float lG = FxaaLuma(cG);
                float lJ = FxaaLuma(cJ);
                float lK = FxaaLuma(cK);
                float lB = FxaaLuma(cB);
                float lC = FxaaLuma(cC);
                float lE = FxaaLuma(cE);
                float lH = FxaaLuma(cH);
                float lI = FxaaLuma(cI);
                float lL = FxaaLuma(cL);
                float lN = FxaaLuma(cN);
                float lO = FxaaLuma(cO);

                float2 dir = float2(0.0, 0.0);
                float lenSum = 0.0;
                EasuAccumEdge(dir, lenSum, (1.0 - f.x) * (1.0 - f.y), lF, lE, lG, lB, lJ);
                EasuAccumEdge(dir, lenSum,        f.x  * (1.0 - f.y), lG, lF, lH, lC, lK);
                EasuAccumEdge(dir, lenSum, (1.0 - f.x) *        f.y , lJ, lI, lK, lF, lN);
                EasuAccumEdge(dir, lenSum,        f.x  *        f.y , lK, lJ, lL, lG, lO);

                float dirLen2 = dot(dir, dir);
                if (dirLen2 > 1e-6)
                {
                    normDir = dir * rsqrt(dirLen2);
                    tanDir = float2(-normDir.y, normDir.x);
                }

                float len = saturate(lenSum);
                len = len * len;
                scaleNormal  = 1.0 + 0.45 * len;
                scaleTangent = 1.0 / (1.0 + 1.15 * len);
            }

            float3 sum = float3(0.0, 0.0, 0.0);
            float wSum = 0.0;
            EasuTap(sum, wSum, float2( 0.0, -1.0) - f, cB, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 1.0, -1.0) - f, cC, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2(-1.0,  0.0) - f, cE, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 0.0,  0.0) - f, cF, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 1.0,  0.0) - f, cG, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 2.0,  0.0) - f, cH, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2(-1.0,  1.0) - f, cI, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 0.0,  1.0) - f, cJ, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 1.0,  1.0) - f, cK, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 2.0,  1.0) - f, cL, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 0.0,  2.0) - f, cN, normDir, tanDir, scaleNormal, scaleTangent);
            EasuTap(sum, wSum, float2( 1.0,  2.0) - f, cO, normDir, tanDir, scaleNormal, scaleTangent);

            float3 outCol = clamp(sum / max(wSum, 1e-5), min4, max4);
            return float4(outCol, 1.0);
        }

        float4 PSFinalPolish(VSOut inp) : SV_TARGET
        {
            float2 uv = inp.uv;
            float3 rgbM = srcTex.SampleLevel(linearSampler, uv, 0).rgb;
            float3 outCol = (subpixQuality > 0.001)
                ? RunFxaaCore(uv, rcpOut * 1.25, 16, true)
                : rgbM;

            if (sharpen > 0.001)
            {
                float3 cN = srcTex.SampleLevel(linearSampler, uv + float2( 0.0, -1.0) * rcpOut, 0).rgb;
                float3 cS = srcTex.SampleLevel(linearSampler, uv + float2( 0.0,  1.0) * rcpOut, 0).rgb;
                float3 cW = srcTex.SampleLevel(linearSampler, uv + float2(-1.0,  0.0) * rcpOut, 0).rgb;
                float3 cE = srcTex.SampleLevel(linearSampler, uv + float2( 1.0,  0.0) * rcpOut, 0).rgb;

                float lM = FxaaLuma(rgbM);
                float lN = FxaaLuma(cN);
                float lS = FxaaLuma(cS);
                float lW = FxaaLuma(cW);
                float lE = FxaaLuma(cE);

                float lMin = min(lM, min(min(lN, lS), min(lW, lE)));
                float lMax = max(lM, max(max(lN, lS), max(lW, lE)));
                float localRange = lMax - lMin;

                float sharpW = sharpen * (1.0 - smoothstep(0.10, 0.28, localRange));
                float3 minCross = min(rgbM, min(min(cN, cS), min(cW, cE)));
                float3 maxCross = max(rgbM, max(max(cN, cS), max(cW, cE)));
                float3 crossAvg = (cN + cS + cW + cE) * 0.25;
                outCol = clamp(outCol + (outCol - crossAvg) * sharpW, minCross, maxCross);
            }

            float edgeAlpha = (featherWidth > 0.0001)
                ? smoothstep(0.0, featherWidth, uv.x) * smoothstep(0.0, featherWidth, 1.0 - uv.x)
                : 1.0;

            return float4(outCol, edgeAlpha);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct FxaaCBuffer
    {
        public float RcpNativeX;
        public float RcpNativeY;
        public float RcpOutX;
        public float RcpOutY;
        public float SubpixQuality;
        public float EdgeThreshold;
        public float EdgeThresholdMin;
        public float Sharpen;
        public float FeatherWidth;
        public float Pad0;
        public float Pad1;
        public float Pad2;
    }

    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.Winapi)]
    private static extern int D3DCompile(
        byte* pSrcData,
        nuint srcDataSize,
        sbyte* pSourceName,
        void* pDefines,
        void* pInclude,
        sbyte* pEntrypoint,
        sbyte* pTarget,
        uint flags1,
        uint flags2,
        ID3DBlob** ppCode,
        ID3DBlob** ppErrorMsgs);

    private readonly IPluginLog _log;

    private ID3D11VertexShader* _vs;
    private ID3D11PixelShader* _psContour;
    private ID3D11PixelShader* _psUpscale;
    private ID3D11PixelShader* _psPolish;
    private ID3D11PixelShader* _psResolve;
    private ID3D11SamplerState* _sampler;
    private ID3D11Buffer* _cbuffer;
    private ID3D11RasterizerState* _rsState;
    private ID3D11BlendState* _blendState;
    private ID3D11DepthStencilState* _dsState;

    private ID3D11Texture2D* _natTexA;
    private ID3D11RenderTargetView* _natRtvA;
    private ID3D11ShaderResourceView* _natSrvA;

    private ID3D11Texture2D* _natTexB;
    private ID3D11RenderTargetView* _natRtvB;
    private ID3D11ShaderResourceView* _natSrvB;

    private ID3D11Texture2D* _upTex;
    private ID3D11RenderTargetView* _upRtv;
    private ID3D11ShaderResourceView* _upSrv;

    private ID3D11Texture2D* _outTex;
    private ID3D11RenderTargetView* _outRtv;
    private ID3D11ShaderResourceView* _outSrv;

    private int _natW;
    private int _natH;
    private int _outWidth;
    private int _outHeight;

    private bool _initAttempted;
    private bool _initSucceeded;
    private volatile bool _disposed;

    private volatile bool _shadersCompiled;
    private volatile bool _shadersCompileFailed;
    private byte[]? _vsBytecode;
    private byte[]? _psContourBytecode;
    private byte[]? _psUpscaleBytecode;
    private byte[]? _psPolishBytecode;
    private byte[]? _psResolveBytecode;

    public bool IsActive => _initSucceeded && _outSrv != null;
    public ImTextureID HeldOutput => _heldSrv != null ? new ImTextureID(_heldSrv) : ImTextureID.Null;
    // Copy of the last output, shown while a Try On weapon rebuilds the stage and faded out over the new render
    // (the output target itself is overwritten as soon as the new character renders, so it can't be cross-faded).
    private ID3D11Texture2D* _heldTex;
    private ID3D11RenderTargetView* _heldRtv;
    private ID3D11ShaderResourceView* _heldSrv;
    private int _heldW, _heldH;

    /// <summary>Copies the last resolved frame aside and returns it (Null when there is no output yet).</summary>
    public ImTextureID SnapshotOutput()
    {
        if (_disposed || !_initSucceeded || _outTex == null || _outWidth <= 0) return ImTextureID.Null;
        var kernelDev = Device.Instance();
        if (kernelDev == null || kernelDev->D3D11Forwarder == null || kernelDev->D3D11DeviceContext == null) return ImTextureID.Null;
        var device = (ID3D11Device*)kernelDev->D3D11Forwarder;
        var ctx = (ID3D11DeviceContext*)kernelDev->D3D11DeviceContext;
        if (_heldTex == null || _heldW != _outWidth || _heldH != _outHeight)
        {
            ReleaseHeld();
            if (!CreateTarget(device, _outWidth, _outHeight, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, out _heldTex, out _heldRtv, out _heldSrv))
            {
                ReleaseHeld();
                return ImTextureID.Null;
            }
            _heldW = _outWidth;
            _heldH = _outHeight;
        }
        ctx->CopyResource((ID3D11Resource*)_heldTex, (ID3D11Resource*)_outTex);
        return new ImTextureID(_heldSrv);
    }

    private void ReleaseHeld()
    {
        SafeRelease(ref _heldSrv);
        SafeRelease(ref _heldRtv);
        SafeRelease(ref _heldTex);
        _heldW = _heldH = 0;
    }
    private bool _lastWasSupersampled;

    public string ActivePipelineSummary => !IsActive
        ? Loc.T("Aguardando")
        : _lastWasSupersampled
            ? $"Supersampling nativo + resolve ({_natW}x{_natH} -> {_outWidth}x{_outHeight})"
            : $"FXAA + FSR ({_natW}x{_natH} -> {_outWidth}x{_outHeight})";

    public FxaaPostProcessor(IPluginLog log)
    {
        _log = log;
        _ = Task.Run(PrecompileAllShaders);
    }

    private void PrecompileAllShaders()
    {
        try
        {
            var vs = CompileShaderToBytes("VSMain", "vs_5_0", _log);
            var contour = CompileShaderToBytes("PSPureContourAA", "ps_5_0", _log);
            var upscale = CompileShaderToBytes("PSEdgeDirectedUpscale", "ps_5_0", _log);
            var polish = CompileShaderToBytes("PSFinalPolish", "ps_5_0", _log);
            var resolve = CompileShaderToBytes("PSSupersampleResolve", "ps_5_0", _log);
            if (_disposed || vs == null || contour == null || upscale == null || polish == null || resolve == null)
            {
                _shadersCompileFailed = true;
                return;
            }

            _vsBytecode = vs;
            _psContourBytecode = contour;
            _psUpscaleBytecode = upscale;
            _psPolishBytecode = polish;
            _psResolveBytecode = resolve;
            _shadersCompiled = true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Gearlight] Falha ao pré-compilar shaders HLSL em background.");
            _shadersCompileFailed = true;
        }
    }

    public ImTextureID Process(
        ImTextureID inputSrvId,
        Vector2 inputSize,
        Vector2 desiredOutSize,
        bool enabled,
        int passes = 2,
        bool featherHorizontalEdges = false)
    {
        // Native supersampled CharaView (see CharaViewSupersampler): real extra samples, so resolve-downscale instead of FXAA+FSR.
        var isSupersampled = inputSize.Y >= CharaViewSupersampler.BaseHeight * 1.2f && inputSize.Y >= desiredOutSize.Y * 0.9f;

        if ((!enabled && !featherHorizontalEdges && !isSupersampled) || _disposed || inputSrvId.IsNull || inputSize.X < 8f || inputSize.Y < 8f)
            return inputSrvId;

        var kernelDev = Device.Instance();
        if (kernelDev == null || kernelDev->D3D11Forwarder == null || kernelDev->D3D11DeviceContext == null)
            return inputSrvId;

        var device = (ID3D11Device*)kernelDev->D3D11Forwarder;
        var ctx = (ID3D11DeviceContext*)kernelDev->D3D11DeviceContext;

        if (!_initAttempted)
        {
            if (!_shadersCompiled)
            {
                if (_shadersCompileFailed)
                {
                    _initAttempted = true;
                    _initSucceeded = false;
                }
                return inputSrvId;
            }
            _initAttempted = true;
            _initSucceeded = InitializePipeline(device);
        }

        if (!_initSucceeded)
            return inputSrvId;

        var natMax = isSupersampled ? 4096 : 2048;
        var natW = Math.Clamp((int)inputSize.X, 16, natMax);
        var natH = Math.Clamp((int)inputSize.Y, 16, natMax);

        int outW, outH;
        if (isSupersampled)
        {
            outW = Math.Clamp((int)MathF.Round(desiredOutSize.X), 16, 4096);
            outH = Math.Clamp((int)MathF.Round(desiredOutSize.Y), 16, 4096);
        }
        else
        {
            var scale = Math.Max(2.0f, Math.Max(desiredOutSize.X / natW, desiredOutSize.Y / natH));
            var maxScale = Math.Min(2048f / natW, 2048f / natH);
            scale = Math.Min(scale, maxScale);
            outW = Math.Clamp((int)MathF.Round(natW * scale), Math.Min(2048, Math.Max(512, natW * 2)), 2048);
            outH = Math.Clamp((int)MathF.Round(natH * scale), Math.Min(2048, Math.Max(512, natH * 2)), 2048);
        }

        if (!EnsureOutputTargets(device, natW, natH, outW, outH, isSupersampled))
            return inputSrvId;

        ID3D11RenderTargetView* prevRtv = null;
        ID3D11DepthStencilView* prevDsv = null;
        ID3D11VertexShader* prevVs = null;
        ID3D11PixelShader* prevPs = null;
        ID3D11InputLayout* prevLayout = null;
        ID3D11RasterizerState* prevRs = null;
        ID3D11BlendState* prevBlend = null;
        ID3D11DepthStencilState* prevDs = null;
        ID3D11ShaderResourceView* prevSrv = null;
        ID3D11SamplerState* prevSamp = null;
        ID3D11Buffer* prevCb = null;
        D3D_PRIMITIVE_TOPOLOGY prevTopo = default;
        var prevBlendFactor = stackalloc float[4];
        uint prevSampleMask = 0;
        uint prevStencilRef = 0;
        uint numViewports = 1;
        D3D11_VIEWPORT prevViewport = default;

        try
        {
            ctx->OMGetRenderTargets(1, &prevRtv, &prevDsv);
            ctx->RSGetViewports(&numViewports, &prevViewport);
            ctx->RSGetState(&prevRs);
            ctx->OMGetBlendState(&prevBlend, prevBlendFactor, &prevSampleMask);
            ctx->OMGetDepthStencilState(&prevDs, &prevStencilRef);
            ctx->VSGetShader(&prevVs, null, null);
            ctx->PSGetShader(&prevPs, null, null);
            ctx->IAGetInputLayout(&prevLayout);
            ctx->IAGetPrimitiveTopology(&prevTopo);
            ctx->PSGetShaderResources(0, 1, &prevSrv);
            ctx->PSGetSamplers(0, 1, &prevSamp);
            ctx->PSGetConstantBuffers(0, 1, &prevCb);

            var samp = _sampler;
            var cb = _cbuffer;
            var zeroBlend = stackalloc float[4];
            ID3D11ShaderResourceView* nullSrv = null;

            ctx->RSSetState(_rsState);
            ctx->OMSetBlendState(_blendState, zeroBlend, 0xFFFFFFFFu);
            ctx->OMSetDepthStencilState(_dsState, 0);
            ctx->IASetInputLayout(null);
            ctx->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            ctx->VSSetShader(_vs, null, 0);
            ctx->PSSetSamplers(0, 1, &samp);
            ctx->PSSetConstantBuffers(0, 1, &cb);

            var rawSrv = (ID3D11ShaderResourceView*)inputSrvId.Handle;
            var currentSrv = rawSrv;
            var aaLevel = Math.Clamp(passes, 1, 3);

            if (isSupersampled)
            {
                _lastWasSupersampled = true;

                var ssVp = new D3D11_VIEWPORT { TopLeftX = 0, TopLeftY = 0, Width = _outWidth, Height = _outHeight, MinDepth = 0f, MaxDepth = 1f };
                ctx->RSSetViewports(1, &ssVp);

                // Pass 1: tent-filtered resolve of the N× CharaView straight to display size.
                ctx->PSSetShader(_psResolve, null, 0);
                var resCb = new FxaaCBuffer
                {
                    RcpNativeX = 1.0f / _natW,
                    RcpNativeY = 1.0f / _natH,
                    RcpOutX = 1.0f / _outWidth,
                    RcpOutY = 1.0f / _outHeight,
                };
                ctx->UpdateSubresource((ID3D11Resource*)_cbuffer, 0, null, &resCb, 0, 0);

                var ssUpRtv = _upRtv;
                var ssUpSrv = _upSrv;
                ctx->PSSetShaderResources(0, 1, &nullSrv);
                ctx->OMSetRenderTargets(1, &ssUpRtv, null);
                ctx->PSSetShaderResources(0, 1, &currentSrv);
                ctx->Draw(3, 0);

                var (ssSubpix, ssEdge) = aaLevel switch
                {
                    1 => (0.08f, 0.090f),
                    2 => (0.14f, 0.075f),
                    _ => (0.24f, 0.060f),
                };

                // Pass 2: light FXAA polish + interior-only CAS + optional edge feathering.
                ctx->PSSetShader(_psPolish, null, 0);
                var ssPolCb = new FxaaCBuffer
                {
                    RcpNativeX = 1.0f / _natW,
                    RcpNativeY = 1.0f / _natH,
                    RcpOutX = 1.0f / _outWidth,
                    RcpOutY = 1.0f / _outHeight,
                    // Gentle FXAA: only catches the few stair-steps left after the resolve (dithered hair, thin rims).
                    SubpixQuality = enabled ? ssSubpix : 0f,
                    EdgeThreshold = ssEdge,
                    EdgeThresholdMin = 0.024f,
                    Sharpen = enabled ? 0.14f : 0f,
                    FeatherWidth = featherHorizontalEdges ? 0.05f : 0f,
                };
                ctx->UpdateSubresource((ID3D11Resource*)_cbuffer, 0, null, &ssPolCb, 0, 0);

                var ssOutRtv = _outRtv;
                ctx->PSSetShaderResources(0, 1, &nullSrv);
                ctx->OMSetRenderTargets(1, &ssOutRtv, null);
                ctx->PSSetShaderResources(0, 1, &ssUpSrv);
                ctx->Draw(3, 0);

                ctx->PSSetShaderResources(0, 1, &nullSrv);
                return new ImTextureID(_outSrv);
            }

            _lastWasSupersampled = false;

            if (enabled)
            {
                var natVp = new D3D11_VIEWPORT
                {
                    TopLeftX = 0,
                    TopLeftY = 0,
                    Width = _natW,
                    Height = _natH,
                    MinDepth = 0f,
                    MaxDepth = 1f,
                };
                ctx->RSSetViewports(1, &natVp);
                ctx->PSSetShader(_psContour, null, 0);

                var natPasses = aaLevel >= 2 ? 2 : 1;
                for (var p = 0; p < natPasses; p++)
                {
                    var destRtv = (p % 2 == 0) ? _natRtvA : _natRtvB;
                    var destSrv = (p % 2 == 0) ? _natSrvA : _natSrvB;

                    var (subpix, edgeT, edgeMin) = aaLevel switch
                    {
                        1 => (0.72f, 0.038f, 0.014f),
                        2 => p == 0 ? (0.80f, 0.034f, 0.012f) : (0.54f, 0.046f, 0.016f),
                        _ => p == 0 ? (0.92f, 0.028f, 0.010f) : (0.68f, 0.040f, 0.014f),
                    };

                    var natCb = new FxaaCBuffer
                    {
                        RcpNativeX = 1.0f / _natW,
                        RcpNativeY = 1.0f / _natH,
                        RcpOutX = 1.0f / _outWidth,
                        RcpOutY = 1.0f / _outHeight,
                        SubpixQuality = subpix,
                        EdgeThreshold = edgeT,
                        EdgeThresholdMin = edgeMin,
                    };
                    ctx->UpdateSubresource((ID3D11Resource*)_cbuffer, 0, null, &natCb, 0, 0);

                    ctx->PSSetShaderResources(0, 1, &nullSrv);
                    ctx->OMSetRenderTargets(1, &destRtv, null);
                    ctx->PSSetShaderResources(0, 1, &currentSrv);
                    ctx->Draw(3, 0);

                    currentSrv = destSrv;
                }
            }

            var outVp = new D3D11_VIEWPORT
            {
                TopLeftX = 0,
                TopLeftY = 0,
                Width = _outWidth,
                Height = _outHeight,
                MinDepth = 0f,
                MaxDepth = 1f,
            };
            ctx->RSSetViewports(1, &outVp);
            ctx->PSSetShader(_psUpscale, null, 0);

            var upCb = new FxaaCBuffer
            {
                RcpNativeX = 1.0f / _natW,
                RcpNativeY = 1.0f / _natH,
                RcpOutX = 1.0f / _outWidth,
                RcpOutY = 1.0f / _outHeight,
                EdgeThreshold = enabled ? 0.042f : 1.0f,
                EdgeThresholdMin = 0.015f,
            };
            ctx->UpdateSubresource((ID3D11Resource*)_cbuffer, 0, null, &upCb, 0, 0);

            var upRtv = _upRtv;
            var upSrv = _upSrv;
            ctx->PSSetShaderResources(0, 1, &nullSrv);
            ctx->OMSetRenderTargets(1, &upRtv, null);
            ctx->PSSetShaderResources(0, 1, &currentSrv);
            ctx->Draw(3, 0);

            var (polSubpix, polEdge, polSharpen) = aaLevel switch
            {
                1 => (0.46f, 0.046f, 0.24f),
                2 => (0.62f, 0.040f, 0.22f),
                _ => (0.78f, 0.035f, 0.18f),
            };

            ctx->PSSetShader(_psPolish, null, 0);
            var polCb = new FxaaCBuffer
            {
                RcpNativeX = 1.0f / _natW,
                RcpNativeY = 1.0f / _natH,
                RcpOutX = 1.0f / _outWidth,
                RcpOutY = 1.0f / _outHeight,
                SubpixQuality = enabled ? polSubpix : 0f,
                EdgeThreshold = polEdge,
                EdgeThresholdMin = 0.014f,
                Sharpen = enabled ? polSharpen : 0f,
                FeatherWidth = featherHorizontalEdges ? 0.05f : 0f,
            };
            ctx->UpdateSubresource((ID3D11Resource*)_cbuffer, 0, null, &polCb, 0, 0);

            var outRtv = _outRtv;
            ctx->PSSetShaderResources(0, 1, &nullSrv);
            ctx->OMSetRenderTargets(1, &outRtv, null);
            ctx->PSSetShaderResources(0, 1, &upSrv);
            ctx->Draw(3, 0);

            ctx->PSSetShaderResources(0, 1, &nullSrv);
            return new ImTextureID(_outSrv);
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Gearlight] Erro no pass FXAA/FSR GPU; voltando para textura bruta.");
            _initSucceeded = false;
            return inputSrvId;
        }
        finally
        {
            ctx->OMSetRenderTargets(1, &prevRtv, prevDsv);
            if (numViewports > 0) ctx->RSSetViewports(numViewports, &prevViewport);
            ctx->RSSetState(prevRs);
            ctx->OMSetBlendState(prevBlend, prevBlendFactor, prevSampleMask);
            ctx->OMSetDepthStencilState(prevDs, prevStencilRef);
            ctx->VSSetShader(prevVs, null, 0);
            ctx->PSSetShader(prevPs, null, 0);
            ctx->IASetInputLayout(prevLayout);
            ctx->IASetPrimitiveTopology(prevTopo);
            ctx->PSSetShaderResources(0, 1, &prevSrv);
            ctx->PSSetSamplers(0, 1, &prevSamp);
            ctx->PSSetConstantBuffers(0, 1, &prevCb);

            SafeRelease(ref prevRtv);
            SafeRelease(ref prevDsv);
            SafeRelease(ref prevVs);
            SafeRelease(ref prevPs);
            SafeRelease(ref prevLayout);
            SafeRelease(ref prevRs);
            SafeRelease(ref prevBlend);
            SafeRelease(ref prevDs);
            SafeRelease(ref prevSrv);
            SafeRelease(ref prevSamp);
            SafeRelease(ref prevCb);
        }
    }

    private bool InitializePipeline(ID3D11Device* device)
    {
        try
        {
            if (_vsBytecode == null || _psContourBytecode == null || _psUpscaleBytecode == null || _psPolishBytecode == null || _psResolveBytecode == null)
                return false;

            fixed (byte* pVs = _vsBytecode)
            fixed (ID3D11VertexShader** ppVs = &_vs)
                if (device->CreateVertexShader(pVs, (nuint)_vsBytecode.Length, null, ppVs) < 0)
                    return false;

            fixed (byte* pCon = _psContourBytecode)
            fixed (ID3D11PixelShader** ppCon = &_psContour)
                if (device->CreatePixelShader(pCon, (nuint)_psContourBytecode.Length, null, ppCon) < 0)
                    return false;

            fixed (byte* pUp = _psUpscaleBytecode)
            fixed (ID3D11PixelShader** ppUp = &_psUpscale)
                if (device->CreatePixelShader(pUp, (nuint)_psUpscaleBytecode.Length, null, ppUp) < 0)
                    return false;

            fixed (byte* pPol = _psPolishBytecode)
            fixed (ID3D11PixelShader** ppPol = &_psPolish)
                if (device->CreatePixelShader(pPol, (nuint)_psPolishBytecode.Length, null, ppPol) < 0)
                    return false;

            fixed (byte* pRes = _psResolveBytecode)
            fixed (ID3D11PixelShader** ppRes = &_psResolve)
                if (device->CreatePixelShader(pRes, (nuint)_psResolveBytecode.Length, null, ppRes) < 0)
                    return false;

            var sampDesc = new D3D11_SAMPLER_DESC
            {
                Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
                AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
                MaxLOD = float.MaxValue,
            };
            fixed (ID3D11SamplerState** ppSamp = &_sampler)
                if (device->CreateSamplerState(&sampDesc, ppSamp) < 0)
                    return false;

            var cbDesc = new D3D11_BUFFER_DESC
            {
                ByteWidth = (uint)sizeof(FxaaCBuffer),
                Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
                BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
            };
            fixed (ID3D11Buffer** ppCb = &_cbuffer)
                if (device->CreateBuffer(&cbDesc, null, ppCb) < 0)
                    return false;

            var rsDesc = new D3D11_RASTERIZER_DESC
            {
                FillMode = D3D11_FILL_MODE.D3D11_FILL_SOLID,
                CullMode = D3D11_CULL_MODE.D3D11_CULL_NONE,
                DepthClipEnable = true,
            };
            fixed (ID3D11RasterizerState** ppRs = &_rsState)
                if (device->CreateRasterizerState(&rsDesc, ppRs) < 0)
                    return false;

            var blendDesc = new D3D11_BLEND_DESC();
            blendDesc.RenderTarget[0].BlendEnable = false;
            blendDesc.RenderTarget[0].RenderTargetWriteMask = (byte)D3D11_COLOR_WRITE_ENABLE.D3D11_COLOR_WRITE_ENABLE_ALL;
            fixed (ID3D11BlendState** ppBlend = &_blendState)
                if (device->CreateBlendState(&blendDesc, ppBlend) < 0)
                    return false;

            var dsDesc = new D3D11_DEPTH_STENCIL_DESC
            {
                DepthEnable = false,
                StencilEnable = false,
            };
            fixed (ID3D11DepthStencilState** ppDs = &_dsState)
                if (device->CreateDepthStencilState(&dsDesc, ppDs) < 0)
                    return false;

            _log.Information("[Gearlight] Pipeline GPU FXAA + FSR 1.0 EASU inicializado!");
            return true;
        }
        catch (Exception ex)
        {
            _log.Error(ex, "[Gearlight] Falha ao inicializar FXAA + FSR DirectX 11");
            return false;
        }
    }

    private static byte[]? CompileShaderToBytes(string entryPoint, string profile, IPluginLog log)
    {
        ID3DBlob* codeBlob = null;
        ID3DBlob* errBlob = null;
        var srcBytes = Encoding.UTF8.GetBytes(ShaderSource);
        var entryBytes = Encoding.ASCII.GetBytes(entryPoint + "\0");
        var profBytes = Encoding.ASCII.GetBytes(profile + "\0");
        var nameBytes = Encoding.ASCII.GetBytes("GearlightFxaaFsr.hlsl\0");

        try
        {
            fixed (byte* pSrc = srcBytes)
            fixed (byte* pEntry = entryBytes)
            fixed (byte* pProf = profBytes)
            fixed (byte* pName = nameBytes)
            {
                var hr = D3DCompile(
                    pSrc, (nuint)srcBytes.Length,
                    (sbyte*)pName, null, null,
                    (sbyte*)pEntry, (sbyte*)pProf,
                    1u << 15, 0, &codeBlob, &errBlob);

                if (hr < 0 || codeBlob == null)
                {
                    var errMsg = errBlob != null
                        ? Marshal.PtrToStringAnsi((nint)errBlob->GetBufferPointer())
                        : $"HRESULT 0x{hr:X8}";
                    log.Error($"[Gearlight] Erro ao compilar shader {entryPoint}: {errMsg}");
                    return null;
                }

                var size = (int)codeBlob->GetBufferSize();
                var bytes = new byte[size];
                Marshal.Copy((nint)codeBlob->GetBufferPointer(), bytes, 0, size);
                return bytes;
            }
        }
        finally
        {
            SafeRelease(ref codeBlob);
            SafeRelease(ref errBlob);
        }
    }

    private bool EnsureOutputTargets(ID3D11Device* device, int natW, int natH, int outW, int outH, bool isSupersampled)
    {
        var needNat = !isSupersampled;
        if ((!needNat || (_natTexA != null && _natTexB != null && _natW == natW && _natH == natH))
            && _upTex != null && _outTex != null
            && _outWidth == outW && _outHeight == outH)
        {
            if (isSupersampled)
            {
                _natW = natW;
                _natH = natH;
                if (_natTexA != null || _natTexB != null)
                {
                    SafeRelease(ref _natSrvA); SafeRelease(ref _natRtvA); SafeRelease(ref _natTexA);
                    SafeRelease(ref _natSrvB); SafeRelease(ref _natRtvB); SafeRelease(ref _natTexB);
                }
            }
            return true;
        }

        ReleaseOutputTargets();

        if ((needNat && (!CreateTarget(device, natW, natH, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, out _natTexA, out _natRtvA, out _natSrvA)
                         || !CreateTarget(device, natW, natH, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, out _natTexB, out _natRtvB, out _natSrvB)))
            || !CreateTarget(device, outW, outH, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, out _upTex, out _upRtv, out _upSrv)
            || !CreateTarget(device, outW, outH, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, out _outTex, out _outRtv, out _outSrv))
        {
            ReleaseOutputTargets();
            return false;
        }

        _natW = natW;
        _natH = natH;
        _outWidth = outW;
        _outHeight = outH;
        return true;
    }

    private static bool CreateTarget(
        ID3D11Device* device,
        int width,
        int height,
        DXGI_FORMAT format,
        out ID3D11Texture2D* tex,
        out ID3D11RenderTargetView* rtv,
        out ID3D11ShaderResourceView* srv)
    {
        tex = null;
        rtv = null;
        srv = null;

        var texDesc = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE),
        };

        fixed (ID3D11Texture2D** ppTex = &tex)
            if (device->CreateTexture2D(&texDesc, null, ppTex) < 0)
                return false;

        fixed (ID3D11RenderTargetView** ppRtv = &rtv)
            if (device->CreateRenderTargetView((ID3D11Resource*)tex, null, ppRtv) < 0)
                return false;

        fixed (ID3D11ShaderResourceView** ppSrv = &srv)
            if (device->CreateShaderResourceView((ID3D11Resource*)tex, null, ppSrv) < 0)
                return false;

        return true;
    }

    private void ReleaseOutputTargets()
    {
        // Never release _heldSrv here: ArmoryWindow may still draw a fading cross-fade snapshot in the same frame!
        SafeRelease(ref _natSrvA);
        SafeRelease(ref _natRtvA);
        SafeRelease(ref _natTexA);
        SafeRelease(ref _natSrvB);
        SafeRelease(ref _natRtvB);
        SafeRelease(ref _natTexB);
        SafeRelease(ref _upSrv);
        SafeRelease(ref _upRtv);
        SafeRelease(ref _upTex);
        SafeRelease(ref _outSrv);
        SafeRelease(ref _outRtv);
        SafeRelease(ref _outTex);
        _natW = 0;
        _natH = 0;
        _outWidth = 0;
        _outHeight = 0;
    }

    private static void SafeRelease<T>(ref T* ptr) where T : unmanaged
    {
        if (ptr != null)
        {
            ((IUnknown*)ptr)->Release();
            ptr = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        ReleaseHeld();
        ReleaseOutputTargets();
        SafeRelease(ref _vs);
        SafeRelease(ref _psContour);
        SafeRelease(ref _psUpscale);
        SafeRelease(ref _psPolish);
        SafeRelease(ref _psResolve);
        SafeRelease(ref _sampler);
        SafeRelease(ref _cbuffer);
        SafeRelease(ref _rsState);
        SafeRelease(ref _blendState);
        SafeRelease(ref _dsState);
    }
}
