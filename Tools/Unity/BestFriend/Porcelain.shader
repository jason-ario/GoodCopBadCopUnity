Shader "Hidden/BestFriend/Porcelain" {
 Properties { _Paper ("Original",2D)="white" {} _Shade("Density",Float)=1 }
 SubShader { Tags {"RenderType"="Opaque"} Pass {
 Cull Off
 HLSLPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include "UnityCG.cginc"
 struct v {float4 p:SV_POSITION;float3 world:TEXCOORD0;float3 n:TEXCOORD1;float2 uv:TEXCOORD2;};
 sampler2D _Paper;float4 _Paper_ST;float _Shade;
 v vert(float4 pos:POSITION,float3 normal:NORMAL,float2 uv:TEXCOORD0){
  v o;o.p=UnityObjectToClipPos(pos);o.n=UnityObjectToWorldNormal(normal);
  o.world=mul(unity_ObjectToWorld,pos).xyz;o.uv=TRANSFORM_TEX(uv,_Paper);return o;
 }
 float4 frag(v i):SV_Target{
  float4 tex=tex2D(_Paper,i.uv);if(_Shade<.49)clip(tex.a-.25);
  float3 n=normalize(i.n);float d=distance(_WorldSpaceCameraPos,i.world);
  float lit=.54+.26*dot(n,normalize(float3(.4,.85,-.38)))+.14*abs(n.z);
  float tone=dot(tex.rgb,float3(.3,.59,.11));
  float l=(.048+lit*.39+.52*tone)*_Shade;
  l*=.78+.22*smoothstep(-.2,2.,i.world.y);
  l=lerp(l,.62,1.-exp(-.0027*d*d));
  return float4(l*.147,l*.147,l*.147,1);
 }
 ENDHLSL
 }
 UsePass "Universal Render Pipeline/Lit/DepthOnly"
 UsePass "Universal Render Pipeline/Lit/DepthNormals"
 UsePass "Universal Render Pipeline/Lit/ShadowCaster"
 } }
