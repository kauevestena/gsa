extends SceneTree

func _initialize() -> void:
	drive.call_deferred()

func drive() -> void:
	change_scene_to_file("res://Bootstrap.tscn")
	await scene_changed
	(current_scene.get_node("%PlaySandbox") as Button).pressed.emit()
	await scene_changed
	var car := current_scene.get_node("PlayerAndTraffic/PlayerRig") as Node3D
	await physics_frame
	await physics_frame
	var start := car.position
	Input.action_press("gsa_accelerate")
	for tick in range(6800):
		await physics_frame
		var lane_z := 4.4 if car.position.x > 1 else 8.5
		var heading := car.rotation.y + PI / 2
		var error := angle_difference(heading, atan2(car.position.z - lane_z, -14.0))
		Input.action_release("gsa_steer_left")
		Input.action_release("gsa_steer_right")
		if absf(error) > .013:
			Input.action_press("gsa_steer_left" if error > 0 else "gsa_steer_right")
		if start.x - car.position.x >= 1650:
			print("GSA_WEST_DRIVE_OK distance_m=1650")
			quit()
			return
	push_error("Western drive stopped at %s" % car.position)
	quit(1)
