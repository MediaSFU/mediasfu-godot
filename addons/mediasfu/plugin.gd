@tool
extends EditorPlugin

# The add-on's nodes (MediaSfuRoom, MediaSfuVideoRect, MediaSfuSelfView) are C# [GlobalClass] types, so they show in
# the Create Node dialog once the project's C# is built. This plugin only checks the setup the C# side needs.

func _enter_tree() -> void:
	if not ProjectSettings.has_setting("dotnet/project/assembly_name"):
		push_warning("MediaSFU: this add-on needs a Godot .NET (C#) project.")
	if not FileAccess.file_exists("res://addons/mediasfu/bin/windows-x86_64/MediaSFUNativeBridge.dll") and OS.get_name() == "Windows":
		push_warning("MediaSFU: the Windows native bridge is missing from addons/mediasfu/bin/windows-x86_64/.")


func _exit_tree() -> void:
	pass
