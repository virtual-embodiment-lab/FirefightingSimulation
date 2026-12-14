// Lays the low-resolution flames or smoke (LowResSmokeFeature) over the frame.
// The scene in front of them was already kept out, by the depth they were
// drawn against.
//
// It draws on a full-screen triangle (LowResSmokeEffects) whose vertices are
// already in clip space, in URP's own transparent pass. A pass of its own
// after that one split the frame's render pass on the Quest: the whole
// multisampled frame went out to memory and back, about 5 ms.
//
// Flames material: _Source 1, Blend One One, Zero One. The flame texture holds
//   the light the flames add; added to the frame first, it saturates there
//   the way the flames did when they were drawn into the frame. With
//   LowResSmokeFeature.SharpenFlames, enlarged with a sharper filter.
// Smoke material: _Source 0, Blend One OneMinusSrcAlpha. The smoke texture
//   holds the smoke's color, already multiplied by its opacity, and its
//   opacity, so it goes over the frame the way the smoke's own cards would.
// Sky material (SmokeImmersionFog): _Source 2, _AtFar 1, ZTest LessEqual,
//   Blend One OneMinusSrcAlpha. It lies on the far plane, so it covers only
//   the sky, which the fog does not reach, with _SkyColor (premultiplied).
Shader "Hidden/LowResSmoke/Composite"
{
    Properties
    {
        _Source ("Source (0 smoke, 1 flames, 2 sky)", Float) = 0
        _SrcBlend ("Src Blend", Float) = 1
        _DstBlend ("Dst Blend", Float) = 10
        _SrcBlendAlpha ("Src Blend Alpha", Float) = 1
        _DstBlendAlpha ("Dst Blend Alpha", Float) = 10
        _ZTest ("ZTest", Float) = 8
        _AtFar ("On the far plane", Float) = 0
        _SkyColor ("Sky color, premultiplied", Vector) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" }

        Pass
        {
            Name "Composite"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Off
            ZWrite Off
            ZTest [_ZTest]
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D_X(_LowResSmokeTexture);
            TEXTURE2D_X(_LowResFlamesTexture);
            float _Source;
            float _AtFar;
            float4 _SkyColor;
            // Set by LowResSmokeFeature: the flame texture's width, height,
            // 1 / width, 1 / height, and whether to sharpen it.
            float4 _LowResFlamesSize;
            float _LowResFlamesSharpen;

            // Catmull-Rom from five bilinear samples (the four corner texels
            // of the 4x4 footprint left out): sharper than bilinear, so the
            // flames' edges and tongues stay crisper when enlarged.
            half4 SampleFlamesSharp(float2 uv)
            {
                float2 position = uv * _LowResFlamesSize.xy;
                float2 center = floor(position - 0.5) + 0.5;
                float2 f = position - center;
                float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
                float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
                float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
                float2 w3 = f * f * (-0.5 + 0.5 * f);
                float2 w12 = w1 + w2;
                float2 uv0 = (center - 1.0) * _LowResFlamesSize.zw;
                float2 uv3 = (center + 2.0) * _LowResFlamesSize.zw;
                float2 uv12 = (center + w2 / w12) * _LowResFlamesSize.zw;

                float4 sum = SAMPLE_TEXTURE2D_X(_LowResFlamesTexture, sampler_LinearClamp, float2(uv12.x, uv0.y)) * (w12.x * w0.y)
                    + SAMPLE_TEXTURE2D_X(_LowResFlamesTexture, sampler_LinearClamp, float2(uv0.x, uv12.y)) * (w0.x * w12.y)
                    + SAMPLE_TEXTURE2D_X(_LowResFlamesTexture, sampler_LinearClamp, uv12) * (w12.x * w12.y)
                    + SAMPLE_TEXTURE2D_X(_LowResFlamesTexture, sampler_LinearClamp, float2(uv3.x, uv12.y)) * (w3.x * w12.y)
                    + SAMPLE_TEXTURE2D_X(_LowResFlamesTexture, sampler_LinearClamp, float2(uv12.x, uv3.y)) * (w12.x * w3.y);
                float weight = w12.x * w0.y + w0.x * w12.y + w12.x * w12.y + w3.x * w12.y + w12.x * w3.y;
                // It overshoots a little at sharp edges; light cannot go below zero.
                return half4(max(sum / weight, 0.0));
            }

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = float4(input.positionOS.xy, _AtFar > 0.5 ? UNITY_RAW_FAR_CLIP_VALUE : UNITY_NEAR_CLIP_VALUE, 1.0);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                if (_Source > 1.5)
                    return _SkyColor;
                // The texture was drawn with the frame's own projection, so a
                // pixel of the frame and the same place in the texture line up
                // in framebuffer space, however either one is flipped.
                float2 uv = input.positionCS.xy * (_ScaledScreenParams.zw - 1.0);
                if (_Source < 0.5)
                    return SAMPLE_TEXTURE2D_X(_LowResSmokeTexture, sampler_LinearClamp, uv);

                half4 flames = SAMPLE_TEXTURE2D_X(_LowResFlamesTexture, sampler_LinearClamp, uv);
                // Most of the view has no flames: one sample is enough there.
                if (_LowResFlamesSharpen > 0.5 && max(flames.r, max(flames.g, flames.b)) > 0.002)
                    flames = SampleFlamesSharp(uv);
                return flames;
            }
            ENDHLSL
        }
    }
}
