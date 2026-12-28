using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using MediaSFU.Godot;

namespace MediaSfuGodotSample
{
    /// <summary>
    /// Video call quickstart: create or join a room, see remote video tiles and yourself, toggle microphone and
    /// camera, leave. Everything goes through the <see cref="MediaSFU.Godot.MediaSfuRoom"/> node in Main.tscn.
    ///
    /// Scripted runs pass options after "--" (API keys are never read from the command line):
    ///   --mediasfu-base-url=URL --mediasfu-create | --mediasfu-join --mediasfu-room=ROOM --mediasfu-name=NAME
    ///   --mediasfu-leave-after=S --mediasfu-quit-after-leave --mediasfu-screenshot=FILE.png
    ///   --mediasfu-camera=off --mediasfu-mic=off --mediasfu-video-source=test-pattern --mediasfu-audio-source=test-tone
    ///   --mediasfu-mic-off-at=S --mediasfu-mic-on-at=S --mediasfu-stats-every=S --mediasfu-self-view=off|CAMERA
    ///   --mediasfu-swizzle=cpu --mediasfu-send-codec=VP8 --mediasfu-verbose
    ///   --mediasfu-mic-device=NAME --mediasfu-speaker-device=NAME --mediasfu-camera-device=NAME (bridges with device choice)
    /// </summary>
    public partial class Main : Control
    {
        private const string Tag = "[MediaSFU Sample]";

        private MediaSFU.Godot.MediaSfuRoom _room;
        private LineEdit _baseUrl;
        private LineEdit _roomName;
        private LineEdit _name;
        private Button _create;
        private Button _join;
        private Button _mic;
        private Button _camera;
        private Button _leave;
        private Label _status;
        private GridContainer _grid;
        private MediaSfuSelfView _selfView;
        private MediaSfuVideoRect _selfBridge;
        private Label _selfCaption;
        private readonly Dictionary<string, Tile> _tiles = new Dictionary<string, Tile>();

        // Scripted-run state.
        private string _autoStart;
        private double _leaveAfter = -1;
        private bool _quitAfterLeave;
        private string _screenshotPath = string.Empty;
        private bool _screenshotTaken;
        private double _micOffAt = -1;
        private double _micOnAt = -1;
        private double _statsEvery = -1;
        private double _nextStatsAt = -1;
        private string _selfViewCamera = string.Empty;
        private bool _selfViewOff;
        private double _now;
        private double _joinedAt = -1;
        private double _firstVideoAt = -1;

        private sealed class Tile
        {
            public Control Box;
            public MediaSfuVideoRect View;
            public Label Caption;
            public string Name;
            public double AddedAt;
        }

        public override void _Ready()
        {
            _room = GetNode<MediaSFU.Godot.MediaSfuRoom>("Room");
            BuildUi();
            ReadCommandLine();
            Connect();
            Log($"Godot {Engine.GetVersionInfo()["string"]}, .NET {System.Environment.Version}, renderer " +
                $"{RenderingServer.GetCurrentRenderingMethod()}, exported={OS.HasFeature("template")}.");
            UpdateButtons();
            if (_autoStart == "create")
            {
                _room.CreateRoom();
            }
            else if (_autoStart == "join")
            {
                _room.JoinRoom(_roomName.Text);
            }
        }

