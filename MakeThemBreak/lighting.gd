extends RefCounted

static func environment(room):
	var world = WorldEnvironment.new()
	var e = Environment.new()
	world.environment = e
	room.add_child(world)
	e.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	e.ambient_light_color = Color("98b6ce")
	e.ambient_light_energy = .28
	e.tonemap_mode = Environment.TONE_MAPPER_ACES
	e.tonemap_exposure = 1.13
	e.tonemap_white = 5
	e.ssao_enabled = true
	e.ssao_radius = .65
	e.ssao_intensity = 2.4
	e.ssao_detail = .65
	e.ssr_enabled = true
	e.ssr_max_steps = 36
	e.ssil_enabled = true
	e.ssil_radius = 2.5
	e.ssil_intensity = 1.3
	e.glow_enabled = true
	e.glow_intensity = .64
	e.glow_bloom = .035
	e.glow_hdr_threshold = 1.22
	e.volumetric_fog_enabled = true
	e.volumetric_fog_density = .032
	e.volumetric_fog_length = 18
	e.volumetric_fog_albedo = Color("becfdb")
	e.volumetric_fog_anisotropy = .25
	e.volumetric_fog_ambient_inject = .15
	e.volumetric_fog_temporal_reprojection_enabled = true
	e.adjustment_enabled = true
	e.adjustment_contrast = 1.045
	e.adjustment_saturation = .87

static func spot(room,source,target,tint,energy,angle,distance,fog):
	var l = SpotLight3D.new()
	room.add_child(l)
	l.position = source
	l.look_at(target,Vector3.FORWARD if abs((source-target).normalized().y)>.99 else Vector3.UP)
	l.light_color = Color(tint)
	l.light_energy = energy
	l.light_volumetric_fog_energy = fog
	l.spot_angle = angle
	l.spot_range = distance
	l.spot_angle_attenuation = 1.15
	l.shadow_enabled = true
	l.shadow_bias = .028
	l.shadow_normal_bias = .55
	l.shadow_blur = 1.8
	return l

static func dress(room):
	var noise = NoiseTexture2D.new()
	var pattern = FastNoiseLite.new()
	pattern.noise_type = FastNoiseLite.TYPE_SIMPLEX_SMOOTH
	pattern.frequency = .029
	pattern.fractal_octaves = 6
	noise.noise = pattern
	noise.seamless = true
	noise.width = 512
	noise.height = 512
	for key in ["605f58","666660","707574","a19b88","394f50","374e50","475857","62645e","776352","56635c","777d77","73766e"]:
		var mat = ShaderMaterial.new()
		mat.shader = preload("res://finish.gdshader")
		mat.set_shader_parameter("grain",noise)
		mat.set_shader_parameter("paint",Color(key))
		mat.set_shader_parameter("polish",.33 if key=="707574" else (.22 if key in ["605f58","666660","777d77"] else .57))
		mat.set_shader_parameter("metal",.59 if key in ["707574","777d77"] else .04)
		for node in room.find_children("*","MeshInstance3D",true,false):
			if node.material_override==room.materials[key]:
				node.material_override = mat
	spot(room,Vector3(-.46,3.05,.24),Vector3(0,.9,-.78),"ffe1b0",4.5,52,5.2,2.25)
	spot(room,Vector3(1.2,2.98,-2.42),Vector3(0,1,-1),"8bc9de",3.4,38,5,1.35)
	spot(room,Vector3(0,3.1,7),Vector3(0,0,7),"95c5db",2.1,55,5,.6)
	spot(room,Vector3(0,3.31,-3.67),Vector3(0,1.75,-4.9),"ffd4a2",1.3,42,3.0,.36)
	for z in [2,7]:
		spot(room,Vector3(4.1,3.15,z),Vector3(5,1.6,z),"a0c9d8",1.65,52,3.8,.6)
	# High slatted window and cold exterior light.
	room.box(room,Vector3(-4.87,2.45,-1.6),Vector3(.09,1.28,4.45),"182628")
	room.box(room,Vector3(-4.81,2.45,-1.6),Vector3(.04,1.04,4.07),"ccedff")
	for i in 11:
		room.box(room,Vector3(-4.61,1.89+i*.114,-1.6),Vector3(.21,.051,4.36),"293333").rotation.z = -.21
	for z in [-3.73,-2.3,-.87,.54]:
		room.box(room,Vector3(-4.6,2.45,z),Vector3(.23,1.24,.055),"263133")
	spot(room,Vector3(-4.48,2.78,-1.9),Vector3(0,1,-.65),"9bd8ff",9.5,28,9,2.75)
	for z in [-3,1,5,9]:
		spot(room,Vector3(6.5,3.24,z),Vector3(6.5,0,z),"ffd8a4" if z!=5 else "acd9e9",4.8,66,5.9,1.25)
	for x in [5.38,5.56,7.61]:
		room.box(room,Vector3(x,3.16,2.5),Vector3(.092,.092,15),"374342")
		for z in range(-4,10,2):
			room.box(room,Vector3(x,3.16,z),Vector3(.135,.135,.055),"1e2726")
	for z in [-2,4.5,8.8]:
		room.box(room,Vector3(7.85,2.43,z),Vector3(.12,.62,1.45),"25312e")
		for j in 9:
			room.box(room,Vector3(7.77,2.2+j*.056,z),Vector3(.035,.022,1.38),"666961")
	for x in [-3.56,3.57]:
		room.box(room,Vector3(x,2.45,-4.84),Vector3(1.42,.52,.1),"1f292b")
		for j in 8:
			room.box(room,Vector3(x,2.25+j*.055,-4.77),Vector3(1.34,.02,.06),"626863")
	room.box(room,Vector3(6.5,1.28,-4.88),Vector3(1.7,2.56,.09),"243435")
	room.box(room,Vector3(6.5,1.1,-4.78),Vector3(1.45,.07,.09),"848477")
	room.word("EXIT",Vector3(6.5,2.82,-4.72),.19,"ff412a")
	room.box(room,Vector3(6.5,2.82,-4.8),Vector3(.72,.29,.12),"101717")
	room.lamp(Vector3(6.5,2.76,-4.54),"ff4324",.58).omni_range = 1.6
	for z in [2,7]:
		room.box(room,Vector3(5.42,2.45,z+.94),Vector3(.8,.44,.064),"1a2729")
		room.word("02" if z==2 else "01",Vector3(5.42,2.45,z+1),.29,"a0fff4")
