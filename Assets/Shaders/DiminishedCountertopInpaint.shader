Shader "iCLOM/URP/DiminishedCountertopInpaint"
{
    Properties
    {
        [Header(Texturas de Camara y Segmentacion IA)]
        _CameraFeedTex ("Feed Camara AR (RT)", 2D) = "white" {}
        _ObjectMaskTex ("Mascara Segmentacion Sentis (R)", 2D) = "black" {}
        _SynthesizedPatchTex ("Parche Limpio Cacheado (Opcional)", 2D) = "gray" {}
        _UseCachedPatch ("Usar Parche Limpio Estabilizado", Float) = 0.0

        [Header(Parametros de Inpainting en Tiempo Real)]
        _MaskThreshold ("Umbral Mascara IA", Range(0.05, 0.95)) = 0.28
        _MaskDilateUV ("Dilatacion Mascara UV (borra sombras viejas)", Range(0.0, 0.08)) = 0.024
        _LateralSampleSpan ("Salto Lateral Muestreo Limpio (UV)", Range(0.04, 0.40)) = 0.18
        _GrainScale ("Escala Sintesis Estocastica (Marmol/Granito/Madera)", Range(1.0, 40.0)) = 14.0
        _BoundaryFeather ("Suavizado Bordes del Plano AR", Range(0.01, 0.5)) = 0.15
        _GlobalInpaintWeight ("Peso Global Limpieza (Antes/Despues)", Range(0.0, 1.0)) = 1.0

        [Header(Hueco Bajo Encimera 2020sink y Canto de 40 mm)]
        _CutoutActive ("Activar Perforacion Bajo Encimera (0 o 1)", Float) = 0.0
        _CutoutHalfSize ("Semidimensiones Hueco 2020sink (X, Z, Espesor Y=0.04)", Vector) = (0.274, 0.04, 0.1985, 0.025)
        _RimCavityDarkening ("Sombreado Cavidad Canto 40mm", Range(0.0, 0.55)) = 0.24
        _RimBevelSpecular ("Brillo Bisel Superior Encimera", Range(0.0, 1.0)) = 0.28

        [Header(Continuidad con Ensamblaje 3D iCLOM)]
        _iCLOMCenterWS ("Centro Hueco iCLOM (World Space)", Vector) = (0, 0, 0, 0)
        _iCLOMExtents ("Semidimensiones Huella Limpieza (X, Y, Z)", Vector) = (0.48, 0.18, 0.34, 0)
        _iCLOMRightWS ("Eje Derecho Local iCLOM", Vector) = (1, 0, 0, 0)
        _iCLOMForwardWS ("Eje Frontal Local iCLOM", Vector) = (0, 0, 1, 0)
        _ContinuityFeather ("Suavizado Continuidad Perimetral (m)", Range(0.005, 0.20)) = 0.05

        [Header(Estimacion de Luz Real AR)]
        _ARLightColor ("Color Luz Estimada AR", Color) = (1, 1, 1, 1)
        _ARLightIntensity ("Intensidad Luz Estimada AR", Range(0.1, 3.0)) = 1.0
        _ContactShadowStrength ("Intensidad Sombra Real URP", Range(0.0, 1.0)) = 0.44
        _AmbientOcclusionBoost ("Oclusion de Contacto iCLOM", Range(0.0, 0.6)) = 0.14
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Geometry+10"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "DiminishedInpaintForward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_CameraFeedTex);
            SAMPLER(sampler_CameraFeedTex);

            TEXTURE2D(_CameraOpaqueTexture);
            SAMPLER(sampler_CameraOpaqueTexture);

            TEXTURE2D(_ObjectMaskTex);
            SAMPLER(sampler_ObjectMaskTex);

            TEXTURE2D(_SynthesizedPatchTex);
            SAMPLER(sampler_SynthesizedPatchTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _CameraFeedTex_ST;
                float _UseCachedPatch;
                float _MaskThreshold;
                float _MaskDilateUV;
                float _LateralSampleSpan;
                float _GrainScale;
                float _BoundaryFeather;
                float _GlobalInpaintWeight;

                float _CutoutActive;
                float4 _CutoutHalfSize; // x = halfWidth, y = thickness(0.04m), z = halfDepth, w = cornerRadius
                half _RimCavityDarkening;
                half _RimBevelSpecular;

                float4 _iCLOMCenterWS;
                float4 _iCLOMExtents;
                float4 _iCLOMRightWS;
                float4 _iCLOMForwardWS;
                float _ContinuityFeather;

                half4 _ARLightColor;
                half _ARLightIntensity;
                half _ContactShadowStrength;
                half _AmbientOcclusionBoost;
            CBUFFER_END

            float _HasExplicitCameraFeed;

            // Convención de color de vértice emitida por CountertopCutoutGenerator:
            // color.b > 0.5 => malla procedural del generador de recorte (no se recorta a sí misma con clip)
            // color.g > 0.5 => pared/canto vertical interior de 40 mm (proyección UV continua desde el labio superior)
            // uv2 (TEXCOORD1) => desplazamiento XZ en metros hacia el exterior limpio del borde para doblar la veta en el canto de 40mm
            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float3 rimAnchorOS: TEXCOORD1;
                half4  color      : COLOR;
            };

            struct Varyings
            {
                float4 positionCS      : SV_POSITION;
                float3 positionWS      : TEXCOORD0;
                float3 normalWS        : TEXCOORD1;
                float4 screenPos       : TEXCOORD2;
                float2 uv              : TEXCOORD3;
                float4 rimSampleScreen : TEXCOORD4;
                float3 rimSampleWS     : TEXCOORD5;
                half4  meshFlags       : TEXCOORD6; // x=edgeAlpha, y=isProceduralCutoutMesh, z=is40mmVerticalRim, w=rimDepth01
            };

            float2 Hash22(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * float3(0.1031, 0.1030, 0.0973));
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.xx + p3.yz) * p3.zy);
            }

            // SDF 2D de rectángulo con esquinas redondeadas para perforar el contorno exacto de 2020sink en el plano AR
            float RoundedRectCutoutSDF(float2 localXZ, float2 halfExtentsXZ, float cornerRadius)
            {
                float r = min(cornerRadius, min(halfExtentsXZ.x, halfExtentsXZ.y) * 0.95);
                float2 q = abs(localXZ) - (halfExtentsXZ - r);
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            }

            half3 SampleLiveCamera(float2 screenUV)
            {
                float2 clampedUV = clamp(screenUV, 0.002, 0.998);
                if (_HasExplicitCameraFeed > 0.5)
                {
                    return SAMPLE_TEXTURE2D(_CameraFeedTex, sampler_CameraFeedTex, clampedUV).rgb;
                }
                return SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clampedUV).rgb;
            }

            half SampleDilatedMask(float2 screenUV)
            {
                float2 d = float2(_MaskDilateUV, _MaskDilateUV);
                half m0 = SAMPLE_TEXTURE2D(_ObjectMaskTex, sampler_ObjectMaskTex, screenUV).r;
                half m1 = SAMPLE_TEXTURE2D(_ObjectMaskTex, sampler_ObjectMaskTex, clamp(screenUV + float2( d.x,  0.0), 0.0, 1.0)).r;
                half m2 = SAMPLE_TEXTURE2D(_ObjectMaskTex, sampler_ObjectMaskTex, clamp(screenUV + float2(-d.x,  0.0), 0.0, 1.0)).r;
                half m3 = SAMPLE_TEXTURE2D(_ObjectMaskTex, sampler_ObjectMaskTex, clamp(screenUV + float2( 0.0,  d.y), 0.0, 1.0)).r;
                half m4 = SAMPLE_TEXTURE2D(_ObjectMaskTex, sampler_ObjectMaskTex, clamp(screenUV + float2( 0.0, -d.y), 0.0, 1.0)).r;
                half maxMask = max(m0, max(max(m1, m2), max(m3, m4)));
                return smoothstep(_MaskThreshold - 0.08, _MaskThreshold + 0.12, maxMask);
            }

            // Síntesis multi-tap de píxeles limpios (soporta encimera horizontal, canto interior de 40 mm y pared trasera vertical)
            half3 SynthesizeCleanSurface(float2 screenUV, float2 planeMetricUV, bool treatAsCountertopMaterial, out half confidence)
            {
                float2 jitter = (Hash22(floor(planeMetricUV * _GrainScale * 24.0)) - 0.5) * 0.018;

                half3 accumColor = half3(0.0, 0.0, 0.0);
                half totalWeight = 0.0;

                static const float2 kOffsetsHorizontal[6] = {
                    float2(-1.00,  0.00),
                    float2( 1.00,  0.00),
                    float2(-1.35, -0.22),
                    float2( 1.35, -0.22),
                    float2(-0.80,  0.28),
                    float2( 0.80,  0.28)
                };

                static const float2 kOffsetsVerticalWall[6] = {
                    float2(-0.85,  0.00),
                    float2( 0.85,  0.00),
                    float2(-1.30,  0.01),
                    float2( 1.30,  0.01),
                    float2(-1.70, -0.01),
                    float2( 1.70, -0.01)
                };

                [unroll]
                for (int i = 0; i < 6; i++)
                {
                    float2 dir = treatAsCountertopMaterial ? kOffsetsHorizontal[i] : kOffsetsVerticalWall[i];
                    float2 candidateUV = screenUV + dir * _LateralSampleSpan + jitter;

                    half inBounds = (candidateUV.x > 0.02 && candidateUV.x < 0.98 && candidateUV.y > 0.02 && candidateUV.y < 0.98) ? 1.0h : 0.05h;
                    half candidateMask = SAMPLE_TEXTURE2D(_ObjectMaskTex, sampler_ObjectMaskTex, clamp(candidateUV, 0.005, 0.995)).r;
                    half cleanScore = saturate(1.0h - smoothstep(_MaskThreshold * 0.7, _MaskThreshold + 0.15, candidateMask));

                    half w = max(0.02h, cleanScore * inBounds);
                    half3 sampleCol = SampleLiveCamera(candidateUV);

                    accumColor += sampleCol * w;
                    totalWeight += w;
                }

                half3 synthesized = accumColor / max(totalWeight, 0.001h);

                if (_UseCachedPatch > 0.5)
                {
                    float2 tiledUV = frac(planeMetricUV * 1.65);
                    half3 cachedCol = SAMPLE_TEXTURE2D(_SynthesizedPatchTex, sampler_SynthesizedPatchTex, tiledUV).rgb;
                    half lowLiveCleanliness = saturate(1.0h - (totalWeight / 3.0h));
                    synthesized = lerp(synthesized, cachedCol, lowLiveCleanliness * 0.65h);
                }

                confidence = saturate(totalWeight * 0.35h);
                return synthesized;
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(input.normalOS);

                output.positionCS = posInputs.positionCS;
                output.positionWS = posInputs.positionWS;
                output.normalWS = normInputs.normalWS;
                output.screenPos = ComputeScreenPos(posInputs.positionCS);
                output.uv = input.uv;

                half isProceduralCutout = step(0.5h, input.color.b);
                half is40mmVerticalRim = step(0.5h, input.color.g) * isProceduralCutout;

                // Para el canto vertical de 40 mm, proyectamos la posición de anclaje exterior sobre la cara superior
                // de la encimera para que la veta de mármol/granito/madera continúe doblando hacia abajo por los 40 mm.
                float3 sampleOriginOS = is40mmVerticalRim > 0.5h ? input.rimAnchorOS : input.positionOS.xyz;
                float3 sampleOriginWS = TransformObjectToWorld(sampleOriginOS);
                float4 sampleClip = TransformWorldToHClip(sampleOriginWS);

                output.rimSampleScreen = ComputeScreenPos(sampleClip);
                output.rimSampleWS = sampleOriginWS;

                float2 centeredUV = abs(input.uv - 0.5) * 2.0;
                float radialEdge = 1.0 - max(centeredUV.x, centeredUV.y);
                half standardPlaneFade = saturate(radialEdge / max(_BoundaryFeather, 0.001));

                half edgeAlpha = isProceduralCutout > 0.5h
                    ? input.color.a
                    : min(input.color.a > 0.001h ? input.color.a : 1.0h, standardPlaneFade);

                // input.uv.y en el canto vertical de 40 mm codifica la profundidad normalizada (0 = labio superior, 1 = -40 mm encastre 2020sink)
                output.meshFlags = half4(edgeAlpha, isProceduralCutout, is40mmVerticalRim, saturate((half)input.uv.y));
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                if (_GlobalInpaintWeight <= 0.001)
                {
                    discard;
                }

                float3 normalWS = normalize(input.normalWS);
                half isProceduralCutout = input.meshFlags.y;
                half is40mmVerticalRim = input.meshFlags.z;
                half rimDepth01 = input.meshFlags.w;
                bool isHorizontalPlane = abs(normalWS.y) > 0.55;

                // Coordenadas locales respecto al centro y orientación del hueco recortado de 2020sink
                float3 rightAxis = normalize(_iCLOMRightWS.xyz);
                float3 forwardAxis = normalize(_iCLOMForwardWS.xyz);
                float3 deltaWS = input.positionWS - _iCLOMCenterWS.xyz;
                float2 localXZ = float2(dot(deltaWS, rightAxis), dot(deltaWS, forwardAxis));

                // 1. Si somos un ARPlane general de AR Foundation, perforamos el hueco exacto de 2020sink
                // para que se vea el canto vertical de 40 mm y el interior real de 2020sink bajo encimera.
                if (_CutoutActive > 0.5 && isProceduralCutout < 0.5h && isHorizontalPlane && abs(deltaWS.y) < 0.20)
                {
                    // Solapamos 4 mm hacia afuera para que la corona procedural superior selle sin grietas subpíxel
                    float holeSdf = RoundedRectCutoutSDF(localXZ, _CutoutHalfSize.xz + 0.004, _CutoutHalfSize.w);
                    if (holeSdf < 0.0)
                    {
                        discard;
                    }
                }

                float2 directScreenUV = input.screenPos.xy / max(input.screenPos.w, 0.0001);
                float2 effectiveScreenUV = is40mmVerticalRim > 0.5h
                    ? (input.rimSampleScreen.xy / max(input.rimSampleScreen.w, 0.0001))
                    : directScreenUV;

                // Coordenadas métricas continuas: en el canto de 40 mm usamos (arco perimetral UV.x, espesor 0..0.04m)
                // para evitar estiramiento vertical de la textura en la pared de 40 mm.
                float2 metricUV;
                if (is40mmVerticalRim > 0.5h)
                {
                    metricUV = float2(input.uv.x, input.rimSampleWS.z + rimDepth01 * _CutoutHalfSize.y);
                }
                else if (isHorizontalPlane)
                {
                    metricUV = input.positionWS.xz;
                }
                else
                {
                    float3 wallTangent = normalize(cross(normalWS, float3(0, 1, 0)));
                    metricUV = float2(dot(input.positionWS, wallTangent), input.positionWS.y);
                }

                // 2. Máscara de limpieza semántica + huella completa de la zona del hueco y encimera
                half semanticMask = SampleDilatedMask(directScreenUV);

                float2 absLocalXZ = abs(localXZ);
                float footprintDist = max(absLocalXZ.x - _iCLOMExtents.x, absLocalXZ.y - _iCLOMExtents.z);
                half footprintMask = ((isHorizontalPlane || isProceduralCutout > 0.5h) && abs(deltaWS.y) < 0.25)
                    ? (1.0h - smoothstep(0.0, _ContinuityFeather, footprintDist))
                    : 0.0h;

                // La corona procedural y el canto de 40 mm muestran siempre al 100% la textura reconstruida de la encimera
                half combinedCleanMask = isProceduralCutout > 0.5h ? 1.0h : max(semanticMask, footprintMask);

                // 3. Síntesis en tiempo real del material limpio (encimera para planos horizontales y canto de 40 mm; pared para salpicadero)
                bool sampleCountertopMaterial = isHorizontalPlane || (is40mmVerticalRim > 0.5h);
                half confidence;
                half3 cleanSurfaceRGB = SynthesizeCleanSurface(effectiveScreenUV, metricUV, sampleCountertopMaterial, confidence);
                half3 liveCameraRGB = SampleLiveCamera(directScreenUV);

                half3 baseRGB = lerp(liveCameraRGB, cleanSurfaceRGB, combinedCleanMask);

                // 4. Iluminación ambiental real AR + Sombras URP + Relieve volumétrico del canto interior de 40 mm
                float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half shadowAtten = lerp(1.0h, mainLight.shadowAttenuation, _ContactShadowStrength);

                half rimShading = 1.0h;
                half rimBevelHighlight = 0.0h;

                if (is40mmVerticalRim > 0.5h)
                {
                    // Sombreado físico Lambertiano de la pared interior de 40 mm + oclusión progresiva hacia la junta con 2020sink (-40mm)
                    half ndotl = saturate(dot(normalWS, mainLight.direction) * 0.5h + 0.5h);
                    half cavityAO = lerp(1.0h, 1.0h - _RimCavityDarkening, rimDepth01);
                    rimShading = lerp(0.76h, 1.04h, ndotl) * cavityAO;

                    // Micro-reflejo especular en el bisel superior (primeros 3 mm del canto) para realismo de piedra/cuarzo pulido
                    float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                    float3 halfDir = normalize(mainLight.direction + viewDirWS);
                    half topLipMask = 1.0h - smoothstep(0.0h, 0.12h, rimDepth01);
                    rimBevelHighlight = pow(saturate(dot(normalize(normalWS + float3(0, 0.65, 0)), halfDir)), 24.0h) * topLipMask * _RimBevelSpecular;
                }

                half contactRing = smoothstep(-0.02, 0.04, footprintDist) * (1.0h - smoothstep(0.04, 0.12, footprintDist));
                half contactAO = (isProceduralCutout > 0.5h)
                    ? 1.0h
                    : (1.0h - (contactRing * _AmbientOcclusionBoost * (isHorizontalPlane ? 1.0h : 0.0h)));

                half3 lightModulation = lerp(half3(1.0, 1.0, 1.0), _ARLightColor.rgb * _ARLightIntensity, 0.20h);
                half3 finalRGB = baseRGB * lightModulation * shadowAtten * contactAO * rimShading + (rimBevelHighlight * mainLight.color);

                half shadowContribution = (1.0h - shadowAtten) * 0.85h;
                half finalAlpha = isProceduralCutout > 0.5h
                    ? saturate(input.meshFlags.x * _GlobalInpaintWeight)
                    : saturate(max(combinedCleanMask, shadowContribution) * input.meshFlags.x * _GlobalInpaintWeight);

                return half4(finalRGB, finalAlpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
