extends Node3D

var desk = preload("res://cases.gd").new()
var room = preload("res://precinct.gd").new()
var players = []
var line = ""
var speech_time := 0.0
const TALK = [0,7,8,11]
var cooldown := 0.0
var paused := false
var tone = AudioStreamPlayer.new()
const SPAWNS = [Vector3(-.65,0,5.35),Vector3(.25,0,5.35)]

func face_entrance(body,cam,i):
	body.position = SPAWNS[i]
	# Bisect the view between the interview door and the suspect's chair.
	body.rotation.y = -.5*(atan2(5-body.position.x,body.position.z-2)+atan2(-body.position.x,body.position.z+1))
	cam.rotation.x = -.09
const PAPER = "f1e4c2"
const INK = "272620"
const GOLD = "ffc45e"
const RED = "ae3627"

func _ready():
	add_child(room)
	room.build()

	room.cast_case(0)
	add_child(tone)
	add_officer()
	refresh()
	if "--test" in OS.get_cmdline_user_args():
		test_shift()
	elif "--entrance" in OS.get_cmdline_user_args():
		set_process(false)
		set_process_input(false)
		for check in [[2.4,"entry"],[4.1,"follow"],[6.88,"sit"],[9.4,"leave"],[12.1,"ready"]]:
			while room.intake.elapsed<check[0]:
				room.advance(.025,players)
			refresh()
			await capture(check[1])
			if check[1]=="entry":
				toggle_partner()
				await capture("entrypair")
				toggle_partner()
		stand(players[0],Vector3(1.23,0,1.16),Vector3(0,1.23,-1))
		players[0].eye.global_transform = players[0].cam.global_transform
		for j in 45:
			room.advance(.025,players)
		refresh()
		await capture("look")
		await finish_checks()
	elif "--shot" in OS.get_cmdline_user_args():
		check_shot_ready()
		stand(players[0],Vector3(0,0,6.69),Vector3(0,1.17,-1))
		await get_tree().create_timer(.8).timeout
		await capture("walk")
		await benchmark("Observation")
		var p = players[0]
		stand(p,Vector3(-2.56,0,6.65),Vector3(-2.56,.91,5.43))
		await capture("office")
		use(0)
		stand(p,Vector3(6.65,0,7),Vector3(5,1.45,2))
		await capture("hall")

		toggle_partner()
		stand(players[1],Vector3(6,0,4.8),Vector3(6.65,1.3,7))
		await capture("uniform")
		toggle_partner()
		stand(p,Vector3(0,0,1.25),Vector3(0,1.17,-1))
		await capture("room")
		use(0)
		speech_time = 0
		for j in 5:
			desk.index = j
			desk.step = 0
			room.cast_case(j)
			check_shot_ready()
			refresh()
			await capture("cast"+str(j))
		toggle_partner()
		await capture("pair")
		await benchmark("Co-op")
		await finish_checks()

func check_shot_ready():
	for frame in 130:
		room.advance(.1,players)

func benchmark(label_text):
	for frame in 45:
		await get_tree().process_frame
	var start = Time.get_ticks_msec()
	for frame in 90:
		await get_tree().process_frame
	print(label_text," FPS ",90000.0/(Time.get_ticks_msec()-start))

func capture(id):
	await get_tree().process_frame
	await get_tree().process_frame
	await RenderingServer.frame_post_draw
	get_viewport().get_texture().get_image().save_png("/private/tmp/precinct-"+id+".png")

func add_officer():
	var i = players.size()
	var container = SubViewportContainer.new()
	add_child(container)
	container.stretch = true
	var view = SubViewport.new()
	container.add_child(view)
	view.world_3d = get_world_3d()
	view.audio_listener_enable_3d = i==0
	view.msaa_3d = Viewport.MSAA_2X
	var body = Node3D.new()
	room.add_child(body)
	var cam = Node3D.new()
	body.add_child(cam)
	cam.position = Vector3(0,1.69,-.215)
	face_entrance(body,cam,i)
	
	# Each viewport uses a camera following its officer in the shared world.
	var eye = Camera3D.new()
	view.add_child(eye)
	eye.near = .035
	eye.current = true
	var actor = preload("res://actor.gd").new()
	body.add_child(actor)
	actor.setup("officer")
	var ui = Control.new()
	add_child(ui)
	ui.clip_contents = true
	ui.mouse_filter = Control.MOUSE_FILTER_IGNORE
	players.append({"target":"","held":"","actor":actor,"gesture":0.0,"body":body,"cam":cam,"eye":eye,"panel":container,"ui":ui,"file":false,"pick":0,"zone":"","hint":false})
	resize_views()

