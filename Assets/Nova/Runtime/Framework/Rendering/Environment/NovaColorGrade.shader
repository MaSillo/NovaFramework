Shader "Hidden/Nova/ColorGrade"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _Exposure ("Exposure gain", Float) = 1
        _Saturation ("Saturation gain", Float) = 1
        _Vignette ("Vignette", Range(0, 1)) = 0
    }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            half _Exposure, _Saturation, _Vignette;

            half4 frag(v2f_img input) : SV_Target
            {
                half4 source = tex2D(_MainTex, input.uv);
                half3 rgb = source.rgb;
                #ifdef UNITY_COLORSPACE_GAMMA
                    rgb = GammaToLinearSpace(rgb);
                #endif
                half y = dot(rgb, half3(0.2126h, 0.7152h, 0.0722h));
                half2 center = input.uv * 2.0h - 1.0h;
                half edge = smoothstep(0.2h, 2.0h, dot(center, center));
                rgb = max(0.0h, lerp(y.xxx, rgb, _Saturation)) * _Exposure * (1.0h - _Vignette * edge);
                #ifdef UNITY_COLORSPACE_GAMMA
                    rgb = LinearToGammaSpace(rgb);
                #endif
                return half4(rgb, source.a);
            }
            ENDCG
        }
    }
    Fallback Off
}
