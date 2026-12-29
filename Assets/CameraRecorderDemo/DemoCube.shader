// A color with simple shading, for both the Built-in pipeline and URP.
Shader "SunShine/Camera Recorder/Demo Cube"
{
    Properties { _Color ("Color", Color) = (1, 1, 1, 1) }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct v2f
            {
                float4 position : SV_POSITION;
                float3 normal : TEXCOORD0;
            };

            fixed4 _Color;

            v2f vert (appdata_base v)
            {
                v2f o;
                o.position = UnityObjectToClipPos(v.vertex);
                o.normal = UnityObjectToWorldNormal(v.normal);
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float light = dot(normalize(i.normal), normalize(float3(-0.4, 0.8, -0.6)));
                return fixed4(_Color.rgb * (0.55 + 0.45 * light), 1);
            }
            ENDCG
        }
    }
}
