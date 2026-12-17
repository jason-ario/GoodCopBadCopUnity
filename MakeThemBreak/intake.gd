extends RefCounted

# Each case starts in the hall. Distances are measured along the same route
# for both characters, so the escort stays a step behind around the table.
var path := Curve3D.new()
var elapsed := 0.0
var ready := false
var escort
var speaker: Node3D
var attention := 0.0
var speech := 0.0
const WALK_SPEED = 1.53
const FOLLOW = 1.12

func _init(room):
	path.add_point(Vector3(7.24,0,2))
	path.add_point(Vector3(4.26,0,2),Vector3(.45,0,0),Vector3(-1.1,0,0))
	path.add_point(Vector3(2.12,0,.07),Vector3(.46,0,.98),Vector3(-.4,0,-.87))
	path.add_point(Vector3(.95,0,-.93),Vector3(.53,0,.08),Vector3(-.32,0,-.05))
	path.add_point(Vector3(0,0,-.93))
	escort = preload("res://actor.gd").new()
	room.add_child(escort)
	escort.setup("officer")
	# Gold shield on the escort's lapel.
	room.oval(escort,Vector3(.105,1.37,.156),Vector3(.076,.097,.021),"d5aa56")
	room.box(escort,Vector3(.105,1.37,.17),Vector3(.048,.017,.005),"353533")

func start(room):
	elapsed = 0
	ready = false
	speech = 0
	attention = 0
	speaker = null
	escort.show()
	room.doors[0].open = false
	room.doors[0].panel.position.z = 2
	room.suspect.gaze = Vector2.ZERO
	update(room,[],0)

func address(camera,duration):
	speaker = camera
	attention = duration+1.2
	speech = duration

func listener(players):
	if is_instance_valid(speaker) and attention>0 and in_room(speaker):
		return speaker.global_position
	var nearest = INF
	var target = Vector3(0,1.05,0)
	for p in players:
		if in_room(p.cam):
			var distance = p.cam.global_position.distance_squared_to(Vector3(0,1.25,-1))
			if distance<nearest:
				nearest = distance
				target = p.cam.global_position
	return target

func in_room(camera):
	var pos = camera.global_position
	return pos.x<4.9 and pos.z<3.9 and pos.z> -1.25

func yaw_at(distance):
	var diff = path.sample_baked(distance+.15)-path.sample_baked(distance-.15)
	return atan2(diff.x,diff.z)

func update(room,players,dt):
	elapsed += dt
	attention = maxf(0,attention-dt)
	speech = maxf(0,speech-dt)
	var actor = room.suspect
	var target = listener(players)
	var sit = 1.0
	var walk = 0.0
	var total = path.get_baked_length()
	var distance = total
	if not ready:
		var door = room.doors[0]
		var arrival = .52+total/WALK_SPEED
		var since = elapsed-arrival
		var depart = maxf(0,since-1.94)
		var out = depart*1.8
		var lead = (elapsed-.52)*WALK_SPEED
		distance = clampf(lead,0,total)
		actor.position = path.sample_baked(distance)
		actor.rotation.y = lerp_angle(yaw_at(distance),0,smoothstep(-.33,.32,since))
		walk = smoothstep(0,.28,lead)*(1-smoothstep(-.34,.03,since))
		sit = smoothstep(.29,1.43,since)
		var scoot = smoothstep(1.37,1.93,since)
		room.chair.position.z = -.29*(1-scoot)
		actor.position.z -= .4*sit-.29*scoot
		var escort_d = clampf(lead-FOLLOW,0,total-FOLLOW)-out
		escort.position = path.sample_baked(maxf(0,escort_d))
		escort.rotation.y = yaw_at(maxf(.02,escort_d))+PI*smoothstep(1.36,1.98,since)
		var guide = smoothstep(-.54,.05,since)*(1-smoothstep(.65,1.29,since))
		var pacing = smoothstep(0,.3,lead-FOLLOW)*(1-smoothstep(-.32,0,since))+smoothstep(0,.18,depart)
		var escort_target = actor.position+Vector3.UP*1.45 if since<1.36 else escort.position+escort.basis.z*3+Vector3.UP*1.7
		escort.animate_npc(dt,elapsed,escort_d+2*out,pacing,0,escort_target,0,0,false,guide)
		if since<.25:
			target = actor.position+actor.basis.z*2+Vector3.UP*1.49
		elif since<1.68:
			target = Vector3(0,.83,0)
		elif since<2.64:
			target = escort.position+Vector3.UP*1.65
		var clear = depart>0 and escort_d<1.38
		var occupied = players.any(func(p): return abs(p.body.position.x-5)<.38 and abs(p.body.position.z-2)<1.02)
		door.open = elapsed>.16 and (not clear or occupied)
		if clear and (occupied or is_equal_approx(door.panel.position.z,door.z)):
			escort.hide()
			ready = true
	actor.animate_npc(dt,elapsed,distance,walk,sit,target,smoothstep(0,.24,speech),room.reaction,room.cold,0)
