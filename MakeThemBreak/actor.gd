extends Node3D

var rig: Skeleton3D
var officer := false

var stride := 0.0
var carrying := false
var reach := 0.0
var gaze := Vector2.ZERO
var face_meshes = []
var face_keys = {}
var motion := 0.0
var footfall := -1
var shoes: AudioStreamPlayer3D

func setup_steps():
	shoes = AudioStreamPlayer3D.new()
	add_child(shoes)
	shoes.unit_size = 3
	shoes.volume_db = -10
	var clip = AudioStreamWAV.new()
	clip.format = AudioStreamWAV.FORMAT_16_BITS
	clip.mix_rate = 22050
	var data = PackedByteArray()
	data.resize(11024)
	var grit := 0.0
	for j in 5512:
		var t = j/22050.0
		grit = lerpf(grit,randf_range(-1,1),.38)
		var heel = sin(TAU*(112-105*t)*t)*exp(-29*t)
		var sole = grit*(exp(-67*t)+.5*exp(-45*absf(t-.068)))
		data.encode_s16(j*2,int(12500*(heel+sole)))
	clip.data = data
	shoes.stream = clip

func step_sound(distance,weight):
	var index = floori(distance/.62)
	if index!=footfall and weight>.45:
		shoes.pitch_scale = randf_range(.87,1.08) if officer else randf_range(1.1,1.27)
		shoes.play()
	footfall = index

func setup(id):
	officer = id == "officer"
	setup_steps()
	var path = "res://people/"+("vikram_formal" if officer else id)+".glb"
	var model = load(path).instantiate()
	add_child(model)
	for mesh in model.find_children("*","MeshInstance3D"):
		if mesh.get_blend_shape_count()==34:
			face_meshes.append(mesh)
			if face_keys.is_empty():
				for i in 34:
					face_keys[mesh.mesh.get_blend_shape_name(i)] = i
		for surface in mesh.mesh.get_surface_count():
			var mat = mesh.mesh.surface_get_material(surface)
			if not mat:
				continue
			if mesh.name in ["Hair","Eyebrows","Eyelashes"]:
				mat.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA_SCISSOR
				mat.alpha_scissor_threshold = .32
			else:
				mat.transparency = BaseMaterial3D.TRANSPARENCY_DISABLED
			mat.roughness = .79
			if officer and "Clothes" in mesh.name:
				mat.albedo_color = Color("253650")
	rig = model.find_children("*","Skeleton3D")[0]
	rig.reset_bone_poses()
	if officer:
		rotation.y = PI
		scale = Vector3.ONE*1.68/rest("Head").origin.y
		pose(0,0)
	else:
		scale = Vector3.ONE*.56/(rest("Head").origin.y-rest("Hips").origin.y)

func bone(part):
	return rig.find_bone("mixamorig_"+part)

func rest(part):
	return rig.get_bone_global_rest(bone(part))

# Rotate from the bind pose, preserving each bone's original roll.
func aim(part,child,direction):
	var from = rest(part)
	var axis = (rest(child).origin-from.origin).normalized()
	var pose_transform = rig.get_bone_global_pose(bone(part))
	pose_transform.basis = Basis(Quaternion(axis,direction.normalized()))*from.basis
	rig.set_bone_global_pose(bone(part),pose_transform)

func rotate_from_rest(part,rotation_basis):
	var transform_now = rig.get_bone_global_pose(bone(part))
	transform_now.basis = rotation_basis*rest(part).basis
	rig.set_bone_global_pose(bone(part),transform_now)

# Solve the knee in the forward plane so the foot can stay down as the hips lower.
func leg(side,s,phase,weight,sit):
	var thigh = side+"UpLeg"
	var shin = side+"Leg"
	var foot = side+"Foot"
	var upper = rest(thigh).origin.distance_to(rest(shin).origin)
	var lower = rest(shin).origin.distance_to(rest(foot).origin)
	var cycle = fposmod(phase,1.0)
	var swing = maxf(0,cycle*2-1)
	var step_z = .31-.62*minf(1,cycle*2)+.62*smoothstep(0,1,swing)
	var end = Vector3(s*.145,rest(foot).origin.y*scale.y+.105*sin(swing*PI)*weight,step_z*weight+.38*sit)
	var start = rig.get_bone_global_pose(bone(thigh)).origin
	var offset = end/scale.y-start
	var length = clampf(offset.length(),absf(upper-lower)+.001,upper+lower-.001)
	var along = (upper*upper+length*length-lower*lower)/(2*length)
	var bend = Vector3(s*.14,0,1).slide(offset.normalized()).normalized()
	var knee = offset.normalized()*along+bend*sqrt(maxf(0,upper*upper-along*along))
	aim(thigh,shin,knee)
	aim(shin,foot,offset-knee)
	rotate_from_rest(foot,Basis(Vector3.UP,.1*s)*Basis(Vector3.RIGHT,.26*sin(TAU*swing)*weight))