        private void Connect()
        {
            _room.StatusChanged += status => _status.Text = status;
            _room.Failed += (operation, message) =>
            {
                _status.Text = $"{operation}: {message}";
                Log($"ERROR {operation}: {message}");
                UpdateButtons();
            };
            _room.Joined += (roomName, displayName) =>
            {
                _joinedAt = _now;
                _roomName.Text = roomName;
                Log($"In room {roomName} as {displayName}. Native bridge: {MediaSfuGodotRuntime.NativeLibraryPath}. " +
                    $"Main thread: {MediaSfuGodotRuntime.IsMainThread}.");
                var devices = _room.GetDevicesJson();
                Log(string.IsNullOrEmpty(devices) ? "Devices: this bridge cannot list them (system defaults in use)." : "Devices: " + devices);
                if (_statsEvery > 0)
                {
                    _nextStatsAt = _now + _statsEvery;
                }

                UpdateButtons();
            };
            _room.Left += () =>
            {
                Log("Left the call; media engine released.");
                _joinedAt = -1;
                UpdateButtons();
                if (_quitAfterLeave)
                {
                    GetTree().CreateTimer(2.0).Timeout += () =>
                    {
                        Log("Quitting.");
                        GetTree().Quit();
                    };
                }
            };
            _room.MicrophoneChanged += on =>
            {
                Log(on ? "Microphone on." : "Microphone off.");
                UpdateButtons();
            };
            _room.CameraChanged += on =>
            {
                Log(on ? "Camera on." : "Camera off.");
                _selfCaption.Text = !on ? "You (camera off)"
                    : _room.VideoSource == MediaSFU.Godot.MediaSfuRoom.VideoSourceKind.TestPattern ? "You (sending a test pattern)"
                    : "You";
                // The bridge's own copy of the sent camera track wins; CameraServer is the fallback where there is none.
                if (!_selfViewOff && _room.LocalVideo == null && _room.VideoSource == MediaSFU.Godot.MediaSfuRoom.VideoSourceKind.Camera)
                {
                    _selfView.SetActive(on);
                }

                UpdateButtons();
            };
            _room.LocalVideoAdded += texture =>
            {
                if (_selfViewOff)
                {
                    return;
                }

                _selfView.SetActive(false);
                _selfView.Visible = false;
                _selfBridge.Texture = texture;
                _selfBridge.BgraSource = _room.Swizzle == MediaSfuSwizzle.Shader;
                _selfBridge.FlipH = _room.VideoSource == MediaSFU.Godot.MediaSfuRoom.VideoSourceKind.Camera; // mirror a real camera
                _selfBridge.Visible = true;
                Log("Self-view: the bridge's copy of the sent camera track.");
            };
            _room.LocalVideoRemoved += () =>
            {
                _selfBridge.Visible = false;
                _selfBridge.Texture = null;
                _selfView.Visible = true;
            };
            _room.RemoteVideoAdded += AddTile;
            _room.RemoteVideoStarted += (id, width, height) =>
            {
                if (_tiles.TryGetValue(id, out var tile))
                {
                    tile.Caption.Text = tile.Name;
                    Log($"Rendering {tile.Name} at {width}x{height} (swizzle {_room.Swizzle}).");
                }

                if (_firstVideoAt < 0)
                {
                    _firstVideoAt = _now;
                }
            };
            _room.RemoteVideoRenamed += (id, name) =>
            {
                if (_tiles.TryGetValue(id, out var tile))
                {
                    tile.Name = name;
                    tile.Caption.Text = name;
                }
            };
            _room.RemoteVideoRemoved += RemoveTile;
            _room.RemoteAudioAdded += (id, name) => Log($"Remote audio from {name} (producer {id}).");
            _room.ParticipantsChanged += names => Log("Participants: " + string.Join(", ", names));
            _selfView.FeedStarted += (camera, width, height) => Log($"Self-view: CameraFeed '{camera}' at {width}x{height}.");
            _selfView.FeedUnavailable += reason => Log("Self-view unavailable: " + reason);
        }

        public override void _Process(double delta)
        {
            _now += delta;
            if (_joinedAt < 0)
            {
                return;
            }

            var inCall = _now - _joinedAt;
            if (_micOffAt >= 0 && inCall >= _micOffAt)
            {
                _micOffAt = -1;
                _room.SetMicrophone(false);
            }

            if (_micOnAt >= 0 && inCall >= _micOnAt)
            {
                _micOnAt = -1;
                _room.SetMicrophone(true);
            }

            if (_nextStatsAt > 0 && _now >= _nextStatsAt)
            {
                _nextStatsAt = _now + _statsEvery;
                LogAudioStats("Audio stats");
            }

            // One screenshot 2 s after remote video first shows, or just before an automatic leave if none showed.
            if (!_screenshotTaken && !string.IsNullOrEmpty(_screenshotPath))
            {
                var leavingSoon = _leaveAfter > 0 && _leaveAfter - inCall < 2;
                if ((_firstVideoAt > 0 && _now - _firstVideoAt > 2) || leavingSoon)
                {
                    _screenshotTaken = true;
                    SaveScreenshot(_firstVideoAt > 0);
                }
            }

            if (_leaveAfter > 0 && inCall >= _leaveAfter)
            {
                _leaveAfter = -1;
                LeaveWithReport();
            }
        }

