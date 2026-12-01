extends Node
## Normal title button, movement input, capture key and vendor interaction.

var rider: Node3D
var market: Node3D
var hud: CanvasLayer

func _ready() -> void:
	run.call_deferred()

func run() -> void:
	var tree := get_tree()
	var menu := tree.current_scene
	var launch := menu.get_node("%PlayMarket") as Button
	menu.get_node("%Portuguese").pressed.emit()
	if launch.text != tr("market.menu") or not launch.text.begins_with("Jogo"):
		return fail("Portuguese launch action")
	menu.get_node("%English").pressed.emit()
	if launch.text != "Quick Play: Market Job":
		return fail("English launch action")
	await capture("menu")
	launch.pressed.emit()
	await tree.scene_changed
	var city := tree.current_scene
	rider = city.get_node("PlayerAndTraffic/PlayerRig")
	market = city.get_node("MarketJobWorld")
	hud = city.get_node("MarketJobHud")
	if label_text("Clock") != "5:00":
		return fail("timed briefing")
	(hud.find_child("Calm", true, false) as Button).pressed.emit()
	if label_text("Clock") != "NO TIME LIMIT":
		return fail("Calm City briefing")
	(hud.find_child("Calm", true, false) as Button).pressed.emit()
	await capture("briefing")
	await key(KEY_E)
	var camera := city.get_node("CityCamera") as Camera3D
	await key(KEY_V)
	if not is_equal_approx(camera.fov, 62.0):
		return fail("survey camera toggle")
	await key(KEY_V)
	await key(KEY_C)
	if not label_text("Hint").begins_with("First shot saved"):
		return fail("first angle: " + label_text("Hint"))
	await key(KEY_C)
	if not label_text("Hint").begins_with("The shots look down nearly the same line"):
		return fail("same angle should produce recapture guidance")
	await capture("recapture")
	if not await walk_to(waypoint()) or not await face(facade()):
		return fail("walk to awning angle two")
	await key(KEY_C)
	if not label_text("Hint").begins_with("The delivery truck is blocking"):
		return fail("the truck must physically occlude angle two: " + label_text("Hint"))
	await capture("truck")
	var truck := market.get_node("DeliveryTruck") as Node3D
	for i in range(1200):
		if not truck.visible: break
		await tree.physics_frame
	await key(KEY_C)
	if label_text("Progress") != "Façades surveyed: 1/3":
		return fail("retry after truck leaves: " + label_text("Hint"))

	for wall in range(2):
		if wall == 1:
			var bend := rider.position
			bend.z = truck.position.z - 10
			if not await walk_to(bend) or not await walk_to(Vector3(waypoint().x, 0, bend.z)):
				return fail("walk around the north side of the hall to the storage wall")
		for angle in range(2):
			if not await walk_to(waypoint()) or not await face(facade()):
				return fail("walk to marked station")
			await key(KEY_C)
			if angle == 0 and not label_text("Hint").begins_with("First shot saved"):
				return fail("side wall first angle: " + label_text("Hint"))
		if label_text("Progress") != "Façades surveyed: %d/3" % (wall + 2):
			return fail("side wall angle two: " + label_text("Hint"))

	await key(KEY_E)
	if label_text("Objective") == "Survey delivered":
		return fail("remote interaction must not settle the job")
	var corner := Vector3(rider.position.x, 0, waypoint().z)
	if not await walk_to(corner) or not await walk_to(waypoint()):
		return fail("walk back to vendor")
	await key(KEY_E)
	if not label_text("Hint").contains("+100 Coords"):
		return fail("vendor payout: " + label_text("Hint"))
	await key(KEY_E)
	if not label_text("Hint").contains("+100 Coords"):
		return fail("repeated delivery changed result")
	await capture("paid")
	await key(KEY_R)
	if label_text("Progress") != "Façades surveyed: 0/3" or label_text("Clock") != "5:00":
		return fail("restart must clear the attempt")

	# Start between the two default awning bearings. Following either usual mark
	# would leave too little parallax, so the HUD must send us to the west station.
	var vendor := rider.position
	await key(KEY_E)
	if not await walk_to(vendor + Vector3(4.414, 0, -4.696)) or not await face(facade()):
		return fail("walk to off-marker first angle")
	await key(KEY_C)
	if not label_text("Hint").begins_with("First shot saved"):
		return fail("off-marker first shot: " + label_text("Hint"))
	var recovery := waypoint()
	if recovery.x >= vendor.x - 5:
		return fail("off-marker shot must suggest the alternate west station")
	await key(KEY_C)
	if not label_text("Hint").begins_with("The shots look down nearly the same line") or waypoint() != recovery:
		return fail("duplicate shot must preserve the good recovery station")
	if not await walk_to(recovery) or not await face(facade()):
		return fail("walk to actual off-marker recovery waypoint")
	await key(KEY_C)
	if label_text("Progress") != "Façades surveyed: 1/3":
		return fail("off-marker recapture failed: " + label_text("Hint"))
	await key(KEY_ESCAPE)
	if tree.current_scene == null or not tree.current_scene.has_node("%PlayMarket"):
		return fail("return to menu")
	if DirAccess.dir_exists_absolute("user://career-main") or DirAccess.dir_exists_absolute("user://sandbox-session"):
		return fail("market quick play wrote persistent game state")
	print("GSA_MARKET_JOB_SMOKE_OK")
	tree.quit()