func resize_views():
	var width = 1440.0/players.size()
	# Both eyes share a world. Reserve the heavier screen-space passes for solo.
	var split = players.size()==2
	var environment = room.get_world_3d().environment
	environment.ssr_enabled = not split
	environment.ssil_enabled = not split
	for i in players.size():
		var p = players[i]
		p.eye.fov = 80 if split else 62
		var view = p.eye.get_viewport()
		view.scaling_3d_mode = Viewport.SCALING_3D_MODE_FSR
		view.scaling_3d_scale = .83 if split else 1.0
		view.msaa_3d = Viewport.MSAA_DISABLED if split else Viewport.MSAA_2X
		for control in [p.panel,p.ui]:
			control.position = Vector2(i*width,0)
			control.size = Vector2(width,900)
		p.eye.global_transform = p.cam.global_transform

func toggle_partner():
	if players.size()==1:
		add_officer()
	else:
		var p = players.pop_back()
		if p.held:
			room.items[p.held].node.position = room.items[p.held].home
		for n in [p.body,p.panel,p.ui]:
			n.queue_free()
		resize_views()
	refresh()

func rect(ui,x,y,w,h,color):
	var r = ColorRect.new()
	r.color = Color(color)
	r.position = Vector2(x,y)
	r.size = Vector2(w,h)
	r.mouse_filter = Control.MOUSE_FILTER_IGNORE
	ui.add_child(r)

func label(ui,msg,x,y,w,sz,color=PAPER,bold=false):
	var l = Label.new()
	l.autowrap_mode = TextServer.AUTOWRAP_WORD_SMART
	l.text = msg
	l.position = Vector2(x,y)
	l.size.x = w
	l.add_theme_font_size_override("font_size",sz)
	var font = SystemFont.new()
	font.font_names = ["Helvetica Neue","Arial"]
	font.font_weight = 800 if bold else 500
	l.add_theme_font_override("font",font)
	l.size.x = w
	l.add_theme_color_override("font_color",Color(color))
	l.mouse_filter = Control.MOUSE_FILTER_IGNORE
	ui.add_child(l)
	return l