        private void LeaveWithReport()
        {
            LogAudioStats("Before leave");
            foreach (var video in _room.RemoteVideos)
            {
                Log($"Before leave, video {video.ProducerId}: {StatsSummary(_room.GetRemoteStatsJson(video.ProducerId))}");
                var name = _tiles.TryGetValue(video.ProducerId, out var tile) ? tile.Name : video.ProducerId;
                var seconds = Math.Max(1, _now - (tile?.AddedAt ?? _now));
                Log(string.Format(CultureInfo.InvariantCulture,
                    "Tile {0}: {1} frames shown at {2}x{3}, {4:0.0} fps; per frame {5:0.00} ms on the main thread (GPU upload), " +
                    "{6:0.00} ms on a worker (bridge copy + Image, swizzle {7:0.00}), {8} decoded frames skipped.",
                    name, video.FramesUploaded, video.Width, video.Height, video.FramesUploaded / seconds, video.MeanMainThreadMs,
                    video.MeanWorkerMs, video.MeanSwizzleMs, video.FramesSkipped));
            }

            if (_room.LocalVideo != null)
            {
                var local = _room.LocalVideo;
                Log(string.Format(CultureInfo.InvariantCulture,
                    "Self-view: {0} frames of the sent camera track shown at {1}x{2}; per frame {3:0.00} ms on the main thread, " +
                    "{4:0.00} ms on a worker.", local.FramesUploaded, local.Width, local.Height, local.MeanMainThreadMs, local.MeanWorkerMs));
            }

            if (_selfView.Active)
            {
                Log($"Self-view: {_selfView.FramesReceived} CameraFeed frames from '{_selfView.ActiveCameraName}'.");
            }

            _selfView.SetActive(false);
            _room.Leave();
        }

        private void LogAudioStats(string label)
        {
            foreach (var id in _room.RemoteAudioProducerIds)
            {
                Log($"{label}, audio {id}: {StatsSummary(_room.GetRemoteStatsJson(id))}");
            }
        }

        private void AddTile(string producerId, string participantName, Texture2D texture)
        {
            var box = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
            var stack = new VBoxContainer();
            var view = new MediaSfuVideoRect
            {
                Texture = texture,
                BgraSource = _room.Swizzle == MediaSfuSwizzle.Shader,
                SizeFlagsVertical = SizeFlags.ExpandFill,
            };
            var caption = new Label { Text = participantName + " (connecting video...)", HorizontalAlignment = HorizontalAlignment.Center };
            stack.AddChild(view);
            stack.AddChild(caption);
            box.AddChild(stack);
            _grid.AddChild(box);
            _tiles[producerId] = new Tile { Box = box, View = view, Caption = caption, Name = participantName, AddedAt = _now };
            LayoutGrid();
            Log($"Remote video from {participantName} (producer {producerId}).");
        }

        private void RemoveTile(string producerId)
        {
            if (_tiles.Remove(producerId, out var tile))
            {
                tile.Box.QueueFree();
                LayoutGrid();
            }
        }

