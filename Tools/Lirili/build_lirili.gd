extends SceneTree
## Gera o Lirili Larila do jogo a partir do modelo de impressão 3D (MakerWorld 1373543, CC0):
## simplifica (~5 mil triângulos), alinha para olhar para +Z, pinta (cabeça e tromba cinzentas,
## corpo de cato verde, sandálias castanhas), cria o esqueleto e os pesos e grava:
##   res://Assets/Animals/Lirili/lirili_mesh.res e lirili.tscn
## Uso: build_lirili.cmd (converte o .3mf e corre este script).
## Argumentos: <malha.bin (do Mesh3mf.cs)> <pasta de saída res://...>

const TARGET_TRIS := 5500

var BONES := ["Root", "Hips", "LegB", "FootB", "LegF", "FootF", "Spine", "Head", "Trunk1", "Trunk2"]
var PARENT := {"Root": "", "Hips": "Root", "LegB": "Hips", "FootB": "LegB", "LegF": "Hips", "FootF": "LegF",
	"Spine": "Hips", "Head": "Spine", "Trunk1": "Head", "Trunk2": "Trunk1"}

func load_bin(path):
	var f = FileAccess.open(path, FileAccess.READ)
	var nv = f.get_32()
	var v = PackedVector3Array(); v.resize(nv)
	for i in nv:
		var x = f.get_float(); var y = f.get_float(); var z = f.get_float()
		v[i] = Vector3(x, z, -y) * 0.01  # mm do 3MF (Z para cima) -> Godot (Y para cima), 1 mm = 1 cm
	var nt = f.get_32()
	var idx = PackedInt32Array(); idx.resize(nt * 3)
	for i in nt * 3: idx[i] = f.get_32()
	for i in range(0, idx.size(), 3):  # 3MF anti-horário -> Godot horário
		var t = idx[i + 1]; idx[i + 1] = idx[i + 2]; idx[i + 2] = t
	return [v, idx]

func simplify(v, idx):
	var arr = []; arr.resize(Mesh.ARRAY_MAX)
	arr[Mesh.ARRAY_VERTEX] = v; arr[Mesh.ARRAY_INDEX] = idx
	var tmp = ArrayMesh.new(); tmp.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arr)
	var st = SurfaceTool.new(); st.create_from(tmp, 0); st.generate_normals()
	var full = st.commit_to_arrays()
	var im = ImporterMesh.new(); im.add_surface(Mesh.PRIMITIVE_TRIANGLES, full)
	im.generate_lods(25, 60, [])
	var best = null
	for l in im.get_surface_lod_count(0):
		var li = im.get_surface_lod_indices(0, l)
		if best == null or abs(li.size() / 3 - TARGET_TRIS) < abs(best.size() / 3 - TARGET_TRIS): best = li
	var remap = {}
	var nv = PackedVector3Array(); var ni = PackedInt32Array()
	for i in best:
		if not remap.has(i): remap[i] = nv.size(); nv.append(full[Mesh.ARRAY_VERTEX][i])
		ni.append(remap[i])
	return [nv, ni]

func in_band(p, y0, y1): return p.y >= y0 and p.y < y1

func mean(list):
	var s = Vector3.ZERO
	for p in list: s += p
	return s / max(1, list.size())

