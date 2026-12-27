Shader "Hidden/BestFriend/OralTissue" {
 SubShader {
 Tags {"RenderType"="Opaque" "Queue"="Geometry"}
 Pass {
 Cull Off
 HLSLPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 struct varyings {float4 pos:SV_POSITION; float4 tint:COLOR0;float3 normal:TEXCOORD0;float3 ray:TEXCOORD1;};
 varyings vert(float4 p:POSITION, float3 n:NORMAL, float4 tint:COLOR){
   varyings o; o.pos=UnityObjectToClipPos(p);o.tint=tint;
   o.normal=UnityObjectToWorldNormal(n);
   o.ray=_WorldSpaceCameraPos-mul(unity_ObjectToWorld,p).xyz;return o;
 }
 float4 frag(varyings i):SV_Target{
   float3 eye=normalize(i.ray);
   float3 n=normalize(i.normal);
   if(dot(n,eye)<0)n=-n;
   float3 light=normalize(eye+float3(-.5,1.,.1));
   float highlight=pow(saturate(dot(normalize(eye+light),n)),42.)*i.tint.a;
   float3 col=i.tint.rgb*(.52+.55*saturate(dot(n,light)))+.17*highlight;
   return float4(GammaToLinearSpace(saturate(col))*.48,1);
 }
 ENDHLSL
 }
 UsePass "Universal Render Pipeline/Lit/DepthOnly"
 UsePass "Universal Render Pipeline/Lit/DepthNormals"
 } }