        private void LayoutGrid() => _grid.Columns = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(_tiles.Count + 1)));

        private void UpdateButtons()
        {
            var inCall = _room.InCall;
            _create.Disabled = inCall;
            _join.Disabled = inCall;
            _baseUrl.Editable = !inCall;
            _name.Editable = !inCall;
            _mic.Disabled = !inCall;
            _camera.Disabled = !inCall;
            _leave.Disabled = !inCall;
            _mic.Text = _room.MicrophoneOn ? "Mute" : "Unmute";
            _camera.Text = _room.CameraOn ? "Camera off" : "Camera on";
        }

        private void BuildUi()
        {
            AddChild(new ColorRect { Color = new Color(0.05f, 0.07f, 0.09f), AnchorRight = 1, AnchorBottom = 1 });
            var root = new VBoxContainer { AnchorRight = 1, AnchorBottom = 1, OffsetLeft = 12, OffsetTop = 12, OffsetRight = -12, OffsetBottom = -12 };
            AddChild(root);

            var form = new HBoxContainer();
            root.AddChild(form);
            _baseUrl = new LineEdit { PlaceholderText = "Your backend URL", Text = "http://127.0.0.1:8080", CustomMinimumSize = new Vector2(260, 0) };
            _roomName = new LineEdit { PlaceholderText = "Room name", CustomMinimumSize = new Vector2(160, 0) };
            _name = new LineEdit { PlaceholderText = "Your name", Text = "player1", CustomMinimumSize = new Vector2(140, 0) };
            _create = new Button { Text = "Create room" };
            _join = new Button { Text = "Join" };
            form.AddChild(_baseUrl);
            form.AddChild(_roomName);
            form.AddChild(_name);
            form.AddChild(_create);
            form.AddChild(_join);
            _create.Pressed += () =>
            {
                ApplyForm();
                _room.CreateRoom();
            };
            _join.Pressed += () =>
            {
                ApplyForm();
                _room.JoinRoom(_roomName.Text);
            };

            _status = new Label { Text = "Not in a call." };
            root.AddChild(_status);

            _grid = new GridContainer { Columns = 1, SizeFlagsVertical = SizeFlags.ExpandFill };
            root.AddChild(_grid);
            var self = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
            var selfStack = new VBoxContainer();
            _selfView = new MediaSfuSelfView { SizeFlagsVertical = SizeFlags.ExpandFill };
            _selfCaption = new Label { Text = "You (camera off)", HorizontalAlignment = HorizontalAlignment.Center };
            _selfBridge = new MediaSfuVideoRect { SizeFlagsVertical = SizeFlags.ExpandFill, Visible = false };
            selfStack.AddChild(_selfView);
            selfStack.AddChild(_selfBridge);
            selfStack.AddChild(_selfCaption);
            self.AddChild(selfStack);
            _grid.AddChild(self);

            var controls = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
            root.AddChild(controls);
            _mic = new Button { Text = "Mute", CustomMinimumSize = new Vector2(120, 0) };
            _camera = new Button { Text = "Camera off", CustomMinimumSize = new Vector2(120, 0) };
            _leave = new Button { Text = "Leave", CustomMinimumSize = new Vector2(120, 0) };
            controls.AddChild(_mic);
            controls.AddChild(_camera);
            controls.AddChild(_leave);
            _mic.Pressed += () => _room.SetMicrophone(!_room.MicrophoneOn);
            _camera.Pressed += () => _room.SetCamera(!_room.CameraOn);
            _leave.Pressed += LeaveWithReport;
        }

        private void ApplyForm()
        {
            _room.BaseUrl = _baseUrl.Text.Trim();
            _room.DisplayName = string.IsNullOrWhiteSpace(_name.Text) ? "player1" : _name.Text.Trim();
            _selfView.CameraName = _selfViewCamera;
        }

        private void ReadCommandLine()
        {
            foreach (var argument in OS.GetCmdlineUserArgs())
            {
                if (TryRead(argument, "--mediasfu-base-url=", out var value)) _baseUrl.Text = value;
                else if (TryRead(argument, "--mediasfu-room=", out value)) _roomName.Text = value;
                else if (TryRead(argument, "--mediasfu-name=", out value)) _name.Text = value;
                else if (TryRead(argument, "--mediasfu-screenshot=", out value)) _screenshotPath = value;
                else if (TryRead(argument, "--mediasfu-leave-after=", out value)) _leaveAfter = Seconds(value);
                else if (TryRead(argument, "--mediasfu-mic-off-at=", out value)) _micOffAt = Seconds(value);
                else if (TryRead(argument, "--mediasfu-mic-on-at=", out value)) _micOnAt = Seconds(value);
                else if (TryRead(argument, "--mediasfu-stats-every=", out value)) _statsEvery = Seconds(value);
                else if (TryRead(argument, "--mediasfu-send-codec=", out value)) _room.PreferredSendVideoCodec = value;
                else if (TryRead(argument, "--mediasfu-self-view=", out value))
                {
                    _selfViewOff = value == "off";
                    _selfViewCamera = _selfViewOff ? string.Empty : value;
                }
                else if (TryRead(argument, "--mediasfu-mic-device=", out value)) _room.MicrophoneDevice = value;
                else if (TryRead(argument, "--mediasfu-speaker-device=", out value)) _room.SpeakerDevice = value;
                else if (TryRead(argument, "--mediasfu-camera-device=", out value)) _room.CameraDevice = value;
                else if (argument == "--mediasfu-camera=off") _room.StartWithCamera = false;
                else if (argument == "--mediasfu-mic=off") _room.StartWithMicrophone = false;
                else if (argument == "--mediasfu-video-source=test-pattern") _room.VideoSource = MediaSFU.Godot.MediaSfuRoom.VideoSourceKind.TestPattern;
                else if (argument == "--mediasfu-audio-source=test-tone") _room.AudioSource = MediaSFU.Godot.MediaSfuRoom.AudioSourceKind.TestTone;
                else if (argument == "--mediasfu-swizzle=cpu") _room.Swizzle = MediaSfuSwizzle.Cpu;
                else if (argument == "--mediasfu-verbose") _room.VerboseSdkLog = true;
                else if (argument == "--mediasfu-quit-after-leave") _quitAfterLeave = true;
                else if (argument == "--mediasfu-create") _autoStart = "create";
                else if (argument == "--mediasfu-join") _autoStart = "join";
            }

            ApplyForm();
        }

        private async void SaveScreenshot(bool withVideo)
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            var error = GetViewport().GetTexture().GetImage().SavePng(_screenshotPath);
            Log(error != Error.Ok ? $"Screenshot failed: {error}"
                : withVideo ? $"Saved a screenshot with remote video to {_screenshotPath}."
                : $"Saved a screenshot with no remote video showing to {_screenshotPath}.");
        }

        /// <summary>The receive counters from a WebRTC stats report (a JSON array of stats objects).</summary>
        private static string StatsSummary(string statsJson)
        {
            if (string.IsNullOrEmpty(statsJson))
            {
                return "no stats";
            }

            try
            {
                var parts = new List<string>();
                foreach (var entry in Newtonsoft.Json.Linq.JArray.Parse(statsJson))
                {
                    if ((string)entry["type"] != "inbound-rtp")
                    {
                        continue;
                    }

                    var fields = new[]
                        {
                            "kind", "packetsReceived", "packetsLost", "audioLevel", "totalAudioEnergy", "totalSamplesReceived",
                            "concealedSamples", "framesPerSecond", "framesReceived", "framesDecoded", "framesDropped",
                            "frameWidth", "frameHeight", "decoderImplementation",
                        }
                        .Where(key => entry[key] != null)
                        .Select(key => key + "=" + entry[key]);
                    parts.Add("{" + string.Join(" ", fields) + "}");
                }

                return parts.Count == 0 ? "no inbound-rtp entry" : string.Join(" ", parts);
            }
            catch (Exception)
            {
                return statsJson.Length <= 300 ? statsJson : statsJson.Substring(0, 300) + "...";
            }
        }

        private static double Seconds(string value) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : -1;

        private static bool TryRead(string argument, string prefix, out string value)
        {
            value = argument.StartsWith(prefix, StringComparison.Ordinal) ? argument.Substring(prefix.Length) : null;
            return value != null;
        }

        private static void Log(string message) => GD.Print($"{Tag} {message}");
    }
}
