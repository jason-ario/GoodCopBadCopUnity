Shader "GoodCopBadCop/Saplavi Seated View"
{
    Properties
    {
        _MainTex ("Albedo", 2D) = "white" {}
        _Light ("Apartment lightmap", 2D) = "white" {}
        _Cards ("Broadcast", 2D) = "black" {}
        _BroadcastGraphics ("Bulletins and crawl", 2D) = "black" {}
        _Bake ("Baked UV or prop tint", Vector) = (1,1,0,0)
        _Surface ("Surface", Float) = 0
    }
    SubShader
    {
        Pass
        {
            Cull Off
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            Texture2D _MainTex, _Cards, _BroadcastGraphics;
            SamplerState saplavi_point_repeat_sampler;
            SamplerState saplavi_point_clamp_sampler;
            sampler2D _Light, _SaplaviHall;
            float4 _FrameSize;
            float _Interference;
            Texture2D _SaplaviBase;
            float _LampPower;
            float4 _MainTex_ST, _Bake;

            float _Seconds, _Exposure, _Channel, _Surface;
            struct Output {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 light : TEXCOORD1;
                float3 room : TEXCOORD2;
                float3 normal : TEXCOORD3;
                float4 color : COLOR;

            };
            Output vert(appdata_full v)
            {
                Output o;
                o.room = mul(unity_ObjectToWorld,v.vertex).xyz;
                o.position = mul(UNITY_MATRIX_VP,float4(o.room,1));

                // Match the 512-step clip-space grid in UserSketch.
                float w = max(abs(o.position.w), .0001);
                o.position.xy = floor(o.position.xy / w * 512+.5) * (w / 512);
                o.uv = TRANSFORM_TEX(v.texcoord,_MainTex);
                o.light = v.texcoord1.xy*_Bake.xy + _Bake.zw;
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.color = v.color;
                return o;
            }
            float randomCell(float2 p)
            {
                float3 q = frac(p.xyx * .1031);
                q += dot(q,q.yzx+33.33);
                return frac((q.x+q.y)*q.z);
            }
            float flakes(float2 p, float t)
            {
                p += float2(t*.48 + .16*sin(p.y+t), t);
                float id = randomCell(floor(p));
                float2 local = frac(p) - .2 - .6*float2(id,frac(id*67));
                return smoothstep(.0,.04, .055-length(local)) * id;
            }
            float mottling(float2 p)
            {
                float2 g = floor(p);
                float2 u = smoothstep(0,1,frac(p));
                return lerp(lerp(randomCell(g),randomCell(g+float2(1,0)),u.x),
                            lerp(randomCell(g+float2(0,1)),randomCell(g+1),u.x),u.y);
            }

            // Work in apartment space so water marks and scuffs stay put during the whip.
            float3 patina(float3 pos, float3 normal, float3 base)
            {
                float2 p = abs(normal.y)>.6 ? pos.xz : float2(pos.x+pos.z,pos.y);
                p = floor(p*54)/54;
                float grain = randomCell(p*54);
                float patch = .54*mottling(p*3)+.28*mottling(p*14)+.18*grain;
                float grime = smoothstep(.5,.78,patch);
                float wall = step(2.96,abs(pos.z))*step(.7,abs(normal.z));
                float streak = mottling(p*float2(37,1.8));
                // A little water damage beneath the sill and in the cold outer corners.
                float sill = (1-smoothstep(.65,.98,abs(pos.x)))*(1-smoothstep(.78,1.06,pos.y));
                float corner = smoothstep(1.49,1.97,abs(pos.x));
                float edge = max(1-smoothstep(.03,.39,pos.y),smoothstep(2.46,2.77,pos.y));
                float damp = wall * (pos.z < 0 ? max(sill,max(corner,edge)) : edge*corner*.55);
                float stain = smoothstep(.46,.81,patch*.72+streak*.28)*damp;
                base *= lerp(float3(1,.98,.92),float3(.64,.55,.43),grime*.62);
                base *= lerp(1,float3(.55,.49,.36),stain);
                if(abs(pos.y-.5)<.009 && abs(pos.z+.994)<.54)
                {
                    float ring = abs(length(pos.xz-float2(.55,-.765))-.053);
                    float spill = abs(length(pos.xz-float2(.46,-1.173))-.044);
                    base *= 1-.82*(1-smoothstep(.001,.006,min(ring,spill)))*(.6+.4*grain);
                }
                return base;
            }

            // Angular coordinates from the sofa. Plumes rise from the breached floors
            // and broaden as the wind carries them across the valley.
            float turbulence(float2 p)
            {
                return .54*mottling(p)+.28*mottling(p*2.13+3)+.13*mottling(p*4.41)+.05*mottling(p*9);
            }

            float3 plume(float3 sky,float2 p,float drift,float t)
            {
                float h = p.y;
                float2 flow = float2(p.x-drift*h,h-t*.043);
                float billow = turbulence(flow*33+float2(0,t*.01));
                float width = .016+max(h,0)*.33;
                float edge = abs(flow.x+width*(billow-.5)*2)/width;
                float density = (1-smoothstep(.32,1.29,edge))*smoothstep(-.026,.03,h);
                density *= 1-smoothstep(.24,.48,h);
                float3 soot = lerp(float3(.018,.024,.013),float3(.15,.173,.077),billow*billow);
                soot += float3(.21,.047,.006)*exp(-max(0,h)*24)*billow;
                return lerp(sky,soot,density*.96);
            }

            float pulse()
            {
                float t = _Seconds-8.33;
                return smoothstep(-.08,.014,t)*(1-smoothstep(.014,.72,t));
            }

            float3 courtyard(Output i)
            {
                float3 pos = i.room;
                float depth = max(1,-pos.z-.994);
                float2 q = (pos.xy-float2(1.32,1.14))/depth;
                float t = _Seconds;
                float2 wind = float2(-t*.011,t*.002);
                float3 haze = float3(.32,.57,.12);
                float3 color;
                if(i.color.a<.1)
                {
                    float cloud = turbulence(q*float2(6,12)+wind*6);
                    cloud += .23*turbulence(q*float2(19,38)+wind*16);
                    float ceiling = smoothstep(.38,.85,cloud+q.y*.64-.14);
                    color = lerp(float3(.51,.91,.18),float3(.027,.074,.034),ceiling);
                    float ridge = .126+.16*mottling(float2(q.x*12,3))+.022*mottling(float2(q.x*75,2));
                    color = lerp(color,haze*.58,1-smoothstep(ridge,ridge+.003,q.y));
                    color += pulse()*float3(.75,.55,.17)*exp(-length((q-float2(-.53,.15))*float2(5,6)));
                }
                else
                {
                    float3 n = abs(i.normal);
                    float2 face = float2(pos.x+pos.z,pos.y);
                    float wear = .46+.42*turbulence(face*float2(4,.8))+.12*randomCell(floor(face*32));
                    color = i.color.rgb*(.43+.45*n.y+.14*n.z)*wear;
                    float fog = smoothstep(6,55,depth);
                    color = lerp(color,haze*(.67+.26*turbulence(q*7+wind*8)),fog*.86);
                    if(i.color.a<.4)
                    {
                        // Only the flat across the courtyard still smoulders.
                        // Keep the other panes dark behind the same haze as the facade.
                        float embers = 1-smoothstep(.036,.065,abs(q.x+.328));
                        float flicker = turbulence(face*float2(3,1.36)-float2(t*.12,t*1.3));
                        color = lerp(float3(.025,.037,.026),haze*.52,fog);
                        color += float3(.52,.107,.009)*embers*smoothstep(.24,.77,flicker);
                    }
                    else if(i.color.a<.6) color = float3(.23,.155,.061);
                    else if(i.color.a<.8) color = float3(1,.013,.002)*step(.4,sin(t*4.6));
                    color += pulse()*float3(.35,.32,.11)*(.19+n.y*.81);
                }
                if(depth>19) color = plume(color,q-float2(-.507,.06),-.25,t);
                if(depth>25) color = plume(color,q-float2(-.699,.132),.28,t+3);
                if(depth>38) color = plume(color,q-float2(-.585,.076),-.32,t+8);
                float heat = exp(-length((q-float2(-.328,.088))*float2(36,33)));
                color += float3(.14,.034,.004)*heat*(.85+.15*sin(5*t));
                float2 glass = q*2.32;
                float ash = flakes(glass*16,t*1.74)+flakes(glass*7,t*1.2)+flakes(glass*31,t*2.48);
                color = lerp(color,float3(.89,.95,.65),saturate(ash)*.91);
                float cinders = flakes(float2(-glass.x,glass.y)*9,-t*2);
                color += float3(.26,.09,.012)*cinders;
                float film = mottling(glass*float2(62,6))*.44 + mottling(glass*9)*.56;
                return color*(1-.16*smoothstep(.56,.82,film));
            }

            // Only the recruitment breakdown peaks above one on Timeline.
            float intrusion() { return smoothstep(1.0,1.14,_Interference); }

            float3 roomLight(float3 pos, float3 n, float3 bake, float3 base)
            {
                float3 lamp = float3(.775,1.51,2.728)-pos;
                float3 bulb = float3(1.42,1.51,-1.93)-pos;
                float3 tv = float3(-1.39,1.04,-.994)-pos;
                float3 window = float3(0,1.58,-3.3)-pos;
                float3 source = pos.z > .55 ? lamp : bulb;
                float ndl = saturate(dot(n,normalize(source)));
                float ramp = smoothstep(.28,.84,ndl);
                // The fabric shade spreads light up and down the wall.
                float shadeSpread = smoothstep(.06,.48,abs(source.y));
                float spill = exp(-dot(source,source)*1.72)*(.18+.82*shadeSpread);
                ramp = lerp(ramp,ndl*.42,exp(-dot(source,source)*.97));
                // A failing circuit leaves the landing as the only warm light at the knock.
                float outage = smoothstep(9.96,10.14,_Seconds)*(1-smoothstep(15.73,16.32,_Seconds));
                float power = (1-.99*outage)*_LampPower*(.965+.035*randomCell(floor(_Seconds*13).xx));
                float3 shade = lerp(float3(.03,.04,.06),float3(.91,.8,.67),ramp);
                float3 warm = float3(1,.38,.09)*power*.125;
                // Soft bounced light remains when the floor lamp cuts out.
                float3 lighting = float3(.006,.010,.019)+float3(.034,.046,.064)*min(bake*.0045,1.05);
                lighting += warm*spill*2.12;
                lighting += warm*(.16+.84*shade)*(.08+1.62/(1+dot(source,source)*2.6));

                float flicker = .92+.035*sin(17*_Seconds)+.045*randomCell(floor(_Seconds*12).xx);
                float3 broadcast = lerp(float3(.25,.65,1.48),float3(1.28,.66,.31),_Channel);
                broadcast = lerp(broadcast,float3(.87,1.05,1.36),saturate(_Interference));
                broadcast = lerp(broadcast,float3(1.8,.018,.009),intrusion());
                float incidence = .1+.9*saturate(dot(n,normalize(tv)));
                float screenCone = smoothstep(.2,.92,-normalize(tv).x);
                float spread = .22+.78*screenCone;
                float scan = randomCell(floor(_Seconds*5).xx);
                flicker *= (.8+.28*scan)*(1-.48*outage);
                // Warm light under the door and through its pane grazes the wall.
                float2 door = pos.xy-float2(-.5,1.34);
                float landing = exp(-dot(door,door)*2.1)*smoothstep(2.40,3.1,pos.z);
                float slit = exp(-16*abs(pos.y))*exp(-3.6*abs(pos.z-3.1))*(1-smoothstep(.37,.54,abs(door.x)));
                lighting += float3(1,.21,.038)*(landing*.42+slit*2.4);
                float rim = exp(-pow(abs(pos.x+.54)*1.2,2))*exp(-abs(pos.z-2.82)*1.45);
                lighting += float3(.52,.115,.026)*rim*saturate(n.z);
                lighting += broadcast*flicker*incidence*spread*2.75/(.54+dot(tv,tv)*.91);
                lighting += (float3(.043,.13,.058)+pulse()*float3(.82,.67,.18))*(.24+.76*saturate(dot(n,normalize(window))))/(1+.47*dot(window,window));
                // Project the window opening and sash along the light direction.
                float depth = max(0,pos.z+3);
                float2 pane = pos.xy + depth*float2(-.27,.52) - float2(0,1.56);
                float blur = .006+.015*depth;
                float beam = (1-smoothstep(.69-blur,.69+blur,abs(pane.x))) *
                             (1-smoothstep(.72-blur,.72+blur,abs(pane.y)));
                beam *= smoothstep(.025-blur,.058+blur,abs(pane.x+.03));
                beam *= smoothstep(.036-blur,.074+blur,abs(pane.y-.26));
                beam *= 1-.89*smoothstep(.35,.64,abs(pane.x));
                beam *= saturate(dot(n,normalize(float3(-.27,.52,-1))))*smoothstep(.05,.4,depth);
                lighting += beam*float3(.68,1.42,.49)*(.93+2*pulse());

                float3 lit = base*lighting;
                // Ground the loose props on the rug and the table with contact shadows.
                if (pos.y < .03)
                {
                    float2 table = max(abs(pos.xz-float2(.42,-.994))-float2(.21,.45),0);
                    lit *= .41+.59*smoothstep(0,.26,length(table));
                    lit *= .52+.48*smoothstep(.02,.34,abs(abs(pos.z)-3));
                    lit *= .55+.45*smoothstep(-1.42,-1.12,pos.x);
                }
                if (abs(pos.y-.5)<.009)
                {
                    float mug = length(pos.xz-float2(.276,-1.181));
                    float ash = length(pos.xz-float2(.524,-.748));
                    lit *= .25+.75*smoothstep(.04,.103,min(mug,ash));
                }
                return lit;
            }

            // Use the animated broadcast clock so the crawl and wipes follow seeks.
            float3 broadcastCard(float2 uv)
            {
                float2 shift = float2(.00053,0);
                float2 cell = 0;
                bool bulletin = false;
                float accent = 0;
                float3 strip = 0;
                bool ticker = _Channel < .5 && uv.y < .18;
                if (_Channel < .5)
                {
                    if (ticker)
                    {
                        // A full repeat is one word plus its leading dot.
                        float2 crawl = float2(frac(uv.x*1.53 + _Seconds*.34), .5+(uv.y-.09)*1.91);
                        strip = _BroadcastGraphics.SampleLevel(saplavi_point_clamp_sampler,(crawl+float2(1,0))*.5,0).rgb;
                        strip = lerp(strip,float3(.95,.73,.42),step(.172,uv.y));
                    }
                    uv.y = (uv.y-.18)/.82;
                    if (_Seconds < 3.30)
                    {
                        // Leave the old station date under the crawl.
                        uv.y = .138+.862*uv.y;
                    }
                    else
                    {
                        bulletin = true;
                        cell.y = 1;
                        if (_Seconds < 7.18)
                        {
                            float radius = length((uv-float2(.5,.469))*float2(1.333,1));
                            float sweep = frac((_Seconds-3.30)*.95);
                            accent = (1-smoothstep(.008,.024,abs(radius-.35*sweep)))*(1-sweep);
                        }
                        else
                        {
                            cell.x = 1;
                            accent = step(.80,uv.y)*(.13+.13*sin(_Seconds*6.28));
                        }
                    }
                }
                else if (_Seconds < 20.88 + .38*uv.x)
                {
                    // The recruitment seal catches the light, then wipes to the pay offer.
                    bulletin = true;
                    float gleam = uv.x+.28*uv.y-(_Seconds-19.06)*1.26;
                    accent = .38*(1-smoothstep(.02,.16,abs(gleam)));
                }
                else cell.x = 1;

                // The original sheet has two columns. The bulletin sheet also has two rows.
                float2 card = (cell+clamp(uv,.003,.997))*float2(.5,bulletin ? .5 : 1);
                float3 color = 0;
                if (bulletin)
                {
                    color = _BroadcastGraphics.SampleLevel(saplavi_point_clamp_sampler,card,0).rgb;
                    color.r = _BroadcastGraphics.SampleLevel(saplavi_point_clamp_sampler,card+shift,0).r;
                    color.b = _BroadcastGraphics.SampleLevel(saplavi_point_clamp_sampler,card-shift,0).b;
                }
                else
                {
                    color = _Cards.SampleLevel(saplavi_point_clamp_sampler,card,0).rgb;
                    color.r = _Cards.SampleLevel(saplavi_point_clamp_sampler,card+shift,0).r;
                    color.b = _Cards.SampleLevel(saplavi_point_clamp_sampler,card-shift,0).b;
                }
                return ticker ? strip : color + accent*float3(1,.72,.28);
            }

            float4 frag(Output i) : SV_Target
            {
                float3 pos = i.room;
                float3 n = normalize(i.normal);
                float4 albedo = _MainTex.Sample(saplavi_point_repeat_sampler,i.uv);
                if (_Surface != 1) clip(albedo.a-.32);
                float3 surface = _SaplaviBase.Load(int3(i.position.xy,0)).rgb;
                // Bound inherited scene fog and lighting when drawn during a live shift.
                albedo.rgb = clamp(surface*1.35,albedo.rgb*.77,albedo.rgb*1.48);
                float3 bake = tex2D(_Light,i.light).rgb;
                // Added clutter is dynamically shaded and has no baked UV rectangle.
                if (_Surface == 5)
                {
                    albedo.rgb *= _Bake.rgb;
                    bake = 17;
                }
                float3 color = 0;

                if (_Surface == 0 || _Surface == 5 || _Surface == 7)
                    color = roomLight(pos,n,bake,patina(pos,n,albedo.rgb));
                if (_Surface == 7 && pos.y>1.34)
                {
                    float falloff = saturate(1-abs(pos.y-1.486)*4.3);
                    color += float3(1,.42,.098)*(.017+.094*falloff)*(1-smoothstep(9.96,10.14,_Seconds)*(1-smoothstep(15.73,16.32,_Seconds)))*_LampPower*(.56+.44*albedo.r);
                }
                if (_Surface == 8)
                {
                    float spec = pow(saturate(dot(n,normalize(float3(.49,.73,-.44)))),5);
                    color = (float3(.018,.022,.025)+albedo.rgb*2.5)*(.095+.045*_LampPower)
                        + float3(.045,.068,.112)*spec*_LampPower;
                }
                if (_Surface == 1)
                {
                    float2 p = (pos.zy-float2(-.994,1.0389))/float2(.2961,.2111);
                    // Bulged glass, slight gun misregistration and a slow retrace band.
                    float2 glass = p*(.958+.054*p.yx*p.yx);
                    float field = floor(_Seconds*30);
                    float tracking = 1-smoothstep(.0,.12,abs(frac(glass.y*.5+_Seconds*.49)-.5));
                    float jitter = randomCell(float2(floor(glass.y*154),field))-.5;
                    glass.x += jitter*(.002+.035*tracking+.09*_Interference);
                    color = broadcastCard(clamp(.5+.5*glass,.003,.997));
                    float rows = glass.y*87;
                    float resolve = 1-smoothstep(.28,.51,fwidth(rows));
                    float scan = .79+.21*cos(rows*6.283185);
                    float roll = frac(glass.y*.5+_Seconds*.31);
                    float noise = randomCell(floor(glass*float2(512,384))+floor(_Seconds*26));
                    color *= lerp(.9,scan,resolve)*(1.53-.46*dot(p,p));
                    color += .012*noise+.015*float3(.2,.6,1);
                    color *= 1-.105*(1-smoothstep(.0,.08,abs(roll-.5)));
                    float snow = randomCell(floor(glass*float2(132,96))+float2(field*7,field));
                    float signalLoss = saturate(_Interference + .045 + tracking*.19);
                    float3 staticColor = float3(.83,.93,1)*(.02+.95*snow*snow+.22*noise+.18*jitter);
                    color = lerp(color,staticColor,signalLoss);
                    if (intrusion()>0)
                    {
                        // Use the sideways face island on the suspect's head atlas.
                        float band = randomCell(float2(floor(glass.y*9),field));
                        float2 torn = glass;
                        torn.x += .048*sin(glass.y*16+field)+.14*(band-.5)+.055*jitter;
                        torn.y += .04*sin(torn.x*5+field*.35);
                        float2 faceUV = float2(.914,.569)+float2(torn.y*.061,-torn.x*.079);
                        float3 mask = _MainTex.SampleLevel(saplavi_point_clamp_sampler,faceUV,0).rgb;
                        float face = smoothstep(.018,.38,dot(mask,float3(.39,.47,.14)));
                        float falloff = 1-smoothstep(.76,1.12,length(torn*float2(.89,.65)));
                        float3 red = float3(1.58,.013,.003)*face*falloff*(.72+.28*scan);
                        color = lerp(color,red+float3(.21,.019,.012)*snow*snow,intrusion());
                    }
                    color *= 1-smoothstep(.975,1.02,max(abs(glass.x),abs(glass.y)));
                }
                if (_Surface == 2) color = courtyard(i);
                if (_Surface == 3)
                    color = albedo.rgb*float3(.61,.76,.69)*(.61+.29*_LampPower)*(.74+.26*mottling(pos.xz*32));
                if (_Surface == 6)
                    color = float3(1,.64,.23)*(.01+_LampPower*.25);
                if (_Surface == 4)
                {
                    float frost = randomCell(floor(pos.xy*340))-.5;
                    float2 uv = i.position.xy*_FrameSize.zw + frost*.0025;
                    float shadow = 0;
                    [unroll] for(int x=-2;x<=2;x++)
                    [unroll] for(int y=-2;y<=2;y++)
                    {
                        float2 offset = float2(x,y)*float2(_FrameSize.y*_FrameSize.z,1)*.0036;
                        shadow += tex2D(_SaplaviHall,uv+offset).r*(3-abs(x))*(3-abs(y));
                    }
                    shadow /= 81;
                    color = float3(.69,.19,.037)*(.91+(pos.y-1.59)*1.07-frost*.23)*(1-.986*shadow);
                }
                // Integrate dust only along the visible stretch of the window beam.
                float3 eye = float3(1.32,1.14,-.994);
                float3 ray = pos-eye;
                float distanceToSurface = min(3.9,length(ray));
                float3 stepRay = normalize(ray)*distanceToSurface/12;
                float3 samplePos = eye+stepRay*randomCell(i.position.xy);
                float haze = 0;
                [unroll] for(int j=0;j<12;j++)
                {
                    float d = samplePos.z+3;
                    float2 pane = samplePos.xy+d*float2(-.27,.52)-float2(0,1.56);
                    float aperture = 1-smoothstep(.45,.68,max(abs(pane.x),abs(pane.y)));
                    aperture *= .18+.82*smoothstep(.024,.14,abs(pane.y-.26));
                    haze += aperture*smoothstep(.01,.11,abs(pane.x+.03))*saturate(d*8)*saturate(1-d*.29);
                    samplePos += stepRay;
                }
                color += float3(.017,.039,.021)*haze*distanceToSurface/12*(1+2*pulse());
                return float4(color,1);
            }
            ENDCG
        }
        // Downsample bright parts of the image in HDR before the lens pass.
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment highlights
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            half4 highlights(v2f_img i) : SV_Target
            {
                float2 d = _MainTex_TexelSize.xy;
                half3 c = (tex2D(_MainTex,i.uv+d).rgb + tex2D(_MainTex,i.uv-d).rgb
                    + tex2D(_MainTex,i.uv+float2(d.x,-d.y)).rgb + tex2D(_MainTex,i.uv+float2(-d.x,d.y)).rgb)*.25;
                return half4(max(c-.44,0),1);
            }
            ENDCG
        }
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment grade
            #pragma target 3.5
            #include "UnityCG.cginc"
            sampler2D _MainTex, _SaplaviBloom;
            float _Exposure, _Seconds, _Eyelids;
            half4 grade(v2f_img i) : SV_Target
            {
                float3 col = tex2D(_MainTex,i.uv).rgb;
                float3 glow = 0;
                float2 axis = float2(1,0);
                [unroll] for (int k=0;k<16;k++)
                {
                    float2 offset = axis*float2(.006,.0107)*sqrt(k+.5);
                    glow += tex2D(_SaplaviBloom,i.uv+offset).rgb;
                    axis = float2(-.73737*axis.x-.67549*axis.y,.67549*axis.x-.73737*axis.y);
                }
                col += glow*(.68/16);
                float luma = dot(col,float3(.2126,.7152,.0722));
                col *= lerp(float3(.73,.98,1.07),float3(1.06,1.02,.935),smoothstep(.022,.38,luma));
                col = col*1.34/(1+.53*col);
                float2 p = (i.uv-.5)*float2(1.68,1.42);
                col *= 1-.64*smoothstep(.105,1.06,dot(p,p));
                float grain = frac(52.982*frac(dot(i.pos.xy,float2(.06711,.005837))+.13*floor(_Seconds*24)))-.5;
                float openEye = 1-_Eyelids;
                float y = i.uv.y-.48+.035*p.x;
                float aperture = openEye*(.86-.22*p.x*p.x);
                float lid = min(aperture*1.13-y,aperture*.88+y);
                float visibility = smoothstep(.0,.14,lid);
                return half4(max(0,col+grain*.022*sqrt(col))*_Exposure*visibility,1);
            }
            ENDCG
        }
        Pass
        {
            Name "Hall silhouette"
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vertHall
            #pragma fragment fragHall
            #include "UnityCG.cginc"
            float4 vertHall(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex); }
            half4 fragHall() : SV_Target { return 1; }
            ENDCG
        }
    }
}
