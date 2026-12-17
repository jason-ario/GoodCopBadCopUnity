extends Node3D

var materials = {}
var doors = []
var items = {}
var suspect:Node3D
var intake
var chair = Node3D.new()

var reaction := 0.0
var cold := false
var vent:OmniLight3D

func shape(parent, mesh, pos, size, color):
	var n = MeshInstance3D.new()
	n.mesh = mesh
	if not materials.has(color):
		var m = StandardMaterial3D.new()
		m.albedo_color = Color(color)
		if color in ["fffada","ff412a","a0fff4","ccedff"]:
			m.emission_enabled = true
			m.emission = Color(color)
			m.emission_energy_multiplier = 4.5
		materials[color] = m
	n.material_override = materials[color]
	parent.add_child(n)
	n.position = pos
	n.scale = size
	return n

func box(parent,pos,size,color):
	return shape(parent,BoxMesh.new(),pos,size,color)

func oval(parent,pos,size,color):
	var mesh = SphereMesh.new()
	mesh.radial_segments = 20
	mesh.rings = 12
	return shape(parent,mesh,pos,size,color)

func word(msg,pos,sz,color="ece5cf"):
	var l = Label3D.new()
	l.text = msg
	l.outline_size = 0
	l.font_size = 72
	l.pixel_size = sz/72
	l.modulate = Color(color)
	add_child(l)
	l.position = pos
	return l

func lamp(pos,tint,power):
	var l = OmniLight3D.new()
	add_child(l)
	l.position = pos
	l.light_color = Color(tint)
	l.light_energy = power
	l.omni_range = 6
	l.shadow_enabled = true
	l.shadow_bias = .035
	l.shadow_blur = 1.6
	l.light_volumetric_fog_energy = .23
	return l

