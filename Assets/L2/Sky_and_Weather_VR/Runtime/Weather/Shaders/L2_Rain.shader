// Rain streaks for VR. One static mesh of quads; every drop is placed and animated in the vertex shader:
// drops live in an infinite world-locked tiling, and only the box around the head (set by RainEffect) is drawn,
// so turning or walking never drags the rain along. Stereo-correct (each eye billboards towards itself).
Shader "L2/Sky & Weather VR/Rain"
{
    Properties
    {
        _L2Rain_Brightness ("Brightness", Range(0, 3)) = 1
        _L2Rain_Opacity ("Opacity", Range(0, 1)) = 0.35
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Transparent+10"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            Name "Rain"

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../../Sky/Shaders/L2_SkyCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half _L2Rain_Brightness;
            half _L2Rain_Opacity;
            CBUFFER_END

            // Globals set by L2.SkyWeatherVR.RainEffect (the material asset never changes at runtime).
            float4 _L2Rain_Center; // xyz box centre (around the head), w intensity 0-1
            float4 _L2Rain_Box;    // x half width, y height, z fall speed, w drop length
            float4 _L2Rain_Wind;   // xz wind velocity (m/s), w drop width

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 corner     : TEXCOORD0; // quad corner: x across, y along (1 = leading end)
                float4 seed       : TEXCOORD1; // xyz position in the tile (0-1), w drop id (0-1)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
                half fade         : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float halfW = _L2Rain_Box.x;
                float height = _L2Rain_Box.y;
                float3 size = float3(2.0 * halfW, height, 2.0 * halfW);

                // Lower intensity simply hides drops with a higher id.
                float visible = step(input.seed.w, _L2Rain_Center.w);

                float speedVar = 0.8 + 0.4 * frac(input.seed.x * 7.13 + input.seed.z * 3.71);
                float3 velocity = float3(_L2Rain_Wind.x, -_L2Rain_Box.z, _L2Rain_Wind.z) * speedVar;

                // World-locked tiling: a drop's world position repeats every 'size'; wrap it into the box around the head.
                float3 boxMin = _L2Rain_Center.xyz - float3(halfW, height * 0.5, halfW);
                float3 p = input.seed.xyz * size + velocity * _Time.y;
                p = boxMin + frac((p - boxMin) / size) * size;

                float3 axis = normalize(velocity);
                float3 toCam = GetCameraPositionWS() - p;
                float dist = length(toCam);
                // At least ~1.5 px wide so far drops don't shimmer; alpha is reduced to keep the same energy.
                float width = max(_L2Rain_Wind.w, dist * 0.0018);
                float3 side = normalize(cross(axis, toCam)) * width * 0.5;
                float3 worldPos = p + side * (input.corner.x * 2.0 - 1.0) + axis * (_L2Rain_Box.w * (input.corner.y - 0.5));
                worldPos = lerp(p, worldPos, visible); // hidden drops collapse to a point

                float3 rel = abs(p - _L2Rain_Center.xyz) / float3(halfW, height * 0.5, halfW);
                half edgeFade = saturate((1.0 - max(rel.x, max(rel.y, rel.z))) * 4.0); // no popping at the box edge
                half nearFade = saturate((dist - 0.3) / 1.2);                         // no streaks in the eyes
                o.fade = edgeFade * nearFade * visible * (_L2Rain_Wind.w / width);

                o.positionCS = TransformWorldToHClip(worldPos);
                o.uv = input.corner;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half across = 1.0 - abs(input.uv.x * 2.0 - 1.0);
                half along = input.uv.y * (1.0 - smoothstep(0.85, 1.0, input.uv.y)); // fades towards the tail
                half alpha = across * across * along * input.fade * _L2Rain_Opacity;

                // Lit by the same sky as everything else; lightning flashes light the rain too. Under the rain deck the
                // light is diffused and loses its colour (no orange streaks at dawn), like the snow.
                const half3 lumW = half3(0.2126, 0.7152, 0.0722);
                half grey = saturate(0.3 + 0.7 * _L2Sky_CloudParams.y);
                half3 col = lerp(_L2Sky_HorizonColor.rgb, _L2Sky_ZenithColor.rgb, 0.4) * 0.9 + _L2Sky_LightColor.rgb * 0.15;
                col = lerp(col, dot(col, lumW).xxx, grey);
                col = col * _L2Rain_Brightness + half3(0.75, 0.82, 1.0) * (_L2Sky_Lightning.w * 2.0);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
