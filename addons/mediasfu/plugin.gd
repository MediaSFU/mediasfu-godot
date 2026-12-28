@tool
extends EditorPlugin

# The add-on's nodes (MediaSfuRoom, MediaSfuVideoRect, MediaSfuSelfView) are C# [GlobalClass] types, so they show in
# the Create Node dialog once the project's C# is built. Enabling the plugin adds the add-on's line to the game's .csproj.

const TARGETS := "addons/mediasfu/MediaSfu.Godot.targets"
const NO_SOLUTION := "MediaSFU: this project has no C# solution yet. Create it with Project > Tools > C# > Create C# Solution, then turn the MediaSFU plugin off and on."


func _enable_plugin() -> void:
	var project := _csproj_path()
	if project.is_empty():
		return # _enter_tree has said so
	var text := FileAccess.get_file_as_string(project)
	if text.contains("MediaSfu.Godot.targets"):
		return
	var end := text.rfind("</Project>")
	if end < 0:
		push_warning("MediaSFU: add <Import Project=\"%s\" /> to %s." % [TARGETS, project.get_file()])
		return
	var line_end := "\r\n" if text.contains("\r\n") else "\n"
	var file := FileAccess.open(project, FileAccess.WRITE)
	if file == null:
		push_warning("MediaSFU: could not write %s. Add <Import Project=\"%s\" /> to it." % [project.get_file(), TARGETS])
		return
	file.store_string(text.substr(0, end) + "  <Import Project=\"%s\" />%s" % [TARGETS, line_end] + text.substr(end))
	file.close()
	print("MediaSFU: added the add-on to %s. Press Build (the hammer, top right) once." % project.get_file())


func _enter_tree() -> void:
	var project := _csproj_path()
	if project.is_empty():
		push_warning(NO_SOLUTION)
	if OS.get_name() == "Windows" and not FileAccess.file_exists("res://addons/mediasfu/bin/windows-x86_64/MediaSFUNativeBridge.dll"):
		push_warning("MediaSFU: the Windows native bridge is missing from addons/mediasfu/bin/windows-x86_64/. Copy the whole addons/mediasfu folder again.")


# The game's C# project file sits next to project.godot.
func _csproj_path() -> String:
	var assembly := str(ProjectSettings.get_setting("dotnet/project/assembly_name", ""))
	if not assembly.is_empty() and FileAccess.file_exists("res://%s.csproj" % assembly):
		return "res://%s.csproj" % assembly
	for file_name in DirAccess.get_files_at("res://"):
		if file_name.get_extension() == "csproj":
			return "res://" + file_name
	return ""
