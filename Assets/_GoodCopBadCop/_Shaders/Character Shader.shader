// Toony Colors Pro+Mobile 2
// (c) 2014-2025 Jean Moreno
// Modified: Black Eyes anomaly variant

Shader "Toony Colors Pro 2/User/Character Shader"
{
	Properties
	{
		[Enum(Front, 2, Back, 1, Both, 0)] _Cull ("Render Face", Float) = 2.0
		[TCP2ToggleNoKeyword] _ZWrite ("Depth Write", Float) = 1.0
		[HideInInspector] _RenderingMode ("rendering mode", Float) = 0.0
		[HideInInspector] _SrcBlend ("blending source", Float) = 1.0
		[HideInInspector] _DstBlend ("blending destination", Float) = 0.0
		[TCP2Separator]

		//================================
		// Injected Code for 'Properties/Start'
		//================================

		[TCP2HeaderHelp(Base)]
		_BaseColor ("Color", Color) = (1,1,1,1)
		[TCP2ColorNoAlpha] _HColor ("Highlight Color", Color) = (0.75,0.75,0.75,1)
		[TCP2ColorNoAlpha] _SColor ("Shadow Color", Color) = (0.2,0.2,0.2,1)
		[MainTexture] _BaseMap ("Albedo", 2D) = "white" {}
		[TCP2Separator]

		[TCP2Header(Ramp Shading)]
		
		_RampThreshold ("Threshold", Range(0.01,1)) = 0.5
		_RampSmoothing ("Smoothing", Range(0.001,1)) = 0.5
		[TCP2Separator]
		
		_StylizedThreshold ("Stylized Threshold", 2D) = "gray" {}
		[TCP2Separator]
		
		[TCP2HeaderHelp(Sketch)]
		[Toggle(TCP2_SKETCH)] _UseSketch ("Enable Sketch Effect", Float) = 0
		_SketchTexture ("Sketch Texture", 2D) = "black" {}
		_SketchTexture_OffsetSpeed ("Sketch Texture UV Offset Speed", Float) = 120
		[TCP2Separator]

		[TCP2HeaderHelp(Black Eyes)]
		[Toggle(TCP2_BLACK_EYES)] _UseBlackEyes ("Enable Black Eyes", Float) = 0
		_EyeMaskMap ("Eye Mask", 2D) = "black" {}
		_BlackEyesStrength ("Black Eyes Strength", Range(0,1)) = 0
		[TCP2Separator]

		[TCP2HeaderHelp(Lesions)]
		[Toggle(TCP2_LESION)] _UseLesion ("Enable Lesion", Float) = 0
		_LesionMaskMap ("Lesion Texture", 2D) = "black" {}
		_LesionStrength ("Lesion Strength", Range(0,1)) = 0
		[TCP2Separator]

		[TCP2HeaderHelp(Blue Veins)]
		[Toggle(TCP2_BLUE_VEINS)] _UseBlueVeins ("Enable Blue Veins", Float) = 0
		_VeinMap ("Vein Texture", 2D) = "black" {}
		_VeinEdgeSoftness ("Edge Softness", Range(0,1)) = 0.5
		_VeinFalloff ("Reveal Falloff", Range(0,4)) = 1.0
		[TCP2Separator]
		
		[TCP2HeaderHelp(Outline)]
		_OutlineWidth ("Width", Range(0.1,4)) = 1
		_OutlineColorVertex ("Color", Color) = (0,0,0,1)
		// Outline Normals
		[TCP2MaterialKeywordEnumNoPrefix(Regular, _, Vertex Colors, TCP2_COLORS_AS_NORMALS, Tangents, TCP2_TANGENT_AS_NORMALS, UV1, TCP2_UV1_AS_NORMALS, UV2, TCP2_UV2_AS_NORMALS, UV3, TCP2_UV3_AS_NORMALS, UV4, TCP2_UV4_AS_NORMALS)]
		_NormalsSource ("Outline Normals Source", Float) = 0
		[TCP2MaterialKeywordEnumNoPrefix(Full XYZ, TCP2_UV_NORMALS_FULL, Compressed XY, _, Compressed ZW, TCP2_UV_NORMALS_ZW)]
		_NormalsUVType ("UV Data Type", Float) = 0
		[TCP2Separator]
		
		[Enum(ToonyColorsPro.ShaderGenerator.Culling)] _faceCulling ("Face Culling", Float) = 2

		[ToggleOff(_RECEIVE_SHADOWS_OFF)] _ReceiveShadowsOff ("Receive Shadows", Float) = 1

		[TCP2HeaderHelp(Dither Fade)]
		_DitherFade ("Dither Fade (1 = opaque)", Range(0,1)) = 1
		[TCP2Separator]

		// Avoid compile error if the properties are ending with a drawer
		[HideInInspector] __dummy__ ("unused", Float) = 0
	}

	SubShader
	{
		Tags
		{
			"RenderPipeline" = "UniversalPipeline"
			"RenderType"="Opaque"
		}

		HLSLINCLUDE
		#define fixed half
		#define fixed2 half2
		#define fixed3 half3
		#define fixed4 half4

		#if UNITY_VERSION >= 202020
			#define URP_10_OR_NEWER
		#endif
		#if UNITY_VERSION >= 202120
			#define URP_12_OR_NEWER
		#endif
		#if UNITY_VERSION >= 202220
			#define URP_14_OR_NEWER
		#endif

		// Texture/Sampler abstraction
		#define TCP2_TEX2D_WITH_SAMPLER(tex)						TEXTURE2D(tex); SAMPLER(sampler##tex)
		#define TCP2_TEX2D_NO_SAMPLER(tex)							TEXTURE2D(tex)
		#define TCP2_TEX2D_SAMPLE(tex, samplertex, coord)			SAMPLE_TEXTURE2D(tex, sampler##samplertex, coord)
		#define TCP2_TEX2D_SAMPLE_LOD(tex, samplertex, coord, lod)	SAMPLE_TEXTURE2D_LOD(tex, sampler##samplertex, coord, lod)

		#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
		#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
		#if defined(URP_12_OR_NEWER)
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DBuffer.hlsl"
		#endif

		// Uniforms

		// Shader Properties
		TCP2_TEX2D_WITH_SAMPLER(_BaseMap);
		TCP2_TEX2D_WITH_SAMPLER(_StylizedThreshold);
		TCP2_TEX2D_WITH_SAMPLER(_SketchTexture);
		TCP2_TEX2D_WITH_SAMPLER(_EyeMaskMap);
		TCP2_TEX2D_WITH_SAMPLER(_LesionMaskMap);
		TCP2_TEX2D_WITH_SAMPLER(_VeinMap);

		CBUFFER_START(UnityPerMaterial)
			
			// Shader Properties
			float _OutlineWidth;
			fixed4 _OutlineColorVertex;
			float4 _BaseMap_ST;
			fixed4 _BaseColor;
			float4 _StylizedThreshold_ST;
			float _RampThreshold;
			float _RampSmoothing;
			float4 _SketchTexture_ST;
			half _SketchTexture_OffsetSpeed;
			fixed4 _SColor;
			fixed4 _HColor;
			float4 _EyeMaskMap_ST;
			half _BlackEyesStrength;
			float4 _LesionMaskMap_ST;
			half _LesionStrength;
			float4 _VeinMap_ST;
			float _VeinEdgeSoftness;
			float _VeinFalloff;
			half _DitherFade;
			//================================
			// Injected Code for 'Variables/Inside CBuffer'
			//================================

		CBUFFER_END

		#define _SnapResolution 512

		// UV light arrays — declared outside UnityPerMaterial so they can be set
		// per-renderer via MaterialPropertyBlock (arrays cannot live inside a CBuffer
		// and still be overridden per-renderer in URP).
		//
		// _UVLightPositions  : xyz = world position, w = range
		// _UVLightDirections : xyz = normalized forward direction of the cone
		// _UVLightParams     : x   = cos(halfAngle)
		#define UV_LIGHT_MAX_COUNT 4
		float4 _UVLightPositions[UV_LIGHT_MAX_COUNT];
		float4 _UVLightDirections[UV_LIGHT_MAX_COUNT];
		float4 _UVLightParams[UV_LIGHT_MAX_COUNT];
		int    _UVLightCount;

		// Subdermal worm (SubdermalWormAnomaly) — set per-renderer via MaterialPropertyBlock, so it
		// needs no keyword: _WormParams.w == 0 (the default) skips everything.
		// The worm is a chain of capsules through points on the skin, so it can crawl in any direction.
		// _WormPoints[i] : xyz = world point on the skin for body segment i (head = 0), w = thickness (0-1 taper)
		// _WormSides[i]  : xyz = outward ray from the local bone axis through that point (depth is measured along it)
		// _WormParams    : x = bulge height, y = width sigma (world), z = depth tolerance off the skin, w = worm count
		// _WormTint      : rgb = bruise tint, a = tint strength
		// _WormShade     : x = per-pixel bump strength (normal tilt multiplier), y = flank crease darkening
		#define WORM_MAX_SEGMENTS 8
		#define WORM_MAX_COUNT 2
		float4 _WormBounds[WORM_MAX_COUNT]; // center.xyz and squared influence radius
		float4 _WormPoints[WORM_MAX_SEGMENTS * WORM_MAX_COUNT];
		float4 _WormSides[WORM_MAX_SEGMENTS * WORM_MAX_COUNT];
		float4 _WormParams;
		float4 _WormTint;
		float4 _WormShade;

		float SubdermalWormMask(float3 positionWS)
		{
			int count = min((int)_WormParams.w, WORM_MAX_COUNT);
			float sigma2 = max(_WormParams.y * _WormParams.y, 1e-10);
			float invSigma2 = 1.0 / sigma2;
			float cutoff2 = 9.0 * sigma2;
			float depthTolerance = _WormParams.z;
			float mask = 0.0;

			[loop]
			for (int worm = 0; worm < count; worm++)
			{
				float3 delta = positionWS - _WormBounds[worm].xyz;
				if (dot(delta, delta) > _WormBounds[worm].w) continue;

				// Each chain is independent. Never join one tail to the next head.
				int first = worm * WORM_MAX_SEGMENTS;
				[loop]
				for (int segment = 0; segment < WORM_MAX_SEGMENTS - 1; segment++)
				{
					int i = first + segment;
					float3 a = _WormPoints[i].xyz;
					float3 ab = _WormPoints[i + 1].xyz - a;
					float3 w = positionWS - a;

					// _WormSides holds the outward ray each path point was placed along. Everything on
					// that ray counts as "under" the worm, so depth is stripped along it before measuring
					// width. This keeps the ridge on steep, recessed skin (beside the nose, eye sockets,
					// mouth corners), where the measured surface steps away from the real one.
					float3 n = _WormSides[i].xyz + _WormSides[i + 1].xyz;
					n *= rsqrt(max(dot(n, n), 1e-10));
					float3 abT = ab - dot(ab, n) * n;
					float3 wT = w - dot(w, n) * n;
					float t = saturate(dot(wT, abT) / max(dot(abT, abT), 1e-10));

					// Off-skin offset along the ray: ignored within tolerance.
					float dn = dot(w - ab * t, n);
					if (abs(dn) > depthTolerance) continue;

					float3 vt = wT - abT * t;
					float d2 = dot(vt, vt);
					if (d2 > cutoff2) continue;

					float taper = lerp(_WormPoints[i].w, _WormPoints[i + 1].w, t);
					mask = max(mask, exp(-d2 * invSigma2) * taper);
				}
			}
			return mask;
		}

		// Returns the displaced object-space position and the worm mask (0 when inactive).
		float3 SubdermalWormDisplaceOS(float3 positionOS, float3 normalOS, out float mask)
		{
			mask = 0.0;
			if (_WormParams.w < 0.5) return positionOS;

			float3 positionWS = TransformObjectToWorld(positionOS);
			float3 normalWS = normalize(TransformObjectToWorldNormal(normalOS));
			mask = SubdermalWormMask(positionWS);
			positionWS += normalWS * (_WormParams.x * mask);
			return TransformWorldToObject(positionWS);
		}

		// Per-pixel bump: perturbs the shading normal from the worm's height field (surface-gradient
		// method), so the ridge catches light and shadow even on low-poly meshes where too few
		// vertices sit under the worm for the vertex displacement to read. Returns the worm mask.
		float SubdermalWormBump(float3 positionWS, inout float3 normalWS)
		{
			if (_WormParams.w < 0.5) return 0.0;

			float mask = SubdermalWormMask(positionWS);
			float height = mask * _WormParams.x * _WormShade.x;

			float3 dpdx = ddx(positionWS);
			float3 dpdy = ddy(positionWS);
			float dhdx = ddx(height);
			float dhdy = ddy(height);
			float3 r1 = cross(dpdy, normalWS);
			float3 r2 = cross(normalWS, dpdx);
			float det = dot(dpdx, r1);
			float3 surfGrad = (det < 0.0 ? -1.0 : 1.0) * (dhdx * r1 + dhdy * r2);
			float3 bumped = abs(det) * normalWS - surfGrad;
			if (dot(bumped, bumped) > 1e-20) normalWS = normalize(bumped);
			return mask;
		}

		// Hash without sin and uniform across platforms
		// Adapted from: https://www.shadertoy.com/view/4djSRW (c) 2014 - Dave Hoskins - CC BY-SA 4.0 License
		float2 hash22(float2 p)
		{
			float3 p3 = frac(p.xyx * float3(443.897, 441.423, 437.195));
			p3 += dot(p3, p3.yzx + 19.19);
			return frac((p3.xx+p3.yz)*p3.zy);
		}

		// Screen-door (ordered dither) fade, driven by _DitherFade (1 = opaque, 0 = invisible).
		// Keeps the material opaque (depth, shadows, outline all stay correct) — every pass
		// clips the same pixel pattern. Pass the fragment's SV_POSITION.xy (pixel coordinates).
		float DitherBayer2(float2 a)
		{
			a = floor(a);
			return frac(a.x * 0.5 + a.y * a.y * 0.75);
		}

		float DitherBayer4(float2 a)
		{
			return DitherBayer2(0.5 * a) * 0.25 + DitherBayer2(a);
		}

		void ApplyDitherFade(float2 pixelPos)
		{
			if (_DitherFade < 0.999)
				clip(_DitherFade - DitherBayer4(pixelPos) - 0.001);
		}
		
		// Built-in renderer (CG) to SRP (HLSL) bindings
		#define UnityObjectToClipPos TransformObjectToHClip
		#define _WorldSpaceLightPos0 _MainLightPosition
		
		#if defined(_DBUFFER)
			// Derived from 'ApplyDecal' in URP's DBuffer.hlsl, directly fetch the decal data so that we can blend it accordingly
			DecalSurfaceData GetDecals(float4 positionCS)
			{
				FETCH_DBUFFER(DBuffer, _DBufferTexture, int2(positionCS.xy));

				DecalSurfaceData decalSurfaceData = (DecalSurfaceData)0;
				DECODE_FROM_DBUFFER(DBuffer, decalSurfaceData);

				#if !defined(_DBUFFER_MRT3)
					decalSurfaceData.MAOSAlpha = 0;
				#endif

				return decalSurfaceData;
			}
		#endif

		ENDHLSL

		// Outline Include
		HLSLINCLUDE

		#pragma multi_compile_fog

		struct appdata_outline
		{
			float4 vertex : POSITION;
			float3 normal : NORMAL;
			#if TCP2_UV1_AS_NORMALS
			float4 texcoord0 : TEXCOORD0;
		#elif TCP2_UV2_AS_NORMALS
			float4 texcoord1 : TEXCOORD1;
		#elif TCP2_UV3_AS_NORMALS
			float4 texcoord2 : TEXCOORD2;
		#elif TCP2_UV4_AS_NORMALS
			float4 texcoord3 : TEXCOORD3;
		#endif
		#if TCP2_COLORS_AS_NORMALS
			float4 vertexColor : COLOR;
		#endif
		#if TCP2_TANGENT_AS_NORMALS
			float4 tangent : TANGENT;
		#endif
			UNITY_VERTEX_INPUT_INSTANCE_ID
		};

		struct v2f_outline
		{
			float4 vertex : SV_POSITION;
			float4 vcolor : TEXCOORD0;
			float pack1 : TEXCOORD1; /* pack1.x = fogFactor */
			UNITY_VERTEX_INPUT_INSTANCE_ID
			UNITY_VERTEX_OUTPUT_STEREO
		};

		v2f_outline vertex_outline (appdata_outline v)
		{
			v2f_outline output = (v2f_outline)0;

			UNITY_SETUP_INSTANCE_ID(v);
			UNITY_TRANSFER_INSTANCE_ID(v, output);
			UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

			//================================
			// Injected Code for 'Outline Pass/Vertex Shader/Start'
			//================================

			// Shader Properties Sampling
			float __outlineWidth = ( _OutlineWidth );
			float4 __outlineColorVertex = ( _OutlineColorVertex.rgba );

		#ifdef TCP2_COLORS_AS_NORMALS
			//Vertex Color for Normals
			float3 normal = (v.vertexColor.xyz*2) - 1;
		#elif TCP2_TANGENT_AS_NORMALS
			//Tangent for Normals
			float3 normal = v.tangent.xyz;
		#elif TCP2_UV1_AS_NORMALS || TCP2_UV2_AS_NORMALS || TCP2_UV3_AS_NORMALS || TCP2_UV4_AS_NORMALS
			#if TCP2_UV1_AS_NORMALS
				#define uvChannel texcoord0
			#elif TCP2_UV2_AS_NORMALS
				#define uvChannel texcoord1
			#elif TCP2_UV3_AS_NORMALS
				#define uvChannel texcoord2
			#elif TCP2_UV4_AS_NORMALS
				#define uvChannel texcoord3
			#endif
		
			#if TCP2_UV_NORMALS_FULL
			//UV for Normals, full
			float3 normal = v.uvChannel.xyz;
			#else
			//UV for Normals, compressed
			#if TCP2_UV_NORMALS_ZW
				#define ch1 z
				#define ch2 w
			#else
				#define ch1 x
				#define ch2 y
			#endif
			float3 n;
			//unpack uvs
			v.uvChannel.ch1 = v.uvChannel.ch1 * 255.0/16.0;
			n.x = floor(v.uvChannel.ch1) / 15.0;
			n.y = frac(v.uvChannel.ch1) * 16.0 / 15.0;
			//- get z
			n.z = v.uvChannel.ch2;
			//- transform
			n = n*2 - 1;
			float3 normal = n;
			#endif
		#else
			float3 normal = v.normal;
		#endif
		
		#if TCP2_ZSMOOTH_ON
			//Correct Z artefacts
			normal = UnityObjectToViewPos(normal);
			normal.z = -_ZSmooth;
		#endif
			float size = 1;

			float __wormMask;
			v.vertex.xyz = SubdermalWormDisplaceOS(v.vertex.xyz, v.normal, __wormMask);
		
		#if !defined(SHADOWCASTER_PASS)
			output.vertex = UnityObjectToClipPos(v.vertex.xyz);
			normal = mul(UNITY_MATRIX_M, float4(normal, 0)).xyz;
			float2 clipNormals = normalize(mul(UNITY_MATRIX_VP, float4(normal,0)).xy);
			half2 screenRatio = half2(1.0, _ScreenParams.x / _ScreenParams.y);
			half2 outlineWidth = (__outlineWidth / 100) * screenRatio;
			output.vertex.xy += clipNormals.xy * outlineWidth;
			
		#else
			v.vertex = v.vertex + float4(normal,0) * __outlineWidth * size * 0.01;
		#endif
		
			output.vcolor.xyzw = __outlineColorVertex;
			output.pack1.x = ComputeFogFactor(output.vertex.z);

			return output;
		}

		float4 fragment_outline (v2f_outline input) : SV_Target
		{
			UNITY_SETUP_INSTANCE_ID(input);
			UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

			ApplyDitherFade(input.vertex.xy);

			// Shader Properties Sampling
			float4 __outlineColor = ( float4(1,1,1,1) );

			half4 outlineColor = __outlineColor * input.vcolor.xyzw;
			outlineColor.rgb = MixFog(outlineColor.rgb, input.pack1.x);

			return outlineColor;
		}

		ENDHLSL
		// Outline Include End
		Pass
		{
			Name "Main"
			Tags
			{
				"LightMode"="UniversalForward"
			}
		Blend [_SrcBlend] [_DstBlend]
		Cull [_Cull]
		ZWrite [_ZWrite]

			HLSLPROGRAM
			// Required to compile gles 2.0 with standard SRP library
			// All shaders must be compiled with HLSLcc and currently only gles is not using HLSLcc by default
			#pragma prefer_hlslcc gles
			#pragma exclude_renderers d3d11_9x
			#pragma target 3.0

			// -------------------------------------
			// Material keywords
			#pragma shader_feature_local _ _RECEIVE_SHADOWS_OFF

			// -------------------------------------
			// Universal Render Pipeline keywords
			#pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
			#pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
			#pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
			#pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

			#pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
			#pragma multi_compile _ SHADOWS_SHADOWMASK
			#pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
			#pragma multi_compile _ _CLUSTER_LIGHT_LOOP
			#include_with_pragmas "Packages/com.unity.render-pipelines.core/ShaderLibrary/FoveatedRenderingKeywords.hlsl"

			// -------------------------------------
			#include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"

			//--------------------------------------
			// GPU Instancing
			#pragma multi_compile_instancing

			#pragma vertex Vertex
			#pragma fragment Fragment
			#include "Assets/_GoodCopBadCop/_Shaders/SkyRim.hlsl"

			//--------------------------------------
			// Toony Colors Pro 2 keywords
		#pragma shader_feature_local _ _ALPHAPREMULTIPLY_ON
			#pragma multi_compile_local_fragment _ TCP2_SKETCH
			#pragma multi_compile_local_fragment _ TCP2_BLACK_EYES
			#pragma multi_compile_local_fragment _ TCP2_LESION
			#pragma multi_compile_local_fragment _ TCP2_BLUE_VEINS

			// vertex input
			struct Attributes
			{
				float4 vertex       : POSITION;
				float3 normal       : NORMAL;
				float4 texcoord0 : TEXCOORD0;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			// vertex output / fragment input
			struct Varyings
			{
				float4 positionCS     : SV_POSITION;
				float3 normal         : NORMAL;
				float4 worldPosAndFog : TEXCOORD0;
			#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
				float4 shadowCoord    : TEXCOORD1; // compute shadow coord per-vertex for the main light
			#endif
			#ifdef _ADDITIONAL_LIGHTS_VERTEX
				half3 vertexLights : TEXCOORD2;
			#endif
				float4 screenPosition : TEXCOORD3;
				float2 pack1 : TEXCOORD4; /* pack1.xy = texcoord0 */
				float2 pack2 : TEXCOORD5; /* pack2.x = fogFactor, pack2.y = subdermal worm mask */
				UNITY_VERTEX_INPUT_INSTANCE_ID
				UNITY_VERTEX_OUTPUT_STEREO
			};

			#if USE_FORWARD_PLUS || USE_CLUSTER_LIGHT_LOOP
				// Fake InputData struct needed for Forward+ macro
				struct InputDataForwardPlusDummy
				{
					float3  positionWS;
					float2  normalizedScreenSpaceUV;
				};
			#endif

			Varyings Vertex(Attributes input)
			{
				Varyings output = (Varyings)0;

				UNITY_SETUP_INSTANCE_ID(input);
				UNITY_TRANSFER_INSTANCE_ID(input, output);
				UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

				//================================
				// Injected Code for 'Main Pass/Vertex Shader/Start'
				//================================

				// Texture Coordinates
				output.pack1.xy.xy = input.texcoord0.xy * _BaseMap_ST.xy + _BaseMap_ST.zw;

				// Subdermal worm bulge (no-op unless SubdermalWormAnomaly feeds this renderer)
				float wormMask;
				input.vertex.xyz = SubdermalWormDisplaceOS(input.vertex.xyz, input.normal, wormMask);
				output.pack2.y = wormMask;

				VertexPositionInputs vertexInput = GetVertexPositionInputs(input.vertex.xyz);
			#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
				output.shadowCoord = GetShadowCoord(vertexInput);
			#endif
				float4 clipPos = vertexInput.positionCS;
				// PS1-style vertex snapping
				clipPos.xy = floor(clipPos.xy / clipPos.w * _SnapResolution + 0.5) / _SnapResolution * clipPos.w;

				float4 screenPos = ComputeScreenPos(clipPos);
				output.screenPosition.xyzw = screenPos;

				VertexNormalInputs vertexNormalInput = GetVertexNormalInputs(input.normal);
			#ifdef _ADDITIONAL_LIGHTS_VERTEX
				// Vertex lighting
				output.vertexLights = VertexLighting(vertexInput.positionWS, vertexNormalInput.normalWS);
			#endif

				// world position
				output.worldPosAndFog = float4(vertexInput.positionWS.xyz, 0);

				// Computes fog factor per-vertex
				output.worldPosAndFog.w = ComputeFogFactor(vertexInput.positionCS.z);

				// normal
				output.normal = normalize(vertexNormalInput.normalWS);

				// clip position
				output.positionCS = clipPos;

				return output;
			}

			half4 Fragment(Varyings input
			) : SV_Target
			{
				UNITY_SETUP_INSTANCE_ID(input);
				UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

				ApplyDitherFade(input.positionCS.xy);

				float3 positionWS = input.worldPosAndFog.xyz;
				float3 normalWS = normalize(input.normal);

				// Subdermal worm: per-pixel ridge (no-op unless SubdermalWormAnomaly feeds this renderer)
				float wormMaskPS = SubdermalWormBump(positionWS, normalWS);

				//Screen Space UV
				float2 screenUV = input.screenPosition.xyzw.xy / input.screenPosition.xyzw.w;
				
				// Shader Properties Sampling
				float4 __albedo = ( TCP2_TEX2D_SAMPLE(_BaseMap, _BaseMap, input.pack1.xy).rgba );
				float4 __mainColor = ( _BaseColor.rgba );
				float __alpha = ( __albedo.a * __mainColor.a );
				float __ambientIntensity = ( 1.0 );
				float __stylizedThreshold = ( TCP2_TEX2D_SAMPLE(_StylizedThreshold, _StylizedThreshold, input.pack1.xy * _StylizedThreshold_ST.xy + _StylizedThreshold_ST.zw).a );
				float __stylizedThresholdScale = ( 1.0 );
				float __rampThreshold = ( _RampThreshold );
				float __rampSmoothing = ( _RampSmoothing );
				float3 __sketchColor = ( float3(0,0,0) );
				float3 __sketchTexture = ( TCP2_TEX2D_SAMPLE(_SketchTexture, _SketchTexture, screenUV * _ScreenParams.zw * _SketchTexture_ST.xy + _SketchTexture_ST.zw + hash22(floor(_Time.xx * _SketchTexture_OffsetSpeed.xx) / _SketchTexture_OffsetSpeed.xx)).aaa );
				float __sketchThresholdScale = ( 1.0 );
				float3 __shadowColor = ( _SColor.rgb );
				float3 __highlightColor = ( _HColor.rgb );

				// main texture
				half3 albedo = __albedo.rgb;
				half alpha = __alpha;

				// URP Decals
				#if defined(_DBUFFER)
					#if defined(_DBUFFER_MRT2) || defined(_DBUFFER_MRT3)
						#define HAS_DECAL_NORMALS
					#endif
					#if defined(_DBUFFER_MRT3)
						#define HAS_DECAL_MAOS
					#endif

					DecalSurfaceData decals = GetDecals(input.positionCS);
					albedo.rgb = albedo.rgb * decals.baseColor.a + decals.baseColor.rgb;
					#if defined(HAS_DECAL_NORMALS)
						// Always test the normal as we can have decompression artifact
						if (decals.normalWS.w < 1.0)
						{
							normalWS.xyz = normalize(normalWS.xyz * decals.normalWS.w + decals.normalWS.xyz);
						}
					#endif
				#endif

				half3 emission = half3(0,0,0);
				
				albedo *= __mainColor.rgb;

				// Subdermal worm — bruised, stretched skin over the bulge so it reads from the front too
				// (vertex displacement alone only shows at grazing angles with toon shading).
				{
					half wormMask = (half)max(input.pack2.y, wormMaskPS);
					albedo = lerp(albedo, albedo * _WormTint.rgb, saturate(wormMask * _WormTint.a));
					// Darken the flanks where the skin folds in beside the ridge.
					half crease = saturate(4.0 * wormMask * (1.0 - wormMask));
					albedo *= 1.0 - saturate(_WormShade.y * crease);
				}

				// Lesion effect — blend into albedo so it receives toon shading, not raw unlit colour.
				#if defined(TCP2_LESION)
				{
					half4 lesionSample = TCP2_TEX2D_SAMPLE(_LesionMaskMap, _LesionMaskMap, input.pack1.xy * _LesionMaskMap_ST.xy + _LesionMaskMap_ST.zw);
					albedo.rgb = lerp(albedo.rgb, lesionSample.rgb, lesionSample.a * _LesionStrength);
				}
				#endif

				// main light: direction, color, distanceAttenuation, shadowAttenuation
			#if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
				float4 shadowCoord = input.shadowCoord;
			#elif defined(MAIN_LIGHT_CALCULATE_SHADOWS)
				float4 shadowCoord = TransformWorldToShadowCoord(positionWS);
			#else
				float4 shadowCoord = float4(0, 0, 0, 0);
			#endif

			#if defined(URP_10_OR_NEWER)
				#if defined(SHADOWS_SHADOWMASK) && defined(LIGHTMAP_ON)
					half4 shadowMask = SAMPLE_SHADOWMASK(input.staticLightmapUV);
				#elif !defined (LIGHTMAP_ON)
					half4 shadowMask = unity_ProbesOcclusion;
				#else
					half4 shadowMask = half4(1, 1, 1, 1);
				#endif

				Light mainLight = GetMainLight(shadowCoord, positionWS, shadowMask);
			#else
				Light mainLight = GetMainLight(shadowCoord);
			#endif

			#if defined(_SCREEN_SPACE_OCCLUSION) || defined(USE_FORWARD_PLUS) || defined(USE_CLUSTER_LIGHT_LOOP)
				float2 normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
			#endif

				// ambient or lightmap
				// Samples SH fully per-pixel. SampleSHVertex and SampleSHPixel functions
				// are also defined in case you want to sample some terms per-vertex.
				half3 bakedGI = SampleSH(normalWS);
				half occlusion = 1;

				half3 indirectDiffuse = bakedGI;
				indirectDiffuse *= occlusion * albedo * __ambientIntensity;

				half3 lightDir = mainLight.direction;
				half3 lightColor = mainLight.color.rgb;

				half atten = mainLight.shadowAttenuation * mainLight.distanceAttenuation;

				half ndl = dot(normalWS, lightDir);
				float stylizedThreshold = __stylizedThreshold;
				stylizedThreshold -= 0.5;
				stylizedThreshold *= __stylizedThresholdScale;
				ndl += stylizedThreshold;
				half3 ramp;
				
				half rampThreshold = __rampThreshold;
				half rampSmooth = __rampSmoothing * 0.5;
				ndl = saturate(ndl);
				ramp = smoothstep(rampThreshold - rampSmooth, rampThreshold + rampSmooth, ndl);

				// apply attenuation
				ramp *= atten;

				half3 color = half3(0,0,0);
				half3 accumulatedRamp = ramp * max(lightColor.r, max(lightColor.g, lightColor.b));
				half3 accumulatedColors = ramp * lightColor.rgb;

				// Additional lights loop
			#ifdef _ADDITIONAL_LIGHTS
				uint pixelLightCount = GetAdditionalLightsCount();

				#if USE_FORWARD_PLUS || USE_CLUSTER_LIGHT_LOOP
					// Additional directional lights in Forward+
					for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
					{
						CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK

						Light light = GetAdditionalLight(lightIndex, positionWS, shadowMask);

						#if defined(_LIGHT_LAYERS)
							if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
						#endif
						{
							half atten = light.shadowAttenuation * light.distanceAttenuation;

							#if defined(_LIGHT_LAYERS)
								half3 lightDir = half3(0, 1, 0);
								half3 lightColor = half3(0, 0, 0);
								if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
								{
									lightColor = light.color.rgb;
									lightDir = light.direction;
								}
							#else
								half3 lightColor = light.color.rgb;
								half3 lightDir = light.direction;
							#endif

							half ndl = dot(normalWS, lightDir);
							float stylizedThreshold = __stylizedThreshold;
							stylizedThreshold -= 0.5;
							stylizedThreshold *= __stylizedThresholdScale;
							ndl += stylizedThreshold;
							half3 ramp;
							
							ndl = saturate(ndl);
							ramp = smoothstep(rampThreshold - rampSmooth, rampThreshold + rampSmooth, ndl);

							// apply attenuation (shadowmaps & point/spot lights attenuation)
							ramp *= atten;

							accumulatedRamp += ramp * max(lightColor.r, max(lightColor.g, lightColor.b));
							accumulatedColors += ramp * lightColor.rgb;

						}
					}

					// Data with dummy struct used in Forward+ macro (LIGHT_LOOP_BEGIN)
					InputDataForwardPlusDummy inputData;
					inputData.normalizedScreenSpaceUV = normalizedScreenSpaceUV;
					inputData.positionWS = positionWS;
				#endif

				LIGHT_LOOP_BEGIN(pixelLightCount)
				{
					#if defined(URP_10_OR_NEWER)
						Light light = GetAdditionalLight(lightIndex, positionWS, shadowMask);
					#else
						Light light = GetAdditionalLight(lightIndex, positionWS);
					#endif
					half atten = light.shadowAttenuation * light.distanceAttenuation;

					#if defined(_LIGHT_LAYERS)
						half3 lightDir = half3(0, 1, 0);
						half3 lightColor = half3(0, 0, 0);
						if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
						{
							lightColor = light.color.rgb;
							lightDir = light.direction;
						}
					#else
						half3 lightColor = light.color.rgb;
						half3 lightDir = light.direction;
					#endif

					half ndl = dot(normalWS, lightDir);
					float stylizedThreshold = __stylizedThreshold;
					stylizedThreshold -= 0.5;
					stylizedThreshold *= __stylizedThresholdScale;
					ndl += stylizedThreshold;
					half3 ramp;
					
					ndl = saturate(ndl);
					ramp = smoothstep(rampThreshold - rampSmooth, rampThreshold + rampSmooth, ndl);

					// apply attenuation (shadowmaps & point/spot lights attenuation)
					ramp *= atten;

					accumulatedRamp += ramp * max(lightColor.r, max(lightColor.g, lightColor.b));
					accumulatedColors += ramp * lightColor.rgb;

				}
				LIGHT_LOOP_END
			#endif
			#ifdef _ADDITIONAL_LIGHTS_VERTEX
				color += input.vertexLights * albedo;
			#endif

				accumulatedRamp = saturate(accumulatedRamp);
				
				// Sketch
				#if defined(TCP2_SKETCH)
				half3 sketchColor = lerp(__sketchColor, half3(1,1,1), __sketchTexture);
				half3 sketch = lerp(sketchColor, half3(1,1,1), saturate(accumulatedRamp * __sketchThresholdScale));
				#endif
				half3 shadowColor = (1 - accumulatedRamp.rgb) * __shadowColor;
				accumulatedRamp = accumulatedColors.rgb * __highlightColor + shadowColor;
				color += albedo * accumulatedRamp;
				#if defined(TCP2_SKETCH)
				color.rgb *= sketch.rgb;
				#endif

				// apply ambient
				color += indirectDiffuse;
				color += SkyRim(positionWS, normalWS, occlusion);

				// Black Eyes effect — applied after full lighting is composited.
				// Zeroing the lit color at the masked region ensures the eyes are
				// unlit black regardless of shadow/highlight state.
				#if defined(TCP2_BLACK_EYES)
				{
					half eyeMask = TCP2_TEX2D_SAMPLE(_EyeMaskMap, _EyeMaskMap, input.pack1.xy * _EyeMaskMap_ST.xy + _EyeMaskMap_ST.zw).r;
					half blackWeight = eyeMask * _BlackEyesStrength;
					color = lerp(color, half3(0, 0, 0), blackWeight);
				}
				#endif

				// Blue veins effect — reveals a vein texture within each active UV light's cone.
				// Positions/directions/params are pushed per-renderer from C# via MaterialPropertyBlock.
				// The gradient mirrors UVReveal.shader: nd combines lateral and depth distances in
				// cone-normalised 2D space so the mask fades smoothly from the apex outward.
				#if defined(TCP2_BLUE_VEINS)
				{
					float combinedMask = 0.0;
					for (int uvIdx = 0; uvIdx < _UVLightCount; uvIdx++)
					{
						float3 lightPos   = _UVLightPositions[uvIdx].xyz;
						float  lightRange = _UVLightPositions[uvIdx].w;
						float3 lightDir   = _UVLightDirections[uvIdx].xyz;
						float  cosOuter   = _UVLightParams[uvIdx].x;

						float3 toFrag     = positionWS - lightPos;
						float  depthAlong = dot(toFrag, lightDir);

						float validMask = step(0.001, depthAlong) * step(depthAlong, lightRange);

						float perpDist     = length(toFrag - depthAlong * lightDir);
						float tanHalfAngle = sqrt(max(1.0 - cosOuter * cosOuter, 0.0)) / max(cosOuter, 0.001);
						float coneRadius   = depthAlong * tanHalfAngle;

						float nd_lat   = saturate(perpDist   / max(coneRadius,  0.001));
						float nd_depth = saturate(depthAlong / max(lightRange,  0.001));

						// Combined nd in cone-normalised 2D space (hypotenuse, max = 1).
						float nd = saturate(length(float2(nd_lat, nd_depth)) * 0.7071);

						float softBand = max(_VeinEdgeSoftness, 0.001);
						float edgeMask = 1.0 - smoothstep(1.0 - softBand, 1.0, nd_lat);

						float baseGrad    = 1.0 - smoothstep(0.0, 1.0, nd);
						float falloffMask = pow(baseGrad, max(_VeinFalloff, 0.5));

						combinedMask = max(combinedMask, edgeMask * falloffMask * validMask);
					}
					half4 veinSample = TCP2_TEX2D_SAMPLE(_VeinMap, _VeinMap, input.pack1.xy * _VeinMap_ST.xy + _VeinMap_ST.zw);
					color.rgb = lerp(color.rgb, veinSample.rgb, veinSample.a * combinedMask);
				}
				#endif

				// Premultiply blending
				#if defined(_ALPHAPREMULTIPLY_ON)
					color.rgb *= alpha;
				#endif

				color += emission;

				// Mix the pixel color with fogColor. You can optionally use MixFogColor to override the fogColor with a custom one.
				float fogFactor = input.worldPosAndFog.w;
				color = MixFog(color, fogFactor);

				return half4(color, alpha);
			}
			ENDHLSL
		}

		// Outline
		Pass
		{
			Name "Outline"
			Tags { "LightMode" = "Outline" }
			Tags
			{
			}
			Cull Front

			HLSLPROGRAM

			#pragma vertex vertex_outline
			#pragma fragment fragment_outline

			#pragma target 3.0

			#pragma multi_compile _ TCP2_COLORS_AS_NORMALS TCP2_TANGENT_AS_NORMALS TCP2_UV1_AS_NORMALS TCP2_UV2_AS_NORMALS TCP2_UV3_AS_NORMALS TCP2_UV4_AS_NORMALS
			#pragma multi_compile _ TCP2_UV_NORMALS_FULL TCP2_UV_NORMALS_ZW
			#pragma multi_compile_instancing

			ENDHLSL
		}
		// Depth & Shadow Caster Passes
		HLSLINCLUDE

		#if defined(SHADOW_CASTER_PASS) || defined(DEPTH_ONLY_PASS)

			#define fixed half
			#define fixed2 half2
			#define fixed3 half3
			#define fixed4 half4

			float3 _LightDirection;
			float3 _LightPosition;

			struct Attributes
			{
				float4 vertex   : POSITION;
				float3 normal   : NORMAL;
				float4 texcoord0 : TEXCOORD0;
				UNITY_VERTEX_INPUT_INSTANCE_ID
			};

			struct Varyings
			{
				float4 positionCS     : SV_POSITION;
			#if defined(DEPTH_NORMALS_PASS)
				float3 normalWS : TEXCOORD0;
			#endif
				float2 pack0 : TEXCOORD1; /* pack0.xy = texcoord0 */
			#if defined(DEPTH_ONLY_PASS)
				UNITY_VERTEX_INPUT_INSTANCE_ID
				UNITY_VERTEX_OUTPUT_STEREO
			#endif
			};

			float4 GetShadowPositionHClip(Attributes input)
			{
				float3 positionWS = TransformObjectToWorld(input.vertex.xyz);
				float3 normalWS = TransformObjectToWorldNormal(input.normal);

				#if _CASTING_PUNCTUAL_LIGHT_SHADOW
					float3 lightDirectionWS = normalize(_LightPosition - positionWS);
				#else
					float3 lightDirectionWS = _LightDirection;
				#endif
				float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, lightDirectionWS));

				#if UNITY_REVERSED_Z
					positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
				#else
					positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
				#endif

				return positionCS;
			}

			Varyings ShadowDepthPassVertex(Attributes input)
			{
				Varyings output = (Varyings)0;
				UNITY_SETUP_INSTANCE_ID(input);
				#if defined(DEPTH_ONLY_PASS)
					UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
				#endif

				//================================
				// Injected Code for 'Depth + Shadow Caster Pass/Vertex Shader/Start'
				//================================

				// Texture Coordinates
				output.pack0.xy.xy = input.texcoord0.xy * _BaseMap_ST.xy + _BaseMap_ST.zw;

				// Keep depth/shadows in sync with the subdermal worm bulge.
				float wormMask;
				input.vertex.xyz = SubdermalWormDisplaceOS(input.vertex.xyz, input.normal, wormMask);

				#if defined(DEPTH_ONLY_PASS)
					output.positionCS = TransformObjectToHClip(input.vertex.xyz);
					#if defined(DEPTH_NORMALS_PASS)
						float3 normalWS = TransformObjectToWorldNormal(input.normal);
						output.normalWS = normalWS; // already normalized in TransformObjectToWorldNormal
					#endif
				#elif defined(SHADOW_CASTER_PASS)
					output.positionCS = GetShadowPositionHClip(input);
				#else
					output.positionCS = float4(0,0,0,0);
				#endif

				return output;
			}

			half4 ShadowDepthPassFragment(
				Varyings input
	#if defined(DEPTH_NORMALS_PASS) && defined(_WRITE_RENDERING_LAYERS)
		#if UNITY_VERSION >= 60020000
				, out uint outRenderingLayers : SV_Target1
		#else
				, out float4 outRenderingLayers : SV_Target1
		#endif
	#endif
			) : SV_TARGET
			{
				#if defined(DEPTH_ONLY_PASS)
					UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
				#endif

				ApplyDitherFade(input.positionCS.xy);

				// Shader Properties Sampling
				float4 __albedo = ( TCP2_TEX2D_SAMPLE(_BaseMap, _BaseMap, input.pack0.xy).rgba );
				float4 __mainColor = ( _BaseColor.rgba );
				float __alpha = ( __albedo.a * __mainColor.a );

				half3 albedo = half3(1,1,1);
				half alpha = __alpha;
				half3 emission = half3(0,0,0);

				#if defined(DEPTH_NORMALS_PASS)
					#if defined(_WRITE_RENDERING_LAYERS)
						#if UNITY_VERSION >= 60020000
							outRenderingLayers = EncodeMeshRenderingLayer();
						#else
							outRenderingLayers = float4(EncodeMeshRenderingLayer(GetMeshRenderingLayer()), 0, 0, 0);
						#endif
					#endif

					#if defined(URP_12_OR_NEWER)
						return float4(input.normalWS.xyz, 0.0);
					#else
						return float4(PackNormalOctRectEncode(TransformWorldToViewDir(input.normalWS, true)), 0.0, 0.0);
					#endif
				#endif

				return 0;
			}

		#endif
		ENDHLSL

		Pass
		{
			Name "ShadowCaster"
			Tags
			{
				"LightMode" = "ShadowCaster"
			}

			ZWrite On
			ZTest LEqual
			Cull [_faceCulling]

			HLSLPROGRAM
			// Required to compile gles 2.0 with standard srp library
			#pragma prefer_hlslcc gles
			#pragma exclude_renderers d3d11_9x
			#pragma target 2.0

			// using simple #define doesn't work, we have to use this instead
			#pragma multi_compile SHADOW_CASTER_PASS

			//--------------------------------------
			// GPU Instancing
			#pragma multi_compile_instancing
			#pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

			#pragma vertex ShadowDepthPassVertex
			#pragma fragment ShadowDepthPassFragment

			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
			#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

			ENDHLSL
		}

		Pass
		{
			Name "DepthOnly"
			Tags
			{
				"LightMode" = "DepthOnly"
			}

			ZWrite On
			ColorMask 0
			Cull [_Cull]

			HLSLPROGRAM

			// Required to compile gles 2.0 with standard srp library
			#pragma prefer_hlslcc gles
			#pragma exclude_renderers d3d11_9x
			#pragma target 2.0

			//--------------------------------------
			// GPU Instancing
			#pragma multi_compile_instancing

			// using simple #define doesn't work, we have to use this instead
			#pragma multi_compile DEPTH_ONLY_PASS

			#pragma vertex ShadowDepthPassVertex
			#pragma fragment ShadowDepthPassFragment

			ENDHLSL
		}

		Pass
		{
			Name "DepthNormals"
			Tags
			{
				"LightMode" = "DepthNormals"
			}

			ZWrite On
			Cull [_faceCulling]

			HLSLPROGRAM
			#pragma exclude_renderers gles gles3 glcore
			#pragma target 2.0

			#pragma multi_compile_instancing

			// using simple #define doesn't work, we have to use this instead
			#pragma multi_compile DEPTH_ONLY_PASS
			#pragma multi_compile DEPTH_NORMALS_PASS

			#pragma vertex ShadowDepthPassVertex
			#pragma fragment ShadowDepthPassFragment

			ENDHLSL
		}

	}

	FallBack "Hidden/InternalErrorShader"
	CustomEditor "ToonyColorsPro.ShaderGenerator.MaterialInspector_SG2"
}