func capture(name: String) -> void:
	var dir := OS.get_environment("GSA_MARKET_CAPTURE_DIR")
	if dir.is_empty() or DisplayServer.get_name() == "headless": return
	await RenderingServer.frame_post_draw
	var image := get_viewport().get_texture().get_image()
	if image.save_png(dir.path_join(name + ".png")) != OK:
		push_warning("Unable to save market screenshot " + name)

func label_text(id: String) -> String:
	return (hud.find_child(id, true, false) as Label).text

func waypoint() -> Vector3:
	return (market.get_node("PhotoWaypoint") as Node3D).position

func facade() -> Vector3:
	return (market.get_node("FacadeLabel") as Node3D).position

func release_controls() -> void:
	for action in ["gsa_accelerate", "gsa_brake", "gsa_steer_left", "gsa_steer_right"]:
		Input.action_release(action)

func walk_to(goal: Vector3) -> bool:
	for i in range(3400):
		var offset := goal - rider.position
		offset.y = 0
		if offset.length() < .45: break
		var error := heading_error(offset)
		release_controls()
		if absf(error) > .025:
			Input.action_press("gsa_steer_left" if error > 0 else "gsa_steer_right")
		if absf(error) < .23:
			Input.action_press("gsa_accelerate")
		await get_tree().physics_frame
	release_controls()
	return Vector2(goal.x - rider.position.x, goal.z - rider.position.z).length() < .60

func face(goal: Vector3) -> bool:
	for i in range(400):
		var error := heading_error(goal - rider.position)
		release_controls()
		if absf(error) < .055: return true
		Input.action_press("gsa_steer_left" if error > 0 else "gsa_steer_right")
		await get_tree().physics_frame
	release_controls()
	return false

func heading_error(offset: Vector3) -> float:
	return angle_difference(rider.rotation.y + PI / 2, atan2(-offset.z, offset.x))

func key(code: Key) -> void:
	var event := InputEventKey.new()
	event.physical_keycode = code
	event.keycode = code
	event.pressed = true
	Input.parse_input_event(event)
	await get_tree().process_frame
	event = event.duplicate()
	event.pressed = false
	Input.parse_input_event(event)
	for i in range(3):
		await get_tree().physics_frame

func fail(reason: String) -> void:
	release_controls()
	push_error("Market Job: " + reason)
	get_tree().quit(1)