func build():
	preload("res://lighting.gd").environment(self)
	for x in range(-5,8):
		for z in range(-5,10):
			box(self,Vector3(x+.5,-.06,z+.5),Vector3(.996,.12,.996),["605f58","666660"][(x+z+10)%2])
	box(self,Vector3(1.5,3.55,2.5),Vector3(13,.1,15),"62645e")
	for x in range(-5,9):
		box(self,Vector3(x,3.485,2.5),Vector3(.018,.03,15),"393b37")
	for z in range(-5,11):
		box(self,Vector3(1.5,3.485,z),Vector3(13,.03,.018),"393b37")
	for wall in [[1.5,-5,13,0],[1.5,10,13,0],[-5,2.5,15,1],[8,2.5,15,1],[5,-1.875,6.25,1],[5,4.5,3.5,1],[5,8.875,2.25,1],[-3.75,4,2.5,0],[3.75,4,2.5,0]]:
		var w = Node3D.new()
		add_child(w)
		w.position = Vector3(wall[0],0,wall[1])
		w.rotation.y = wall[3]*PI/2
		for band in [[1.75,3.5,.16,"a19b88"],[.68,1.36,.18,"394f50"],[1.36,.07,.2,"222b2b"],[.08,.16,.22,"222b2b"],[3.36,.1,.22,"4d514d"]]:
			box(w,Vector3(0,band[0],0),Vector3(wall[2],band[1],band[2]),band[3])
	for z in [2,7]:
		make_door(z,"02    INTERVIEW" if z==2 else "01    OBSERVATION")
	for z in [-3,1,5,9]:
		box(self,Vector3(6.5,3.38,z),Vector3(1.45,.08,.25),"fffada")
		lamp(Vector3(6.5,2.95,z),"ffe0ba",.32)
		for x in [5.32,7.68]:
			box(self,Vector3(x,.005,z),Vector3(.05,.01,4),"be963c")
	for z in [-1,7]:
		box(self,Vector3(0,3.26,z),Vector3(2.2,.16,.78),"22292a")
		for side in [-1,1]:
			box(self,Vector3(0,3.17,z+side*.21),Vector3(2,.03,.14),"fffada")
		lamp(Vector3(0,2.98,z+.7),"ffebcb" if z<0 else "a7cedd",.49 if z<0 else .35)
	lamp(Vector3(-3.1,2.5,6.3),"ffdc9f",1.15)
	lamp(Vector3(3,2.6,1.9),"bdd8ed",.62)
	vent = lamp(Vector3(1.7,2,-3.6),"65dbff",.58)
	# The opaque side faces the suspect. The observation side is tinted glass.
	box(self,Vector3(0,.47,4),Vector3(5,.94,.18),"374e50")
	box(self,Vector3(0,3.09,4),Vector3(5,.82,.18),"a19b88")
	for y in [.95,2.68]:
		box(self,Vector3(0,y,4),Vector3(5.1,.09,.32),"202929")
	for x in [-2.5,2.5]:
		box(self,Vector3(x,1.81,4),Vector3(.09,1.8,.29),"202929")
	var glass = shape(self,QuadMesh.new(),Vector3(0,1.81,4),Vector3(5,1.74,1),"67a1a1")
	glass.material_override.transparency = BaseMaterial3D.TRANSPARENCY_ALPHA
	glass.material_override.albedo_color.a = .115
	glass.cast_shadow = GeometryInstance3D.SHADOW_CASTING_SETTING_OFF
	var mirror = shape(self,QuadMesh.new(),Vector3(0,1.81,3.99),Vector3(5,1.74,1),"17292d")
	mirror.rotation.y = PI
	mirror.material_override.metallic = .66
	mirror.material_override.roughness = .2
	word("02",Vector3(0,2.18,-4.89),.93,"16211f")
	word("INTERVIEW",Vector3(0,1.59,-4.86),.2,"16211f")
	word("OBSERVATION    /    01",Vector3(0,2.99,4.1),.19,"303632")
	word("HALLWAY   →",Vector3(3.62,1.86,4.11),.19,"283333")
	word("REC   ●",Vector3(2.09,2.68,4.18),.075,"ff412a")
	box(self,Vector3(1.89,3,-4.65),Vector3(.34,.23,.48),"232426")
	oval(self,Vector3(1.98,3,-4.4),Vector3.ONE*.056,"ff412a")
	for origin in [Vector3.ZERO,Vector3(-3.42,0,5.08)]:
		box(self,origin+Vector3(0,.79,0),Vector3(2.65,.075,1.25),"776352" if origin.x else "707574")
		box(self,origin+Vector3(0,.73,0),Vector3(2.6,.06,1.21),"252e30")
		for a in [-1,1]:
			for b in [-1,1]:
				box(self,origin+Vector3(a*1.18,.36,b*.5),Vector3(.07,.72,.07),"343937")
	for i in 4:
		var x = -4.36+.83*i
		box(self,Vector3(x,1,9.42),Vector3(.8,2,.84),"39433e")
		for j in 4:
			box(self,Vector3(x,.26+j*.49,8.98),Vector3(.75,.45,.08),"56635c")
			box(self,Vector3(x,.32+j*.49,8.92),Vector3(.2,.06,.06),"222826")
			box(self,Vector3(x,.22+j*.49,8.93),Vector3(.13,.05,.025),"dacfa7")
	box(self,Vector3(-3.56,2.1,4.13),Vector3(2.09,1.22,.06),"815738")
	for i in 8:
		box(self,Vector3(-4.26+i%4*.47,2.36-floor(i/4.0)*.52,4.18),Vector3(.33,.42,.02),"e2d6bd").rotation.z = sin(i)*.17
	box(self,Vector3(-3.56,1.23,5),Vector3(1,.78,.55),"242928")
	word("CASE ARCHIVE",Vector3(-3.56,1.25,5.29),.104,"a0fff4")
	add_child(chair)
	box(chair,Vector3(0,.51,-1.05),Vector3(.57,.07,.58),"473931")
	box(chair,Vector3(0,.86,-1.34),Vector3(.58,.74,.08),"473931")
	for x in [-.24,.24]:
		for z in [-1.27,-.83]:
			box(chair,Vector3(x,.25,z),Vector3(.045,.5,.045),"25292a")
	for side in [-1,1]:
		var x = side*2.25
		box(self,Vector3(x,1.18,4.24),Vector3(.09,.47,.13),"192626")
		box(self,Vector3(x,1.28,4.32),Vector3(.036,.06,.014),"ff412a")
	# Observation ledge, microphone and monitor panel.
	box(self,Vector3(0,.94,4.38),Vector3(5.1,.065,.51),"222b2b")
	box(self,Vector3(1.13,1.025,4.42),Vector3(.67,.12,.32),"192626")
	for i in 9:
		box(self,Vector3(.89+i*.06,1.09,4.42),Vector3(.03,.012,.09),"a0fff4" if i<3 else "777d77")
	box(self,Vector3(-.93,1.02,4.38),Vector3(.25,.08,.2),"192626")
	box(self,Vector3(-.93,1.19,4.39),Vector3(.019,.33,.019),"192626").rotation.x = .48
	oval(self,Vector3(-.93,1.34,4.47),Vector3(.073,.073,.15),"172020")
	stations()
	preload("res://lighting.gd").dress(self)