func refresh():
	Input.mouse_mode = Input.MOUSE_MODE_VISIBLE if paused or players[0].file else Input.MOUSE_MODE_CAPTURED
	for i in players.size():
		var p = players[i]
		var ui = p.ui
		for child in ui.get_children():
			child.queue_free()
		var w = ui.size.x
		var f = desk.file()
		rect(ui,20,20,232,48,"0d1617bf")
		label(ui,zone(p).to_upper(),36,32,210,18,GOLD,true)
		label(ui,"$ %04d" % desk.total,w-110,24,110,23,GOLD,true)
		if paused:
			rect(ui,0,60,w,840,"111617eb")
			label(ui,"ON BREAK",54,260,w-70,52,GOLD,true)
			label(ui,"Esc    Resume shift\nTab    Add / remove second officer\nF10    End game",56,350,w-70,24)
			continue
		if desk.bonus:
			rect(ui,36,490,w-72,370,"101b1bf5")
			label(ui,"CONFESSION     /     +$%d" % desk.bonus,64,515,w-125,26,GOLD,true)
			label(ui,"“"+line+"”",64,575,w-125,29)
			label(ui,"%d misses     •     %d handoffs     •     Shift total $%d" % [desk.misses,desk.assists,desk.total],64,734,w-120,18)
			label(ui,("E" if i==0 else "Enter")+"    /    "+("NEXT SUSPECT" if desk.index<4 else "START NEW SHIFT"),64,789,w-120,22,GOLD,true)
			continue
		if p.file:
			var x = 40 if w>800 else 20
			var y = 159 if w>800 else 342
			var width = 436 if w>800 else 680
			rect(ui,x,y-36,195,40,"d5a251")
			label(ui,"NIGHT SHIFT    /    0%d" % (desk.index+1),x+19,y-28,190,16,INK,true)
			rect(ui,x,y,width,488,"d5a251")
			rect(ui,x+10,y+9,width-20,466,PAPER)
			label(ui,"CENTRAL PRECINCT    •    CASE FILE",x+30,y+29,width-50,16,RED,true)
			label(ui,f[0],x+28,y+59,width-40,43,INK,true)
			rect(ui,x+30,y+124,width-60,2,INK)
			label(ui,f[1].to_upper(),x+30,y+141,width-52,18,RED,true)
			label(ui,f[2],x+30,y+174,width-60,20,INK)
			label(ui,"BEHAVIORAL NOTES",x+30,y+262,width-60,17,RED,true)
			label(ui,f[3],x+30,y+292,width-60,20,INK)
			rect(ui,x+28,y+403,width-56,50,INK)
			label(ui,("E" if i==0 else "ENTER")+"     CLOSE FILE     →",x+47,y+415,width-87,19,PAPER,true)
		else:
			rect(ui,w/2-2,448,4,4,PAPER)
			if line and speech_time>0 and zone(p)=="Interview 02":
				rect(ui,w/2-310,569,620,75,"101818d0")
				label(ui,line,w/2-290,582,580,21).horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
			var key = "E" if i==0 else "ENTER"
			var prompt = p.target
			if prompt == "Interview":
				rect(ui,w/2-160,678,320,35,"101818bc")
				prompt = desk.MOVES[TALK[p.pick]]+"    ‹ "+("Q / R" if i==0 else "U / O")+" ›"
				label(ui,f[0]+"    "+str(desk.step)+" / "+str(f[4].size()),w/2-160,683,320,18).horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
			if prompt:
				rect(ui,w/2-224,720,448,53,"101818de")
				label(ui,key+"    "+prompt,w/2-220,733,440,19,GOLD,true).horizontal_alignment = HORIZONTAL_ALIGNMENT_CENTER
			if p.hint:
				label(ui,"Lead   /   "+desk.MOVES[f[4][desk.step]],32,80,390,19,GOLD,true)
			var keys = "WASD  Move    F  File    Tab  Partner    Esc  Pause" if i==0 else "IJKL  Move    Arrows  Look    P  File"
			if not room.intake.ready:
				keys = "Escort in progress     •     "+("F" if i==0 else "P")+"  Review case file"
			elif p.held:
				keys = "Carrying "+p.held+"     •     Aim at either desk to set down"
			rect(ui,20,835,490,44,"101818b0")
			label(ui,keys,34,847,470,16)

func zone(p):
	var v = p.body.position
	if v.x>5:
		return "Hallway"
	return "Observation 01" if v.z>4 else "Interview 02"

func placement(p):
	var ray = -p.cam.global_basis.z
	var eye = p.cam.global_position
	if ray.y>-.15:
		return null
	var hit = eye + ray*((.83-eye.y)/ray.y)
	if hit.distance_to(eye)>2.25:
		return null
	for center in [Vector3.ZERO,Vector3(-3.42,0,5.08)]:
		var local = hit-center
		if abs(local.x)>1.12 or abs(local.z)>.43:
			continue
		if center.x and local.z<.26 and local.x>-.7:
			continue
		for id in room.items:
			if id!=p.held and hit.distance_to(room.items[id].node.position)<.39:
				return null
		return hit
	return null

