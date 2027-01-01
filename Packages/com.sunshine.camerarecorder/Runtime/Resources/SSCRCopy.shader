// Copies a part of one render texture into the viewport of another one. CameraRig uses it.
Shader "Hidden/SSCR/Copy"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always Blend Off
        Pass
        {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "UnityCG.cginc"

            sampler2D _SSCRSource;
            float4 _SSCRPart; // size in xy, offset in zw, both from 0 to 1

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vertex(uint id : SV_VertexID)
            {
                Varyings output;
                float2 corner = float2((id << 1) & 2, id & 2); // one triangle that covers everything
                output.position = float4(corner * 2 - 1, UNITY_NEAR_CLIP_VALUE, 1);
                #if UNITY_UV_STARTS_AT_TOP
                output.position.y = -output.position.y;
                #endif
                output.uv = corner * _SSCRPart.xy + _SSCRPart.zw;
                return output;
            }

            float4 Fragment(Varyings input) : SV_Target
            {
                return tex2D(_SSCRSource, input.uv);
            }
            ENDHLSL
        }
    }
}
