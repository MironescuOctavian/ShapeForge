// Development only. Vertex color lit from the camera, so renders do not depend on the scene's lights.
Shader "Hidden/ShapeForgeLiveShade"
{
    Properties { _Color ("Color", Color) = (1,1,1,1) }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        Cull Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            fixed4 _Color;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; fixed4 color : COLOR; };
            struct v2f { float4 pos : SV_POSITION; float3 normal : TEXCOORD0; fixed4 color : COLOR; };
            v2f vert (appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.normal = mul((float3x3)UNITY_MATRIX_V, UnityObjectToWorldNormal(v.normal));
                o.color = v.color * _Color;
                return o;
            }
            fixed4 frag (v2f i, fixed facing : VFACE) : SV_Target
            {
                // View space: the key light sits above and to the left of the camera.
                float3 n = normalize(i.normal) * (facing > 0 ? 1 : -1);
                float3 key = normalize(float3(-0.4, 0.6, 1));
                float shade = 0.18 + 0.7 * saturate(dot(n, key)) + 0.2 * saturate(n.z);
                return fixed4(i.color.rgb * shade, 1);
            }
            ENDCG
        }
    }
}
