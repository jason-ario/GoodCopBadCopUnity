shader_type spatial;
uniform sampler2D grain : repeat_enable, filter_linear_mipmap;
uniform vec3 paint : source_color;
uniform float polish;
uniform float metal;
varying vec3 world;
varying vec3 axis;
void vertex(){
	world = (MODEL_MATRIX * vec4(VERTEX,1.)).xyz;
	axis = abs(normalize(MODEL_NORMAL_MATRIX * NORMAL));
}
void fragment(){
	vec2 uv = axis.y>.6 ? world.xz : (axis.z>.6 ? world.xy : world.zy);
	float grit = texture(grain,uv*2.2).r;
	float stains = texture(grain,uv*.31).r;
	float pits = texture(grain,uv*6.0).r;
	float wear = smoothstep(.45,.83,stains*.67+grit*.33);
	ALBEDO = paint * (.79+.21*grit+.14*pits-.145*wear);
	ROUGHNESS = clamp(polish+.17*wear+.13*(grit-.5),.14,.94);
	METALLIC = metal;
	NORMAL_MAP = vec3(.5+.056*(grit-.5),.5+.06*(pits-.5),1.);
}