func focus(p):
	var eye = p.cam.global_position
	var ray = -p.cam.global_basis.z
	var area = zone(p)

	if room.intake.ready and area=="Interview 02" and eye.distance_to(Vector3(4.74,1.5,.55))<1.65 and ray.dot(eye.direction_to(Vector3(4.74,1.5,.55)))>.95:
		return "Crank the AC"
	for d in room.doors:
		if not room.intake.ready and d.z==2:
			continue
		var offset = Vector3(5,1.45,d.z)-eye
		if offset.length()<2.1 and (ray.dot(offset.normalized())>.63 or offset.length()<.65):
			return ("Close" if d.open else "Open")+" door "+("02" if d.z==2 else "01")
	if area=="Hallway":
		return ""
	var best = .962
	var target = ""
	var spots = []
	if area=="Observation 01":
		spots.append(["Check archive",Vector3(-3.56,1.25,5.29),1.85])
	elif room.intake.ready:
		spots.append(["Present "+p.held if p.held else "Interview",Vector3(0,1.17,-1),2.85])
	if p.held:
		if placement(p)!=null:
			return "Set down "+p.held
	else:
		for id in room.items:
			if not players.any(func(other): return other.held==id):
				spots.append(["Pick up "+id,room.items[id].node.position,1.85])
	for spot in spots:
		var offset = spot[1]-eye
		var score = ray.dot(offset.normalized())
		if offset.length()<spot[2] and score>best:
			best = score
			target = spot[0]
	if room.intake.ready and not target and not p.held and area=="Interview 02" and placement(p)!=null:
		return "Slam the desk"
	return target

func _input(event):
	if event is InputEventMouseMotion and not ("--shot" in OS.get_cmdline_user_args() or "--entrance" in OS.get_cmdline_user_args()) and not paused and not players[0].file:
		look(players[0],event.relative*.0025)
	if not event is InputEventKey or not event.pressed or event.echo:
		return
	var k = event.keycode
	if k == KEY_ESCAPE:
		paused = !paused
		refresh()
		return
	if paused:
		if k == KEY_F10:
			get_tree().quit()
		return
	if k == KEY_TAB:
		toggle_partner()
		return
	for i in players.size():
		var p = players[i]
		if k == [KEY_E,KEY_ENTER][i]:
			use(i)
		elif k == [KEY_F,KEY_P][i]:
			p.file = !p.file
			refresh()
		elif k in [[KEY_Q,KEY_U][i],[KEY_R,KEY_O][i]]:
			p.pick = posmod(p.pick+(-1 if k in [KEY_Q,KEY_U] else 1),TALK.size())
			refresh()

func use(i):
	var p = players[i]
	var target = focus(p)
	if desk.bonus:
		if cooldown>0:
			return
		desk.advance()
		room.cast_case(desk.index)
		for j in players.size():
			face_entrance(players[j].body,players[j].cam,j)
		line = ""
		for officer in players:
			officer.file = false
			officer.held = ""
			officer.pick = 0
			officer.hint = false
	elif p.file:
		p.file = false
	elif "door" in target:
		var d = room.doors[0 if target.ends_with("02") else 1]
		if d.open and players.any(func(other): return abs(other.body.position.x-5)<.36 and abs(other.body.position.z-d.z)<1.04):
			return
		d.open = !d.open
		p.gesture = .56
	elif target=="Check archive":
		p.hint = !p.hint
	elif target.begins_with("Pick up"):
		p.held = target.trim_prefix("Pick up ")
		p.gesture = .56
	elif target.begins_with("Set down"):
		set_down(p,placement(p))
	elif target and cooldown<=0:
		var move = TALK[p.pick]
		if target.begins_with("Present"):
			move = room.items[p.held].move
			var position_on_table = Vector3.ZERO
			for x in [0,-.45,.45,-.95,.95]:
				for z in [-.3,.24]:
					var slot = Vector3(x,.83,z)
					if room.items.values().all(func(item): return item.node.position.distance_to(slot)>.38):
						position_on_table = slot
			if position_on_table==Vector3.ZERO:
				return
			set_down(p,position_on_table)
		elif target=="Crank the AC":
			move = 4
		elif target=="Slam the desk":
			move = 3
		respond(move,i)
	p.target = focus(p)
	refresh()

func set_down(p,spot):
	var item = room.items[p.held]
	item.node.global_position = spot+Vector3.UP*item.height
	item.node.rotation = Vector3.ZERO
	p.held = ""
	p.gesture = .56

func respond(move,i):
	var old = desk.step
	line = desk.act(move,i)
	speech_time = 4.0
	room.perform(move)
	room.intake.address(players[i].cam,clampf(line.length()*.057,1.15,4.0))
	players[i].gesture = .56
	sound(move,desk.step>old)
	cooldown = .7
	for officer in players:
		officer.hint = false

