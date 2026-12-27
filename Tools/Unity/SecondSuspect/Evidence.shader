Shader "Hidden/SecondSuspect/Trace" {
 Properties { _Blood ("Stain",2D)="white" {} }
 SubShader {
 Tags {"Queue"="Transparent" "RenderType"="Transparent"}
 Pass {
 Blend SrcAlpha OneMinusSrcAlpha
 Offset -1,-1
 ZWrite Off
 HLSLPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 struct v { float4 pos:SV_POSITION; float3 world:TEXCOORD0; };
 v vert(float4 vertex:POSITION){
     v o; o.pos=UnityObjectToClipPos(vertex);
     o.world=mul(unity_ObjectToWorld,vertex).xyz; return o;
 }
 sampler2D _Blood;
 float4x4 _Right,_Left;
 float _Wound,_Strength;
 float stain(float3 p) {
     float radius=length(p);
     float2 uv=.5+p.xy*.46;
     float a=tex2D(_Blood,uv).a;
     float b=tex2D(_Blood,.51+p.zy*.79+p.xy*.17).a;
     return saturate(a+b*.64+.18)*(1-smoothstep(.62,1.,radius));
 }
 float4 frag(v i):SV_Target {
     float3 p=mul(_Right,float4(i.world,1)).xyz;
     float3 q=mul(_Left,float4(i.world,1)).xyz;
     float a=max(stain(p),stain(q));
     clip(a-.018);
     return float4(lerp(float3(.19,.001,.006),float3(.09,.0005,.001),_Wound)*(.52+.48*a),a*_Strength);
 }
 ENDHLSL
 }
 }
}