func make_door(z,title):
	box(self,Vector3(5,3,z),Vector3(.2,1,1.52),"73766e")
	for side in [-1,1]:
		box(self,Vector3(5,1.25,z+side*.75),Vector3(.3,2.5,.08),"22292b")
		word(title if side==1 else "HALLWAY",Vector3(5+.115*side,2.78,z),.15).rotation.y = side*PI/2
		box(self,Vector3(5+.15*side,1.41,z-.92),Vector3(.12,.28,.18),"202728")
		box(self,Vector3(5+.22*side,1.48,z-.92),Vector3(.025,.05,.11),"a0fff4")
	var door = Node3D.new()
	add_child(door)
	door.position = Vector3(5,0,z)
	box(door,Vector3(0,1.25,0),Vector3(.12,2.5,1.46),"475857")
	box(door,Vector3(0,.2,0),Vector3(.13,.31,1.4),"777d77")
	box(door,Vector3(0,1.18,-.55),Vector3(.26,.51,.055),"ada693")
	doors.append({"z":z,"panel":door,"open":false})

func cast_case(i):
	if suspect:
		suspect.queue_free()
	suspect = preload("res://actor.gd").new()
	add_child(suspect)
	suspect.setup(["daniel_casual","sarah_smart","arjun_smart","marcus_formal","meera_casual"][i])
	reaction = 0
	if not intake:
		intake = preload("res://intake.gd").new(self)
	intake.start(self)
	cold = false
	vent.light_energy = .58
	for item in items.values():
		item.node.position = item.home
		item.node.rotation = Vector3.ZERO

func perform(move):
	reaction = .65
	cold = move==4
	vent.light_energy = 6 if cold else .58

func advance(delta,players):
	reaction = maxf(0,reaction-delta)
	intake.update(self,players,delta)
	for d in doors:
		d.panel.position.z = move_toward(d.panel.position.z,d.z+(1.47 if d.open else 0.0),delta*2.6)

func item_at(id,node,pos,move,height):
	items[id] = {"node":node,"home":pos,"move":move,"height":height}
	node.position = pos

func stations():
	box(self,Vector3(-2.56,1.12,5),Vector3(.52,.59,.42),"632923")
	box(self,Vector3(-2.56,1.12,5.22),Vector3(.42,.44,.05),"191b1a")
	word("COFFEE",Vector3(-2.56,1.36,5.26),.064)
	item_at("coffee",mug(self,Vector3.ZERO),Vector3(-2.56,.887,5.43),1,.056)
	box(self,Vector3(4.84,1.5,.55),Vector3(.18,.39,.53),"ddd7bf")
	word("AC   16°",Vector3(4.74,1.5,.55),.085,"223435").rotation.y = -PI/2
	for data in [["evidence",-4.4,2],["paperwork",-1,9],["deal",1,10]]:
		var folder = Node3D.new()
		add_child(folder)
		box(folder,Vector3.ZERO,Vector3(.42,.025,.45),"c7964e")
		box(folder,Vector3(0,.016,0),Vector3(.33,.01,.4),"e2d9bd")
		for j in 7:
			box(folder,Vector3(0,.022,j*.036-.12),Vector3(.25,.002,.005),"686760")
		item_at(data[0],folder,Vector3(data[1],.843,5.37 if data[1]<-2 else .2),data[2],.015)
	var radio = Node3D.new()
	add_child(radio)
	box(radio,Vector3.ZERO,Vector3(.25,.09,.32),"222729")
	for j in 8:
		box(radio,Vector3(0,.05,j*.02-.12),Vector3(.18,.01,.009),"737675")
	box(radio,Vector3(.07,.05,.1),Vector3(.03,.012,.03),"ff412a")
	item_at("recorder",radio,Vector3(.65,.875,-.24),5,.045)
	var duck = Node3D.new()
	add_child(duck)
	oval(duck,Vector3.ZERO,Vector3(.25,.17,.28),"f3ac18")
	oval(duck,Vector3(0,.12,.07),Vector3.ONE*.16,"ffbd14")
	oval(duck,Vector3(0,.1,.16),Vector3(.13,.05,.11),"f46818")
	for s in [-1,1]:
		oval(duck,Vector3(.055*s,.14,.12),Vector3.ONE*.025,"131313")
	item_at("duck",duck,Vector3(-3.11,.92,5.46),6,.085)

func mug(parent,pos):
	var cup = Node3D.new()
	parent.add_child(cup)
	cup.position = pos
	cup.scale = Vector3.ONE*.69
	for part in [[0,.16,"eee4cd"],[.083,.14,"42271a"]]:
		var mesh = CylinderMesh.new()
		mesh.height = .16 if part[0]==0 else .005
		mesh.top_radius = part[1]/2
		mesh.bottom_radius = mesh.top_radius
		shape(cup,mesh,Vector3(0,part[0],0),Vector3.ONE,part[2])
	box(cup,Vector3(.092,0,0),Vector3(.04,.075,.04),"eee4cd")
	return cup
