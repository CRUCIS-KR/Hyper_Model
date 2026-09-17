Shader "Hidden/BEV/Stitch"
{
    Properties
    {
        _Atlas        ("Camera Atlas (2x2)", 2D) = "black" {}
        _Lut0         ("LUT uv", 2D)             = "black" {}
        _Lut1         ("LUT weight", 2D)         = "black" {}
        _VoidColor    ("Void Color", Color)      = (0.04, 0.04, 0.05, 1)
        _VehicleColor ("Vehicle Color", Color)   = (0, 0, 0, 1)
        _FlipY        ("Flip Y", Float)          = 0
    }

    SubShader
    {
        Cull Off  ZWrite Off  ZTest Always  Blend Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _Atlas;
            sampler2D _Lut0;   // (uvA.xy, uvB.xy) 아틀라스 UV
            sampler2D _Lut1;   // (wA, wB, coverage, vehicleMask)
            fixed4 _VoidColor;
            fixed4 _VehicleColor;
            float _FlipY;

            struct v2f { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };

            v2f vert(appdata_img v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.texcoord;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float2 uv = i.uv;
                uv.y = lerp(uv.y, 1.0 - uv.y, _FlipY);

                float4 l0 = tex2D(_Lut0, uv);
                float4 l1 = tex2D(_Lut1, uv);

                float3 c = tex2D(_Atlas, l0.xy).rgb * l1.x
                         + tex2D(_Atlas, l0.zw).rgb * l1.y;

                c = lerp(_VoidColor.rgb, c, saturate(l1.z));
                c = lerp(c, _VehicleColor.rgb, saturate(l1.w));
                return float4(c, 1.0);
            }
            ENDCG
        }
    }
    Fallback Off
}