func expression(key,value):
	if face_keys.has(key):
		for mesh in face_meshes:
			mesh.set_blend_shape_value(face_keys[key],value)

func animate_npc(dt,t,distance,weight,sit,look_at_point,speaking,reaction,shiver,guide):
	step_sound(distance,weight)
	var phase = distance/1.24
	var step_wave = sin(TAU*phase)
	var breathing = sin(2.25*t)
	var bob = (.031*cos(phase*TAU*2+PI)-.055)*weight
	var hips = rest("Hips").origin
	hips.y = lerpf(hips.y+bob/scale.y,.59/scale.y,sit)
	hips.x += .027*step_wave*weight/scale.y
	rig.set_bone_pose_position(bone("Hips"),hips)
	var lean = .36*sin(sit*PI)+.027*sit+.018*breathing-.105*reaction
	var jitter = .012*sin(t*38) if shiver else 0.0
	var direction = (global_basis.orthonormalized().inverse()*(look_at_point-global_position))-Vector3(0,hips.y*scale.y+.65,0)
	var desired = Vector2(atan2(direction.x,maxf(.05,direction.z)),atan2(direction.y,maxf(.2,Vector2(direction.x,direction.z).length())))
	desired = desired.clamp(Vector2(-1.12,-.36),Vector2(1.12,.49))
	gaze = gaze.lerp(desired,1.0-exp(-dt*5.5))
	var twist = gaze.x*.25+.08*weight*step_wave
	rotate_from_rest("Spine1",Basis(Vector3.UP,twist)*Basis(Vector3.RIGHT,lean+jitter))
	var nod = .035*breathing+.12*reaction*sin(t*14)+.018*sin(t*10)*speaking
	rotate_from_rest("Neck",Basis(Vector3.UP,gaze.x*.6)*Basis(Vector3.RIGHT,-gaze.y*.42+lean*.4))
	rotate_from_rest("Head",Basis(Vector3.UP,gaze.x)*Basis(Vector3.RIGHT,-gaze.y+nod+.2*lean)*Basis(Vector3.BACK,.024*sin(t*1.65)))
	for side in ["Right","Left"]:
		var s = 1 if side=="Left" else -1
		leg(side,s,phase+(.5 if s<0 else 0.0),weight,sit)
		var swing = -cos(TAU*phase)*s*weight
		var point = guide if s<0 else 0.0
		var upper = Vector3(s*.14,-1,.34*swing+.03+point*1.3)
		var lower = Vector3(-s*.09,-.94+point,.32+.39*swing+point)
		var settle = smoothstep(.14,.94,sit)
		var gesture = speaking*(.5+.5*sin(t*4.6+s)) if s<0 else 0.0
		upper = upper.lerp(Vector3(.15*s,-.73+.02*breathing,1),settle)
		lower = lower.lerp(Vector3(-.38*s,.003+.33*gesture+.12*reaction,1),settle)
		aim(side+"Arm",side+"ForeArm",upper)
		aim(side+"ForeArm",side+"Hand",lower)
		for finger in ["Index","Middle","Ring","Pinky"]:
			var joint = bone(side+"Hand"+finger+"2")
			if joint>=0:
				var base = rig.get_bone_rest(joint).basis
				rig.set_bone_pose_rotation(joint,(base*Basis(Vector3.RIGHT,.42-.2*gesture)).get_rotation_quaternion())
	var blink = maxf(0,1-absf(fposmod(t+.15*sin(t),3.72)-1.72)/.109)
	for side in ["left","right"]:
		expression("eye-"+side+"-closure",blink)
		expression("eyebrows-"+side+"-inner-up",.4*reaction+.12*speaking)
	expression("mouth-open",speaking*(.22+.17*sin(19*t)+.05*sin(32*t)))
	expression("mouth-pursing",speaking*(.13+.12*sin(13*t)))

func pose(_time,_reaction):
	step_sound(stride*1.24/TAU,motion)
	for side in ["Right","Left"]:
		var s = 1 if side=="Left" else -1
		var swing = -cos(stride)*s*motion
		var lift = reach if side=="Right" else 0.0
		if carrying and side=="Right":
			lift = .74
		aim(side+"Arm",side+"ForeArm",Vector3(s*.35,-1+lift*.67,.3+.22*swing+lift))
		aim(side+"ForeArm",side+"Hand",Vector3(-s*.18,-.42+.79*lift,1))
		leg(side,s,stride/TAU+(.5 if s<0 else 0.0),motion,0)

func grip():
	return rig.global_transform * rig.get_bone_global_pose(bone("RightHand")).origin
