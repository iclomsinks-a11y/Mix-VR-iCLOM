Shader "iCLOM/UI/UIBlurGlass"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)

        [Header(Glassmorphism Flotante iOS y Android)]
        _GlassTint ("Color Base Cristal Oscuro", Color) = (0.07, 0.08, 0.11, 0.72)
        _BorderColor ("Color Borde Especular", Color) = (1.0, 1.0, 1.0, 0.24)
        _BlurRadius ("Radio Desenfoque Kawase (px)", Range(0.0, 8.0)) = 3.2
        _CornerRadius ("Redondeo Pildora SDF (0 a 0.5)", Range(0.0, 0.5)) = 0.48
        _BorderThickness ("Grosor Borde Luminoso UV", Range(0.0, 0.08)) = 0.018
        _AspectRatio ("Relacion Aspecto Rectangulo (Ancho/Alto)", Float) = 4.5
        _FrostSheen ("Brillo Diagonal Esmerilado", Range(0.0, 0.4)) = 0.09

        [Header(Compatibilidad Stencil y Masking uGUI)]
        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255
        _ColorMask ("Color Mask", Float) = 15
        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "RenderPipeline" = "UniversalPipeline"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "UIBlurGlassPass"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            TEXTURE2D(_CameraOpaqueTexture);
            SAMPLER(sampler_CameraOpaqueTexture);
            float4 _CameraOpaqueTexture_TexelSize;

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half4 _GlassTint;
                half4 _BorderColor;
                float _BlurRadius;
                float _CornerRadius;
                float _BorderThickness;
                float _AspectRatio;
                half _FrostSheen;
                float4 _ClipRect;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4  color      : COLOR;
                float2 uv         : TEXCOORD0;
                float4 screenPos  : TEXCOORD1;
                float4 positionOS : TEXCOORD2;
            };

            // SDF de cápsula / rectángulo redondeado corregido por relación de aspecto para bordes vectoriales perfectos
            float RoundedBoxSDF(float2 uv, float aspect, float radius)
            {
                float2 p = (uv - 0.5) * float2(aspect, 1.0);
                float2 halfSize = float2(aspect * 0.5, 0.5);
                float r = min(radius, 0.5);
                float2 q = abs(p) - (halfSize - r);
                return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
            }

            // Desenfoque Kawase optimizado de 9 muestras para mantener 60 FPS estrictos en GPU móvil
            half3 SampleBlurredCameraFeed(float2 screenUV, float radius)
            {
                float2 texel = _CameraOpaqueTexture_TexelSize.xy;
                if (texel.x <= 0.0)
                {
                    texel = float2(1.0 / max(_ScreenParams.x, 1.0), 1.0 / max(_ScreenParams.y, 1.0));
                }

                float2 o1 = texel * radius;
                float2 o2 = texel * (radius * 2.1);

                half3 c  = SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, screenUV).rgb * 0.24h;
                c += SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clamp(screenUV + float2( o1.x,  o1.y), 0.001, 0.999)).rgb * 0.12h;
                c += SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clamp(screenUV + float2(-o1.x,  o1.y), 0.001, 0.999)).rgb * 0.12h;
                c += SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clamp(screenUV + float2( o1.x, -o1.y), 0.001, 0.999)).rgb * 0.12h;
                c += SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clamp(screenUV + float2(-o1.x, -o1.y), 0.001, 0.999)).rgb * 0.12h;

                c += SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clamp(screenUV + float2( o2.x,  0.0), 0.001, 0.999)).rgb * 0.07h;
                c += SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clamp(screenUV + float2(-o2.x,  0.0), 0.001, 0.999)).rgb * 0.07h;
                c += SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clamp(screenUV + float2( 0.0,  o2.y), 0.001, 0.999)).rgb * 0.07h;
                c += SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, clamp(screenUV + float2( 0.0, -o2.y), 0.001, 0.999)).rgb * 0.07h;
                return c;
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                VertexPositionInputs posInputs = GetVertexPositionInputs(input.positionOS.xyz);
                output.positionCS = posInputs.positionCS;
                output.uv = input.uv;
                output.color = input.color * _Color;
                output.screenPos = ComputeScreenPos(posInputs.positionCS);
                output.positionOS = input.positionOS;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 spriteSample = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);

                // Máscara SDF con anti-aliasing analítico por derivadas en pantalla
                float aspect = max(_AspectRatio, 0.1);
                float sdf = RoundedBoxSDF(input.uv, aspect, _CornerRadius);
                float aa = max(fwidth(sdf), 0.003);
                half pillMask = 1.0h - smoothstep(-aa, aa, sdf);

                // Borde cristalino interior con mayor luminancia en el labio superior (estilo Glassmorphism iOS)
                half innerRim = smoothstep(-_BorderThickness - aa, -_BorderThickness + aa, sdf) * pillMask;
                half topLightBias = lerp(0.45h, 1.15h, saturate(input.uv.y));

                float2 screenUV = input.screenPos.xy / max(input.screenPos.w, 0.0001);
                half3 blurredBg = SampleBlurredCameraFeed(screenUV, _BlurRadius);

                // Reflejo diagonal sutil sobre el vidrio esmerilado
                half diagonalSheen = saturate(1.0h - abs((input.uv.x * 0.75 + input.uv.y) - 0.95) * 2.2h) * _FrostSheen;

                half3 glassRGB = lerp(blurredBg, _GlassTint.rgb, _GlassTint.a) + diagonalSheen;
                glassRGB = lerp(glassRGB, _BorderColor.rgb, innerRim * _BorderColor.a * topLightBias);
                glassRGB *= input.color.rgb * spriteSample.rgb;

                // Alpha respeta CanvasGroup (input.color.a) para desvanecimiento suave en Modo Vista Limpia
                half finalAlpha = pillMask * input.color.a * spriteSample.a;
                finalAlpha = saturate(finalAlpha * lerp(_GlassTint.a, 0.96h, innerRim * _BorderColor.a));

                #ifdef UNITY_UI_CLIP_RECT
                half2 inside = step(_ClipRect.xy, input.positionOS.xy) * step(input.positionOS.xy, _ClipRect.zw);
                finalAlpha *= inside.x * inside.y;
                #endif

                #ifdef UNITY_UI_ALPHACLIP
                clip(finalAlpha - 0.001h);
                #endif

                return half4(glassRGB, finalAlpha);
            }
            ENDHLSL
        }
    }
    FallBack "UI/Default"
}