func sound(move,hit):
	var clip = AudioStreamWAV.new()
	clip.format = AudioStreamWAV.FORMAT_16_BITS
	clip.mix_rate = 22050
	var data = PackedByteArray()
	data.resize(22050)
	for j in 11025:
		var t = j/22050.0
		var freq = (440 if hit else 155) * (1.5 if t>.2 else 1.0)
		if move==5:
			freq = [330,440,494,330,392][int(t*10)]
		var v = sin(TAU*t*freq)*exp(-4*t)
		if move==3:
			v = (randf()-.5+sin(t*370))*exp(-14*t)
		data.encode_s16(2*j,int(v*6300))
	clip.data = data
	tone.stream = clip
	tone.play()

func look(p,d):
	p.body.rotation.y -= d.x
	p.cam.rotation.x = clampf(p.cam.rotation.x-d.y,-1.48,1.25)

func axis(a,b):
	return float(Input.is_key_pressed(a))-float(Input.is_key_pressed(b))

func clear_at(v):
	if v.z< -4.65 or v.z>9.65 or v.x< -4.65 or v.x>7.65:
		return false
	if abs(v.x-5)<.34:
		for d in room.doors:
			if abs(v.z-d.z)<.48 and abs(v.z-d.panel.position.z)>1.0:
				return true
		return false
	if v.x>5:
		return true
	if (abs(v.x)<2.75 and v.z>4 and v.z<4.9) or abs(v.z-4)<.34 or (v.z>8.65 and v.x< -1.15):
		return false
	for center in [Vector3.ZERO,Vector3(-3.42,0,5.08)]:
		if abs(v.x-center.x)<1.58 and abs(v.z-center.z)<.9:
			return false
	return abs(v.x)>.64 or abs(v.z+1.05)>.66

func _process(delta):
	if paused:
		return
	var was_ready = room.intake.ready
	room.advance(delta,players)
	if was_ready!=room.intake.ready:
		refresh()
	cooldown = maxf(0,cooldown-delta)
	if speech_time>0:
		speech_time -= delta
		if speech_time<=0:
			refresh()
	for i in players.size():
		var p = players[i]
		p.gesture = maxf(0,p.gesture-delta)
		if p.file or desk.bonus:
			continue
		var dir = Vector3(axis(KEY_D,KEY_A),0,axis(KEY_S,KEY_W))
		if i==1:
			look(p,Vector2(axis(KEY_RIGHT,KEY_LEFT),axis(KEY_DOWN,KEY_UP))*delta*2)
			dir = Vector3(axis(KEY_L,KEY_J),0,axis(KEY_K,KEY_I))
		var motion = p.body.basis * dir.normalized()*minf(delta,.06)*3
		var start = p.body.position
		for offset in [Vector3(motion.x,0,0),Vector3(0,0,motion.z)]:
			if clear_at(p.body.position+offset):
				p.body.position += offset
		var distance = start.distance_to(p.body.position)
		p.actor.stride += distance*TAU/1.24
		p.actor.motion = move_toward(p.actor.motion,1.0 if distance>.0001 else 0.0,delta*6)
		p.actor.reach = sin(PI*p.gesture/.56)
		p.actor.carrying = p.held!=""
		p.actor.pose(0,0)
		if p.held:
			var item = room.items[p.held].node
			item.global_position = p.actor.grip()+p.body.basis*Vector3(-.075,.025,-.155)
			item.rotation.y = p.body.rotation.y
		p.cam.position.y = 1.69+.015*sin(p.actor.stride*2)*p.actor.motion
		var target = focus(p)
		if target!=p.target or p.zone!=zone(p):
			p.target = target
			p.zone = zone(p)
			refresh()
		p.eye.global_transform = p.cam.global_transform

func stand(p,pos,point):
	p.body.position = pos
	p.body.rotation.y = atan2(pos.x-point.x,pos.z-point.z)
	p.cam.rotation.x = asin((point-p.cam.global_position).normalized().y)

