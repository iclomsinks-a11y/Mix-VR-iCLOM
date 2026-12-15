Shader "iCLOM/URP/DepthPortalMask"
{
    Properties
    {
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry-15"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "DepthOnlyPortalOccluder"

            // ColorMask 0 no altera ningún píxel del vídeo real de la cocina ni de los muebles,
            // pero ZWrite On bloquea en profundidad el exterior de 2020sink para que SOLO se vea
            // mirando a través de la abertura del hueco recortado de la encimera.
            ColorMask 0
            ZWrite On
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                return half4(0, 0, 0, 0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
