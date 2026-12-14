Shader "iCLOM/URP/RealisticWaterStream"
{
    Properties
    {
        [Header(Propiedades Opticas del Agua)]
        _WaterTint ("Tinte Agua Cristalina", Color) = (0.86, 0.95, 1.0, 0.58)
        _FoamColor ("Color Microburbujas Aireador", Color) = (0.97, 0.99, 1.0, 0.88)
        _RefractionStrength ("Intensidad Refraccion Fondo", Range(0.0, 0.12)) = 0.038
        _FresnelPower ("Potencia Fresnel Cristalina", Range(1.0, 8.0)) = 3.2
        _SpecularIntensity ("Brillo Especular", Range(0.0, 3.0)) = 1.45

        [Header(Dinamica del Caudal)]
        _FlowSpeed ("Velocidad de Caida", Range(0.5, 12.0)) = 5.5
        _FlowRate ("Caudal Normalizado (0 a 1)", Range(0.0, 1.0)) = 0.0
        _AerationAmount ("Nivel Aireacion / Espuma Osmosis", Range(0.0, 1.0)) = 0.35
        _TurbulenceScale ("Escala Turbulencia Laminar", Range(2.0, 35.0)) = 14.0
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent+20"
        }

        Pass
        {
            Name "WaterStreamForward"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D(_CameraOpaqueTexture);
            SAMPLER(sampler_CameraOpaqueTexture);

            CBUFFER_START(UnityPerMaterial)
                half4 _WaterTint;
                half4 _FoamColor;
                half _RefractionStrength;
                half _FresnelPower;
                half _SpecularIntensity;
                float _FlowSpeed;
                half _FlowRate;
                half _AerationAmount;
                float _TurbulenceScale;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                half4  color      : COLOR;
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float4 screenPos   : TEXCOORD2;
                float2 uv          : TEXCOORD3;
                half4  vertexColor : COLOR;
            };

            float ProceduralWave(float2 uv, float time)
            {
                float w1 = sin(uv.x * 18.849 + uv.y * _TurbulenceScale - time * _FlowSpeed * 6.0);
                float w2 = cos(uv.x * 31.415 - uv.y * (_TurbulenceScale * 1.7) + time * _FlowSpeed * 8.5);
                return (w1 * 0.6 + w2 * 0.4);
            }

            Varyings vert(Attributes input)
            {
                Varyings output;

                // Ligera ondulación radial del chorro laminar en función del caudal
                float t = _Time.y;
                float ripple = ProceduralWave(input.uv, t) * 0.0012 * _FlowRate * saturate(input.uv.y);
                float3 displacedOS = input.positionOS.xyz + input.normalOS * ripple;

                VertexPositionInputs posInputs = GetVertexPositionInputs(displacedOS);
                VertexNormalInputs normInputs = GetVertexNormalInputs(input.normalOS);

                output.positionCS = posInputs.positionCS;
                output.positionWS = posInputs.positionWS;
                output.normalWS = normInputs.normalWS;
                output.screenPos = ComputeScreenPos(posInputs.positionCS);
                output.uv = input.uv;
                output.vertexColor = input.color;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                if (_FlowRate <= 0.005h)
                {
                    discard;
                }

                float t = _Time.y;
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                float3 baseNormal = normalize(input.normalWS);

                // Perturbación procedural de normales para refracción de agua en movimiento sin lectura costosa de texturas
                float waveA = ProceduralWave(input.uv, t);
                float waveB = ProceduralWave(input.uv * 1.8 + float2(0.37, 0.11), t * 1.25);
                float3 perturbedNormal = normalize(baseNormal + float3(waveA * 0.22, 0.0, waveB * 0.22));

                float2 screenUV = input.screenPos.xy / max(input.screenPos.w, 0.0001);
                float2 refractedUV = clamp(screenUV + perturbedNormal.xz * _RefractionStrength * _FlowRate, 0.002, 0.998);
                half3 sceneBehind = SAMPLE_TEXTURE2D(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, refractedUV).rgb;

                // Efecto Fresnel + reflejo especular de la luz principal de la cocina
                half ndotv = saturate(dot(perturbedNormal, viewDirWS));
                half fresnel = pow(1.0h - ndotv, _FresnelPower);

                Light mainLight = GetMainLight();
                float3 halfDir = normalize(mainLight.direction + viewDirWS);
                half spec = pow(saturate(dot(perturbedNormal, halfDir)), 48.0h) * _SpecularIntensity;

                // Microburbujas de aireador concentradas a la salida de la boquilla (uv.y cercano a 0) y al romper abajo (uv.y cercano a 1)
                half nozzleFoam = (1.0h - smoothstep(0.0, 0.28, input.uv.y)) * _AerationAmount;
                half splashFoam = smoothstep(0.78, 1.0, input.uv.y) * _AerationAmount * 0.8h;
                half streakFoam = saturate((waveA * waveB) * 1.5h) * _AerationAmount * 0.45h;
                half foamMask = saturate(nozzleFoam + splashFoam + streakFoam);

                half3 waterRGB = lerp(sceneBehind * _WaterTint.rgb, _FoamColor.rgb, foamMask);
                waterRGB += (fresnel * 0.28h + spec) * mainLight.color;

                // Suavizado longitudinal en nacimiento de boquilla y disipación inferior
                half tipFade = smoothstep(0.0, 0.05, input.uv.y) * (1.0h - smoothstep(0.88, 1.0, input.uv.y));
                half alpha = saturate((_WaterTint.a + foamMask * 0.32h + fresnel * 0.25h) * tipFade * saturate(_FlowRate * 1.35h) * input.vertexColor.a);

                return half4(waterRGB, alpha);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
