// Falling snow for VR. One static mesh of quads; every flake is placed and animated in the vertex shader:
// flakes live in an infinite world-locked tiling, and only the box around the head (set by SnowEffect) is drawn,
// so turning or walking never drags the snow along. Each flake falls at its own speed, drifts with the wind and
// flutters on its own small loop. Stereo-correct (each eye billboards towards itself).
Shader "L2/Sky & Weather VR/Snow"
{
    Properties
    {
        _L2Snow_Brightness ("Brightness", Range(0, 3)) = 1
        _L2Snow_Opacity ("Opacity", Range(0, 1)) = 0.85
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
            Name "Snow"

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/AmbientProbe.hlsl"
            #include "../../Sky/Shaders/L2_SkyCommon.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half _L2Snow_Brightness;
            half _L2Snow_Opacity;
            CBUFFER_END

            // Globals set by L2.SkyWeatherVR.SnowEffect (the material asset never changes at runtime).
            float4 _L2Snow_Center; // xyz box centre (around the head), w intensity 0-1
            float4 _L2Snow_Box;    // x half width, y height, z fall speed, w flake size
            float4 _L2Snow_Wind;   // xz wind velocity (m/s), w flutter amplitude (m)

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 corner     : TEXCOORD0; // quad corner 0-1
                float4 seed       : TEXCOORD1; // xyz position in the tile (0-1), w flake id (0-1)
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

                float halfW = _L2Snow_Box.x;
                float height = _L2Snow_Box.y;
                float3 size = float3(2.0 * halfW, height, 2.0 * halfW);
                float4 s = input.seed;

                // Lower intensity simply hides flakes with a higher id.
                float visible = step(s.w, _L2Snow_Center.w);

                // Per-flake variation: fall speed, size, flutter rate and phase.
                float r1 = frac(s.x * 7.13 + s.z * 3.71);
                float r2 = frac(s.y * 5.37 + s.x * 9.11);
                float r3 = frac(s.z * 4.27 + s.y * 6.83);
                float fall = _L2Snow_Box.z * (0.65 + 0.7 * r1);
                float3 velocity = float3(_L2Snow_Wind.x * (0.8 + 0.4 * r2), -fall, _L2Snow_Wind.z * (0.8 + 0.4 * r3));

                // World-locked tiling: a flake's world position repeats every 'size'; wrap it into the box around the head.
                float3 boxMin = _L2Snow_Center.xyz - float3(halfW, height * 0.5, halfW);
                float3 p = s.xyz * size + velocity * _Time.y;
                p = boxMin + frac((p - boxMin) / size) * size;

                // Flutter: a small, slightly elliptic loop with its own rate (0.3-0.9 Hz) and phase.
                float w = TWO_PI * (0.3 + 0.6 * r2);
                float ph = TWO_PI * r3;
                float amp = _L2Snow_Wind.w * (0.4 + 0.6 * r1);
                p += float3(sin(_Time.y * w + ph), 0.25 * sin(_Time.y * w * 1.7 + ph * 2.0), cos(_Time.y * w * 0.8 + ph)) * amp;

                float3 toCam = GetCameraPositionWS() - p;
                float dist = length(toCam);
                float3 view = toCam / max(dist, 1e-4);
                float3 right = normalize(cross(float3(0, 1, 0), view));
                float3 up = cross(view, right);

                // At least ~1.5 px across so far flakes don't shimmer; alpha is reduced to keep the same energy.
                float flake = _L2Snow_Box.w * (0.6 + 0.8 * r3);
                float diameter = max(flake, dist * 0.0022);
                float2 c = input.corner * 2.0 - 1.0;
                float3 worldPos = p + (right * c.x + up * c.y) * (diameter * 0.5);
                worldPos = lerp(p, worldPos, visible); // hidden flakes collapse to a point

                float3 rel = abs(p - _L2Snow_Center.xyz) / float3(halfW, height * 0.5, halfW);
                half edgeFade = saturate((1.0 - max(rel.x, max(rel.y, rel.z))) * 4.0); // no popping at the box edge
                half nearFade = saturate((dist - 0.15) / 0.45);                       // no blobs in the eyes
                float energy = flake / diameter;
                o.fade = edgeFade * nearFade * visible * energy * energy;

                o.positionCS = TransformWorldToHClip(worldPos);
                o.uv = c;
                return o;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half r = length(input.uv);
                half alpha = smoothstep(1.0, 0.35, r) * input.fade * _L2Snow_Opacity;

                // Snow is white and scatters light in every direction, so it is lit by the whole sky dome (about as bright
                // as the sky itself), plus some of the sun/moon. Under an overcast deck that light is diffused and loses
                // its colour (no pink flakes at dusk). The scene's ambient probe is a floor. Lightning flashes light it too.
                const half3 lumW = half3(0.2126, 0.7152, 0.0722);
                half grey = saturate(0.3 + 0.7 * _L2Sky_CloudParams.y);
                half3 sky = lerp(_L2Sky_HorizonColor.rgb, _L2Sky_ZenithColor.rgb, 0.4);
                sky = lerp(sky, dot(sky, lumW).xxx, grey);
                half3 ambient = max(SampleSH(half3(0, 1, 0)), 0) * 1.25;
                half3 sun = _L2Sky_LightColor.rgb;
                sun = lerp(sun, dot(sun, lumW).xxx, grey);
                half3 col = max(sky * 1.1, ambient) + sun * 0.3;
                col = col * _L2Snow_Brightness + half3(0.8, 0.85, 1.0) * (_L2Sky_Lightning.w * 2.0);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
