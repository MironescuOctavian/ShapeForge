// Draws the edit mode cage: wires in the first pass and round vertex dots of a fixed pixel size in the second. The third
// pass draws the heatmap.
// Positions are in world space. Dots shrink and wires fade where the mesh is too dense to show them apart.
Shader "Hidden/ShapeForge/VertexCage"
{
    SubShader
    {
        Tags { "Queue" = "Overlay" "RenderType" = "Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        ZTest [_ZTest]
        Cull Off

        CGINCLUDE
        #include "UnityCG.cginc"

        float4 _Screen;
        float _PixelScale, _Orthographic, _DotRadius, _MarkedOnly, _Opacity;

        struct Input
        {
            float4 position : POSITION;
            fixed4 color : COLOR;
            float4 data : TEXCOORD0; // Quad corner, mean edge length, marked (selected or locked).
        };

        struct Varyings
        {
            float4 position : SV_POSITION;
            fixed4 color : COLOR;
            float3 disc : TEXCOORD0;
        };

        float UnitsPerPixel(float3 view)
        {
            return _PixelScale * (_Orthographic > .5 ? 1 : max(-view.z, 1e-4));
        }

        // Moves a point toward the camera without moving it on screen, so it stays on top of its own surface.
        float4 ClipPosition(float3 view, float lift)
        {
            if (_Orthographic > .5) view.z += lift;
            else view *= 1 - min(lift / max(length(view), 1e-4), .5);
            return mul(UNITY_MATRIX_P, float4(view, 1));
        }

        ENDCG

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Varyings vert(Input input)
            {
                Varyings output;
                float3 view = UnityObjectToViewPos(input.position.xyz);
                float units = UnitsPerPixel(view);
                output.position = ClipPosition(view, units * 1.5);
                output.color = input.color;
                output.color.a = _Opacity * lerp(.5, .95, input.data.w) * saturate(input.data.z / units / 9);
                output.disc = 0;
                return output;
            }

            fixed4 frag(Varyings input) : SV_Target { return input.color; }
            ENDCG
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Varyings vert(Input input)
            {
                Varyings output;
                float3 view = UnityObjectToViewPos(input.position.xyz);
                float units = UnitsPerPixel(view);
                float dense = input.data.z / units * .3;
                float radius = input.data.w > .5 ? max(min(_DotRadius, dense * 1.6), 1.6) : max(min(_DotRadius, dense), .7);
                if (_MarkedOnly > .5 && input.data.w < .5) radius = 0;
                float extent = radius > 0 ? radius + 1 : 0;
                output.position = ClipPosition(view, units * (radius + 1.5));
                output.position.xy += input.data.xy * extent * 2 / _Screen.xy * output.position.w;
                output.color = input.color;
                output.color.a *= _Opacity;
                output.disc = float3(input.data.xy * extent, radius);
                return output;
            }

            fixed4 frag(Varyings input) : SV_Target
            {
                fixed4 color = input.color;
                color.a *= saturate(input.disc.z + .5 - length(input.disc.xy));
                return color;
            }
            ENDCG
        }

        // The heatmap: the cloth itself, colored per vertex.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            Varyings vert(Input input)
            {
                Varyings output;
                float3 view = UnityObjectToViewPos(input.position.xyz);
                output.position = ClipPosition(view, UnitsPerPixel(view) * .75);
                output.color = input.color;
                output.color.a *= _Opacity;
                output.disc = 0;
                return output;
            }

            fixed4 frag(Varyings input) : SV_Target { return input.color; }
            ENDCG
        }
    }
}