func check_entrance():
	var p = players[0]
	assert(not room.intake.ready)
	for officer in players:
		assert(zone(officer)=="Observation 01" and clear_at(officer.body.position))
	stand(p,Vector3(0,0,1.35),Vector3(0,1.17,-1))
	use(0)
	assert(desk.step==0 and desk.misses==0)
	for frame in 130:
		room.advance(.1,players)
		if frame==85 and desk.index==1:
			players[1].body.position = Vector3(5,0,2)
		if frame==25:
			assert(room.doors[0].open and room.intake.escort.visible)
		if frame==70:
			assert(not room.intake.ready and focus(p)=="")
	assert(room.intake.ready and not room.intake.escort.visible)
	assert(room.doors[0].open==(desk.index==1))
	assert(focus(p)=="Interview")
	stand(players[1],Vector3(2,0,.3),Vector3(0,1.17,-1))
	room.intake.address(players[1].cam,1)
	for frame in 10:
		room.advance(.05,players)
	assert(room.suspect.gaze.x>.65)

func test_shift():
	toggle_partner()
	var p = players[0]
	check_entrance()
	assert(not clear_at(Vector3(0,0,4)))
	stand(p,Vector3(3.5,0,.55),Vector3(4.74,1.5,.55))
	assert(focus(p)=="Crank the AC")
	stand(p,Vector3(-3.56,0,6.7),Vector3(-3.56,1.25,5.29))
	use(0)
	assert(p.hint)
	for id in room.items:
		var pos = room.items[id].node.position
		stand(p,Vector3(pos.x,0,6.7 if pos.z>4 else 1.15),pos)
		assert(focus(p)=="Pick up "+id)

	stand(p,Vector3(-2.56,0,6.7),room.items.coffee.node.position)
	use(0)
	assert(p.held=="coffee")
	for d in room.doors:
		var gate = Vector3(5,0,d.z)
		assert(not clear_at(gate))
		stand(p,gate+Vector3.LEFT,gate+Vector3.UP*1.45)
		use(0)
		assert(d.open)
		room.advance(1,players)
		assert(clear_at(gate))
		stand(p,gate+Vector3.RIGHT,gate+Vector3.UP*1.45)
		use(0)
		room.advance(1,players)
		assert(not clear_at(gate))
	stand(p,Vector3(0,0,1.35),Vector3(0,.83,0))
	use(0)
	assert(p.held=="")
	use(0)
	assert(p.held=="coffee")
	stand(p,Vector3(0,0,1.35),Vector3(0,1.17,-1))
	use(0)
	assert(desk.step==1)
	for j in 5:
		respond((desk.file()[4][desk.step]+1)%12,0)
		assert(desk.misses==1)
		while not desk.bonus:
			var before = desk.step
			try_move(desk.file()[4][before],before%2)
			assert(desk.step==before+1)
		assert(desk.bonus==460+75*(desk.step-1))
		cooldown = 0
		use(0)
		await get_tree().process_frame
		check_entrance()
	assert(desk.index==0 and desk.total==0)
	toggle_partner()
	tone.stop()
	await get_tree().create_timer(.1).timeout
	print("PASS escort / tracking / doorway safety / doors / wall / AC / archive / 6 pickups / placement / presentation / 5 cases / shared bonus / shift reset")
	await finish_checks()

func try_move(move,i):
	var p = players[i]
	cooldown = 0
	if move==3:
		stand(p,Vector3(0,0,1.35),Vector3(0,.83,0))
	elif move==4:
		stand(p,Vector3(3.5,0,.55),Vector3(4.74,1.5,.55))
	else:
		if move in TALK:
			p.pick = TALK.find(move)
		else:
			for item in room.items.values():
				if item.move==move:
					var pos = item.node.position
					stand(p,Vector3(pos.x,0,6.7 if pos.z>4 else 1.15),pos)
					use(i)
					assert(p.held!="")
		stand(p,Vector3(0,0,1.35),Vector3(0,1.17,-1))
	use(i)

func finish_checks():
	set_process(false)
	set_process_input(false)
	players.clear()
	for node in get_children():
		node.queue_free()
	for frame in 6:
		await get_tree().process_frame
	get_tree().quit()
