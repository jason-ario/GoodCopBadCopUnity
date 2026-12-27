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
  if(_Shade<0){
   float v=saturate((i.world.y-1.1)/3.);
   float broad=.021*sin(1.1*i.world.x+1.94*i.world.y)+.032*cos(2.68*i.world.y-.5*i.world.x);
   return float4(float3( .955,1.,1.065)*(max(.019,.063-.026*v-.003*abs(i.world.x-1.8))+broad*.115),1);
  }
  float4 tex=tex2D(_Paper,i.uv);float coverage=1.;
  if(_Shade<.49){coverage=smoothstep(.055,.82,tex2Dbias(_Paper,float4(i.uv,0,1.40)).a);clip(coverage-.04);}
  float3 n=normalize(i.n);float d=distance(_WorldSpaceCameraPos,i.world);
  float lit=.54+.26*dot(n,normalize(float3(.4,.85,-.38)))+.14*abs(n.z);
  float tone=dot(tex.rgb,float3(.3,.59,.11));
  float l=(.048+lit*.39+.52*tone)*_Shade;
  l*=.78+.22*smoothstep(-.2,2.,i.world.y);
  // Keep the wire in the foreground, let the perimeter walls settle into the snow.
  // A spatial ramp means distant props never pop as the lens moves.
  float yard=max(smoothstep(-6.98,-3.6,i.world.z),
                 max(smoothstep(4.6,9.,abs(i.world.x-1.8)),smoothstep(15.3,19.,-i.world.z)));
  float air=smoothstep(2.7,9.,d);
  if(_Shade<.49) l=.098+.49*l+.042*air;
  l=lerp(l,.57,1.-exp(-.004*d*d));
  l=lerp(l,.36,yard*(.32+.22*air));
  if(_Shade<.49)l=lerp(.52-.19*saturate((i.world.y-1.1)/3.),l,coverage);
  // Keep the angular fence in mid gray. The booth has deeper graphite shadows.
  float level=lerp(.084,.107,smoothstep(-11.1,-7.1,i.world.z));
  float warmth=saturate((-i.world.z-9.8)*.35);
  return float4(l*level*lerp(float3(.958,1.,1.046),float3(1.05,1.,.947),warmth),1);
 }
 ENDHLSL
 }
 UsePass "Universal Render Pipeline/Lit/DepthOnly"
 UsePass "Universal Render Pipeline/Lit/DepthNormals"
 UsePass "Universal Render Pipeline/Lit/ShadowCaster"
 } }