func _init():
	await process_frame
	var a = OS.get_cmdline_user_args()
	var src = load_bin(a[0])
	var s = simplify(src[0], src[1])
	var v: PackedVector3Array = s[0]; var idx: PackedInt32Array = s[1]

	# 1) Alinhar: a direção da sandália de trás para a da frente (eixo principal do que está no chão) vira +Z.
	var lo = Vector3(1e9, 1e9, 1e9)
	for p in v: lo = lo.min(p)
	var floor_pts = []
	for p in v: if p.y - lo.y < 0.25: floor_pts.append(Vector2(p.x, p.z))
	var c2 = Vector2.ZERO
	for q in floor_pts: c2 += q
	c2 /= floor_pts.size()
	var sxx = 0.0; var szz = 0.0; var sxz = 0.0
	for q in floor_pts:
		var d = q - c2; sxx += d.x * d.x; szz += d.y * d.y; sxz += d.x * d.y
	var ang = 0.5 * atan2(2 * sxz, sxx - szz)  # eixo principal (no plano x,z)
	var axis = Vector2(cos(ang), sin(ang))
	# Sentido: para onde aponta a tromba (vértices altos mais afastados do centro do chão).
	var head_pts = []
	for p in v: if p.y - lo.y > 0.55: head_pts.append(Vector2(p.x, p.z))
	var far = head_pts[0]
	for q in head_pts: if (q - c2).dot(axis) > (far - c2).dot(axis): far = q
	var near = head_pts[0]
	for q in head_pts: if (q - c2).dot(axis) < (near - c2).dot(axis): near = q
	# A tromba sai à frente: o lado com o ponto alto mais afastado do centro de massa da parte alta.
	var hc = Vector2.ZERO
	for q in head_pts: hc += q
	hc /= head_pts.size()
	if (far - hc).length() < (near - hc).length(): axis = -axis
	var yaw = atan2(axis.x, axis.y)  # roda para que axis fique em +Z
	var rot = Basis(Vector3.UP, -yaw)
	for i in v.size(): v[i] = rot * (v[i] - Vector3(c2.x, lo.y, c2.y))

	# 2) Pernas: separar as duas pelo vão entre elas (de y 0,30 a 0,50).
	var band = []
	for p in v: if in_band(p, 0.30, 0.50): band.append(p.z)
	band.sort()
	var gap_at = 0.0; var gap = 0.0
	for i in range(1, band.size()):
		if band[i] - band[i - 1] > gap: gap = band[i] - band[i - 1]; gap_at = (band[i] + band[i - 1]) / 2
	var crotch = 0.5
	for y in [0.55, 0.6, 0.65]:
		var zs = []
		for p in v: if in_band(p, y - 0.05, y) and abs(p.z - gap_at) < 0.05: zs.append(p.z)
		if zs.size() < 3: crotch = y
	var hi = Vector3(-1e9, -1e9, -1e9); lo = -hi
	for p in v: hi = hi.max(p); lo = lo.min(p)
	print("ALINHADO yaw=", rad_to_deg(yaw), " tamanho=", hi - lo, " vão entre pernas z=", gap_at, " (", gap, ") virilha y=", crotch)

	# 3) Centro: a meio das pernas (para o círculo de colisão ficar no corpo).
	var legB = []; var legF = []
	for p in v: if in_band(p, 0.18, crotch - 0.05): (legB if p.z < gap_at else legF).append(p)
	var hip = Vector3(0, crotch, gap_at)
	var aB = mean(legB.filter(func(p): return p.y < 0.28)); aB.y = 0.17
	var aF = mean(legF.filter(func(p): return p.y < 0.28)); aF.y = 0.17
	# Cabeça e tromba: a tromba é a parte alta à frente da cara.
	var top = []
	for p in v: if p.y > 0.95: top.append(p.z)
	top.sort()
	var face_z = top[int(top.size() * 0.92)]
	var trunk = []
	for p in v: if p.y > 0.5 and p.y < 1.1 and p.z > face_z - 0.02: trunk.append(p)
	var t1 = mean(trunk.filter(func(p): return p.y > 0.9)); if trunk.is_empty(): t1 = Vector3(0, 1.0, face_z)
	var t2 = mean(trunk.filter(func(p): return p.y <= 0.9 and p.y > 0.7)); if t2 == Vector3.ZERO: t2 = t1 + Vector3(0, -0.15, 0.05)
	var neck_pts = []
	for p in v: if in_band(p, 0.9, 1.0): neck_pts.append(p)
	var neck = mean(neck_pts)
	var pos := {
		"Root": Vector3(0, 0, hip.z), "Hips": hip, "LegB": Vector3(0, crotch, gap_at - 0.06), "FootB": aB,
		"LegF": Vector3(0, crotch, gap_at + 0.06), "FootF": aF, "Spine": Vector3(0, crotch + 0.15, neck.z * 0.5 + hip.z * 0.5),
		"Head": Vector3(0, 0.98, neck.z), "Trunk1": Vector3(t1.x, t1.y, face_z), "Trunk2": t2,
	}
	# Origem do modelo no ponto da anca, ao nível do chão.
	var o = Vector3(0, 0, hip.z)
	for i in v.size(): v[i] -= o
	for k in pos: pos[k] -= o
	gap_at -= o.z; face_z -= o.z
	print("OSSOS ", pos)

	# 4) Pesos e cores.
	var bones = PackedInt32Array(); bones.resize(v.size() * 4)
	var weights = PackedFloat32Array(); weights.resize(v.size() * 4)
	var cols = PackedColorArray(); cols.resize(v.size())
	var grey = Color(0.5, 0.5, 0.53); var green = Color(0.3, 0.56, 0.2); var leather = Color(0.5, 0.3, 0.14); var sole = Color(0.24, 0.15, 0.09)
	var b = {}
	for i in BONES.size(): b[BONES[i]] = i
	for i in v.size():
		var p = v[i]
		var w = {}
		var is_trunk = p.y > 0.5 and p.y < 1.1 and p.z > face_z - 0.02
		var leg = "LegB" if p.z < gap_at else "LegF"
		var foot = "FootB" if leg == "LegB" else "FootF"
		if is_trunk:
			var k = clamp((pos["Trunk1"].y - p.y) / max(0.05, pos["Trunk1"].y - pos["Trunk2"].y), 0.0, 1.0)
			w["Trunk1"] = 1.0 - k; w["Trunk2"] = k
		elif p.y < 0.13:
			w[foot] = 1.0
		elif p.y < 0.2:
			var k = (p.y - 0.13) / 0.07; w[foot] = 1.0 - k; w[leg] = k
		elif p.y < crotch - 0.08:
			w[leg] = 1.0
		elif p.y < crotch + 0.06:
			var k = (p.y - (crotch - 0.08)) / 0.14; w[leg] = 1.0 - k; w["Hips"] = k
		elif p.y < 0.8:
			var k = (p.y - (crotch + 0.06)) / (0.8 - crotch - 0.06); w["Hips"] = 1.0 - k; w["Spine"] = k
		elif p.y < 0.95:
			var k = (p.y - 0.8) / 0.15; w["Spine"] = 1.0 - k; w["Head"] = k
		else:
			w["Head"] = 1.0
		var n = 0
		for name in w:
			if w[name] <= 0.001 or n >= 4: continue
			bones[i * 4 + n] = b[name]; weights[i * 4 + n] = w[name]; n += 1
		var col: Color
		if p.y < 0.035: col = sole
		elif p.y < 0.16: col = leather
		elif is_trunk or p.y > 0.97: col = grey  # cabeça e tromba de elefante
		else:  # corpo e pernas de cato
			# Cato: gomos verticais (claro/escuro à volta do corpo) e um pouco de variação.
			var around = atan2(p.x, p.z - pos["Spine"].z)
			var rib = 0.5 + 0.5 * sin(around * 9.0)
			col = green.lerp(Color(0.17, 0.38, 0.11), rib * 0.7)
		# Pequena variação para não ficar "de plástico".
		var hsh = fposmod(sin(p.x * 91.7 + p.y * 37.3 + p.z * 53.1) * 43758.5, 1.0)
		cols[i] = col.lightened(hsh * 0.06)

	var arr = []; arr.resize(Mesh.ARRAY_MAX)
	arr[Mesh.ARRAY_VERTEX] = v; arr[Mesh.ARRAY_INDEX] = idx; arr[Mesh.ARRAY_COLOR] = cols
	arr[Mesh.ARRAY_BONES] = bones; arr[Mesh.ARRAY_WEIGHTS] = weights
	var am = ArrayMesh.new(); am.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arr)
	var st = SurfaceTool.new(); st.create_from(am, 0); st.generate_normals()
	var mat = StandardMaterial3D.new()
	mat.vertex_color_use_as_albedo = true; mat.vertex_color_is_srgb = true; mat.roughness = 0.85
	st.set_material(mat)
	var mesh = st.commit()
	mesh.resource_name = "LiriliLarila"
	print("MALHA vértices=", v.size(), " triângulos=", idx.size() / 3)

	# 5) Cena: Raiz -> Skeleton3D (ossos) -> MeshInstance3D (com skin) + AnimationPlayer (animações por código).
	var root_node = Node3D.new(); root_node.name = "LiriliLarila"
	var sk = Skeleton3D.new(); sk.name = "Skeleton3D"; root_node.add_child(sk); sk.owner = root_node
	for name in BONES:
		sk.add_bone(name)
		var bi = sk.find_bone(name)
		var par = PARENT[name]
		var local = pos[name] - (pos[par] if par != "" else Vector3.ZERO)
		if par != "": sk.set_bone_parent(bi, sk.find_bone(par))
		sk.set_bone_rest(bi, Transform3D(Basis.IDENTITY, local))
		sk.set_bone_pose(bi, Transform3D(Basis.IDENTITY, local))
	var skin = Skin.new()
	for name in BONES:
		skin.add_named_bind(name, Transform3D(Basis.IDENTITY, -pos[name]))
	var mi = MeshInstance3D.new(); mi.name = "Corpo"; mi.mesh = mesh; mi.skin = skin
	sk.add_child(mi); mi.owner = root_node; mi.skeleton = NodePath("..")
	var ap = AnimationPlayer.new(); ap.name = "AnimationPlayer"; root_node.add_child(ap); ap.owner = root_node
	var out = a[1]
	DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(out))
	ResourceSaver.save(mesh, out + "/lirili_mesh.res")
	mi.mesh = load(out + "/lirili_mesh.res")
	var ps = PackedScene.new(); ps.pack(root_node)
	var err = ResourceSaver.save(ps, out + "/lirili.tscn")
	print("GRAVADO ", out, " erro=", err, " altura=", hi.y - lo.y)
	quit()
