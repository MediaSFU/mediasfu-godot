using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MediaSFU.Unity;
using SdkRoom = MediaSFU.Unity.MediaSfuRoom;

namespace MediaSFU.Godot
{
    /// <summary>
    /// A MediaSFU call as a Godot node: create or join a room, publish microphone and camera, receive remote video as
    /// textures, leave. Everything it emits arrives on the main thread. Add it to a scene, connect its signals, call
    /// <see cref="CreateRoom"/> or <see cref="JoinRoom"/> (GDScript or C#), or await the *Async methods from C#.
    ///
    /// <para>Credentials: games should not carry an API key. Point <see cref="BaseUrl"/> at your own backend, which
    /// creates and joins rooms with the key server-side (see the README). <see cref="ApiUserName"/> and
    /// <see cref="ApiKey"/> are for local testing against MediaSFU Cloud directly.</para>
    /// </summary>
    [GlobalClass]
    public partial class MediaSfuRoom : Node
    {
        public enum VideoSourceKind
        {
            /// <summary>The default camera (the bridge opens capture device 0).</summary>
            Camera,

            /// <summary>A generated moving pattern, for tests and machines without a working camera.</summary>
            TestPattern,
        }

        public enum AudioSourceKind
        {
            /// <summary>The default microphone; remote audio plays on the default speakers.</summary>
            Microphone,

            /// <summary>Generated test audio that you will not hear. This also replaces the speaker output with a silent sink.</summary>
            TestTone,
        }

        [Signal] public delegate void StatusChangedEventHandler(string status);
        [Signal] public delegate void JoinedEventHandler(string roomName, string displayName);
        [Signal] public delegate void LeftEventHandler();
        [Signal] public delegate void FailedEventHandler(string operation, string message);
        [Signal] public delegate void ParticipantsChangedEventHandler(string[] displayNames);
        [Signal] public delegate void RemoteVideoAddedEventHandler(string producerId, string participantName, Texture2D texture);
        [Signal] public delegate void RemoteVideoStartedEventHandler(string producerId, int width, int height);
        [Signal] public delegate void RemoteVideoRenamedEventHandler(string producerId, string participantName);
        [Signal] public delegate void RemoteVideoRemovedEventHandler(string producerId);
        [Signal] public delegate void RemoteAudioAddedEventHandler(string producerId, string participantName);
        [Signal] public delegate void RemoteAudioRemovedEventHandler(string producerId);
        [Signal] public delegate void MicrophoneChangedEventHandler(bool on);
        [Signal] public delegate void CameraChangedEventHandler(bool on);

        /// <summary>The engine's own camera picture is available as a texture (bridges with local frames, Windows).</summary>
        [Signal] public delegate void LocalVideoAddedEventHandler(Texture2D texture);
        [Signal] public delegate void LocalVideoRemovedEventHandler();

        /// <summary>Your backend's base URL (it serves POST /v1/rooms). Empty: MediaSFU Cloud directly.</summary>
        [Export] public string BaseUrl { get; set; } = string.Empty;

        /// <summary>For local testing against MediaSFU Cloud only. Never ship an API key in a game.</summary>
        [Export] public string ApiUserName { get; set; } = string.Empty;

        /// <summary>For local testing against MediaSFU Cloud only. Never ship an API key in a game.</summary>
        [Export(PropertyHint.Password)] public string ApiKey { get; set; } = string.Empty;

        [Export] public string DisplayName { get; set; } = "player";

        [Export] public bool StartWithMicrophone { get; set; } = true;

        [Export] public bool StartWithCamera { get; set; } = true;

        [Export] public VideoSourceKind VideoSource { get; set; } = VideoSourceKind.Camera;

        [Export] public AudioSourceKind AudioSource { get; set; } = AudioSourceKind.Microphone;

        /// <summary>Optional, for example "VP8", which is also the default. H264 from Godot is untested.</summary>
        [Export] public string PreferredSendVideoCodec { get; set; } = string.Empty;

        [Export] public MediaSfuSwizzle Swizzle { get; set; } = MediaSfuSwizzle.Shader;

        /// <summary>Log the SDK's full traces (signalling packets included) to the Godot log.</summary>
        [Export] public bool VerboseSdkLog { get; set; }

        /// <summary>
        /// Microphone to use: an id from <see cref="GetDevicesJson"/>, a name or part of one, "default" (Windows' default
        /// microphone) or empty for the bridge's starting choice (Windows' default communications microphone). Needs a
        /// bridge with device selection; ignored with <see cref="AudioSourceKind.TestTone"/>.
        /// </summary>
        [Export] public string MicrophoneDevice { get; set; } = string.Empty;

        /// <summary>Speaker to use, chosen like <see cref="MicrophoneDevice"/>.</summary>
        [Export] public string SpeakerDevice { get; set; } = string.Empty;

        /// <summary>Camera to use: an id, a name or part of one; empty for the first camera. Ignored with the test pattern.</summary>
        [Export] public string CameraDevice { get; set; } = string.Empty;

        /// <summary>Minutes for rooms this node creates.</summary>
        [Export] public int CreateDurationMinutes { get; set; } = 30;

        /// <summary>People for rooms this node creates, up to 5. For more, let your backend create the room with its own
        /// capacity and supportSIP: false, as sample/backend/server.mjs does.</summary>
        [Export] public int CreateCapacity { get; set; } = 5;

        private readonly Dictionary<string, RemoteVideo> _videos = new Dictionary<string, RemoteVideo>();
        private readonly Dictionary<string, string> _audio = new Dictionary<string, string>();
        private MediaSfuClient _client;
        private MediaSfuNativePluginWebRtcEngine _engine;
        private IMediaSfuWebRtcDevice _device;
        private bool _busy;
        private MediaSfuRemoteVideoTexture _localVideo;
        private bool _localVideoStarted;

        private sealed class RemoteVideo
        {
            public MediaSfuRemoteVideoTexture Video;
            public string ParticipantId;
            public string Name;
            public bool Started;
            public bool Unreadable;
        }

        /// <summary>True between a successful join and leave.</summary>
        public bool InCall { get; private set; }

        public string RoomName { get; private set; } = string.Empty;

        public bool MicrophoneOn { get; private set; }

        public bool CameraOn { get; private set; }

        /// <summary>The SDK client, for everything this node does not wrap (chat, recording, polls...). Null outside a call.</summary>
        public MediaSfuClient Client => _client;

        /// <summary>The native media engine. Null outside a call.</summary>
        public MediaSfuNativePluginWebRtcEngine MediaEngine => _engine;

        public IReadOnlyCollection<MediaSfuRemoteVideoTexture> RemoteVideos => _videos.Values.Select(v => v.Video).ToList();

        public IReadOnlyCollection<string> RemoteAudioProducerIds => _audio.Keys.ToList();

        /// <summary>The camera picture this player sends, while the camera is on and the bridge hands it out. Else null.</summary>
        public MediaSfuRemoteVideoTexture LocalVideo => _localVideo;

        /// <summary>The bridge can list and choose devices. Known once a call has started the media engine.</summary>
        public bool SupportsDeviceSelection =>
#if MEDIASFU_DEVICE_OPS
            _engine?.GetBackendInfo()?.SupportsDeviceSelection == true;
#else
            false;
#endif

        public override void _EnterTree()
        {
            MediaSfuGodotRuntime.Install();
        }

        public override void _Process(double delta)
        {
            MediaSfuGodotRuntime.Drain();
            if (_engine == null)
            {
                return;
            }

            PollLocalVideo();
            foreach (var entry in _videos.Values)
            {
                if (entry.Unreadable)
                {
                    continue;
                }

                try
                {
                    if (entry.Video.Poll(out var info) && !entry.Started)
                    {
                        entry.Started = true;
                        EmitSignal(SignalName.RemoteVideoStarted, entry.Video.ProducerId, info.Width, info.Height);
                    }
                }
                catch (Exception error)
                {
                    entry.Unreadable = true;
                    EmitError("video", $"Remote video {entry.Video.ProducerId} is not readable: {error.Message}");
                }
            }
        }

        public override void _Notification(int what)
        {
            // Closing the window or freeing the node mid-call: release the engine so the process can exit cleanly.
            if (what == NotificationWMCloseRequest || what == NotificationPredelete)
            {
                ReleaseMedia();
            }
        }

        // ---- GDScript-friendly entry points: fire and forget; results arrive as signals. ----

        public void CreateRoom() => _ = CreateRoomAsync();

        public void JoinRoom(string roomName) => _ = JoinRoomAsync(roomName);

        public void Leave() => _ = LeaveAsync();

        public void SetMicrophone(bool on) => _ = SetMicrophoneEnabledAsync(on);

        public void SetCamera(bool on) => _ = SetCameraEnabledAsync(on);

        /// <summary>The receiver's WebRTC stats (a JSON array) for one remote producer, audio or video. Costs a
        /// signaling-thread round trip: call it occasionally, not every frame.</summary>
        public string GetRemoteStatsJson(string producerId)
        {
            if (_engine == null || string.IsNullOrEmpty(producerId))
            {
                return string.Empty;
            }

            try
            {
                return _engine.GetRemoteVideoFrameInfo(producerId, true)?.ConsumerStatsJson ?? string.Empty;
            }
            catch (Exception error)
            {
                return "{\"statsError\":\"" + error.Message.Replace("\"", "'") + "\"}";
            }
        }

        /// <summary>
        /// The cameras, microphones and speakers the bridge sees, as JSON:
        /// {videoInputs, audioInputs, audioOutputs: [{id, name, index, selected, isCommunicationsDefault}], selected*Id,
        /// audioInputRunning, audioOutputRunning}. Empty outside a call or when the bridge cannot list devices.
        /// </summary>
        public string GetDevicesJson()
        {
#if MEDIASFU_DEVICE_OPS
            if (_engine == null || !SupportsDeviceSelection)
            {
                return string.Empty;
            }

            try
            {
                return MediaSFU.Unity.Json.JsonSerializer.Serialize(_engine.ListDevices(), DeviceJson);
            }
            catch (Exception error)
            {
                EmitError("devices", error.Message);
                return string.Empty;
            }
#else
            return string.Empty;
#endif
        }

        /// <summary>Switches the microphone now (live audio restarts on it) and for later calls. Returns false on failure.</summary>
        public bool SetMicrophoneDevice(string device)
        {
            MicrophoneDevice = device ?? string.Empty;
            return ApplyDevice("microphone", MicrophoneDevice);
        }

        /// <summary>Switches the speaker now and for later calls.</summary>
        public bool SetSpeakerDevice(string device)
        {
            SpeakerDevice = device ?? string.Empty;
            return ApplyDevice("speaker", SpeakerDevice);
        }

        /// <summary>Switches the camera now (a sending camera switches live) and for later calls.</summary>
        public bool SetCameraDevice(string device)
        {
            CameraDevice = device ?? string.Empty;
            return ApplyDevice("camera", CameraDevice);
        }

        // ---- C# API ----

        public Task<bool> CreateRoomAsync(MediaSfuCreateRoomRequest request = null)
        {
            request ??= new MediaSfuCreateRoomRequest
            {
                DurationMinutes = CreateDurationMinutes,
                Capacity = CreateCapacity,
                EventType = MediaSfuEventType.Conference,
            };
            request.UserName = string.IsNullOrEmpty(request.UserName) || request.UserName == "tester" ? DisplayName : request.UserName;
            return StartAsync(client => client.CreateRoomAsync(request), "create");
        }

        public Task<bool> JoinRoomAsync(string roomName)
        {
            if (string.IsNullOrWhiteSpace(roomName))
            {
                EmitError("join", "A room name is needed to join.");
                return Task.FromResult(false);
            }

            var request = new MediaSfuJoinRoomRequest { MeetingId = roomName.Trim(), UserName = DisplayName };
            return StartAsync(client => client.JoinRoomAsync(request), "join");
        }

        public async Task<bool> SetMicrophoneEnabledAsync(bool on)
        {
            if (_client == null || !InCall)
            {
                return false;
            }

            var result = await _client.SetMicrophoneEnabledAsync(on);
            if (!Check(on ? "microphone on" : "microphone off", result))
            {
                return false;
            }

            MicrophoneOn = on;
            EmitSignal(SignalName.MicrophoneChanged, on);
            return true;
        }

        public async Task<bool> SetCameraEnabledAsync(bool on)
        {
            if (_client == null || !InCall)
            {
                return false;
            }

            var result = await _client.SetCameraEnabledAsync(on);
            if (!Check(on ? "camera on" : "camera off", result))
            {
                return false;
            }

            CameraOn = on;
            if (on)
            {
                StartLocalVideo();
            }
            else
            {
                StopLocalVideo();
            }

            EmitSignal(SignalName.CameraChanged, on);
            return true;
        }

        /// <summary>Leaves the room and releases the media engine. A host leaving does not end the room unless asked.</summary>
        public async Task<bool> LeaveAsync(bool endRoomForEveryone = false)
        {
            if (_client == null)
            {
                return false;
            }

            _busy = true;
            var ok = false;
            try
            {
                var result = await _client.LeaveRoomAsync(endRoomOnHostExit: endRoomForEveryone);
                ok = Check("leave", result);
            }
            catch (Exception error)
            {
                EmitError("leave", error.Message);
            }
            finally
            {
                ReleaseMedia();
                _busy = false;
            }

            SetStatus("Left the call.");
            EmitSignal(SignalName.Left);
            return ok;
        }

        private async Task<bool> StartAsync(Func<MediaSfuClient, Task<MediaSfuOperationResult<SdkRoom>>> enter, string operation)
        {
            if (_busy || InCall)
            {
                EmitError(operation, InCall ? "Already in a call." : "Busy.");
                return false;
            }

            _busy = true;
            MediaSfuGodotRuntime.Install();
            MediaSfuGodotRuntime.VerboseSdkLog = VerboseSdkLog;
            try
            {
                if (!CreateMedia())
                {
                    return false;
                }

                SetStatus(operation == "create" ? "Creating a room..." : "Joining...");
                var room = await enter(_client);
                if (!Check(operation, room))
                {
                    ReleaseMedia();
                    return false;
                }

                RoomName = room.Value.RoomName;
                SetStatus("Connecting media...");
                if (!Check("connect media", await _client.ConnectMediaAsync()))
                {
                    await _client.LeaveRoomAsync(endRoomOnHostExit: false);
                    ReleaseMedia();
                    return false;
                }

                InCall = true;
                SetStatus($"In {RoomName} as {DisplayName}.");
                EmitSignal(SignalName.Joined, RoomName, DisplayName);
                if (StartWithMicrophone)
                {
                    await SetMicrophoneEnabledAsync(true);
                }

                if (StartWithCamera)
                {
                    await SetCameraEnabledAsync(true);
                }

                return true;
            }
            catch (Exception error)
            {
                EmitError(operation, error.Message);
                ReleaseMedia();
                return false;
            }
            finally
            {
                _busy = false;
            }
        }

        private bool CreateMedia()
        {
            var options = new MediaSfuNativePluginWebRtcEngineOptions();
            var config = new List<string>();
            if (VideoSource == VideoSourceKind.TestPattern)
            {
                config.Add("\"videoSource\":\"testPattern\"");
            }

            if (AudioSource == AudioSourceKind.TestTone)
            {
                config.Add("\"audioSource\":\"testTone\"");
            }

            if (config.Count > 0)
            {
                options.ConfigurationJson = "{" + string.Join(",", config) + "}";
            }

            if (!string.IsNullOrWhiteSpace(PreferredSendVideoCodec))
            {
                var codec = PreferredSendVideoCodec.Trim();
                options.PreferredSendVideoCodecs = new[] { codec.Contains('/') ? codec : "video/" + codec.ToUpperInvariant() };
            }

            var created = MediaSfuNativePluginWebRtcEngine.TryCreateEngine(options);
            if (!created.Success || created.Value == null)
            {
                var where = string.IsNullOrEmpty(MediaSfuGodotRuntime.NativeLibraryPath)
                    ? " Bridge search: " + string.Join("; ", MediaSfuGodotRuntime.NativeLibrarySearchLog)
                    : string.Empty;
                EmitError("media engine", $"The media engine could not start: {created.Error} {created.Detail}{where}".Trim());
                return false;
            }

            _engine = created.Value;
            _device = new MediaSfuWebRtcEngineDevice(_engine);
            ApplyStartingDevices();
            var clientOptions = new MediaSfuClientOptions
            {
                ConnectionMode = MediaSfuConnectionMode.Cloud,
                BaseUrl = BaseUrl ?? string.Empty,
                Credentials = new MediaSfuCredentials { ApiUserName = ApiUserName ?? string.Empty, ApiKey = ApiKey ?? string.Empty },
            };
            // MediaSfuClientOptions.Log (SDK branch feat/godot-friendly) sends the client's log straight to Godot's log.
            // Set through reflection so the add-on also builds against an SDK without it; the Console redirect covers
            // that case. Replace with "Log = MediaSfuGodotRuntime.WriteSdkLog" once every supported SDK has it.
            typeof(MediaSfuClientOptions).GetProperty("Log")?.SetValue(clientOptions, (Action<string>)MediaSfuGodotRuntime.WriteSdkLog);
            _client = new MediaSfuClient(clientOptions);
            _client.AttachWebRtcDevice(_device);

            // Client events fire on socket and thread-pool threads; Godot objects are touched on the main thread only.
            _client.TrackAdded += e => MediaSfuGodotRuntime.Post(() => OnTrackAdded(e));
            _client.TrackRemoved += e => MediaSfuGodotRuntime.Post(() => OnTrackRemoved(e?.Track?.TrackId));
            _client.RemoteProducerClosed += e => MediaSfuGodotRuntime.Post(() => OnTrackRemoved(e?.RemoteProducerId));
            _client.RoomChanged += e => MediaSfuGodotRuntime.Post(() => OnRoomChanged(e?.CurrentRoom));
            _client.ErrorOccurred += e => MediaSfuGodotRuntime.Post(() => EmitError(e?.Operation, e?.Message));
            _client.ConnectionStateChanged += e => MediaSfuGodotRuntime.Post(() =>
            {
                if (e != null && e.CurrentState == MediaSfuConnectionState.Reconnecting)
                {
                    SetStatus("Reconnecting...");
                }
            });
            return true;
        }

        private void OnTrackAdded(MediaSfuTrackEvent trackEvent)
        {
            var track = trackEvent?.Track;
            if (_engine == null || track == null || !track.IsRemote || string.IsNullOrEmpty(track.TrackId))
            {
                return;
            }

            var name = trackEvent.Participant?.DisplayName;
            if (string.IsNullOrEmpty(name))
            {
                name = NameFor(track.ParticipantId, track.TrackId) ?? "Guest";
            }

            if (track.Kind == MediaSfuTrackKind.Audio)
            {
                if (_audio.TryAdd(track.TrackId, name))
                {
                    EmitSignal(SignalName.RemoteAudioAdded, track.TrackId, name);
                }

                return;
            }

            if ((track.Kind != MediaSfuTrackKind.Video && track.Kind != MediaSfuTrackKind.Screen) || _videos.ContainsKey(track.TrackId))
            {
                return;
            }

            var entry = new RemoteVideo
            {
                Video = new MediaSfuRemoteVideoTexture(_engine, track.TrackId, Swizzle),
                ParticipantId = track.ParticipantId,
                Name = name,
            };
            _videos[track.TrackId] = entry;
            EmitSignal(SignalName.RemoteVideoAdded, track.TrackId, name, entry.Video.Texture);
        }

        private void OnTrackRemoved(string producerId)
        {
            if (string.IsNullOrEmpty(producerId))
            {
                return;
            }

            if (_videos.Remove(producerId, out var removed))
            {
                removed.Video.Close();
                EmitSignal(SignalName.RemoteVideoRemoved, producerId);
            }

            if (_audio.Remove(producerId))
            {
                EmitSignal(SignalName.RemoteAudioRemoved, producerId);
            }
        }

        private SdkRoom _lastRoom;

        private void OnRoomChanged(SdkRoom room)
        {
            if (room?.Participants == null)
            {
                return;
            }

            _lastRoom = room;
            // Piped producers can arrive without a name; room state fills it in later.
            foreach (var entry in _videos.Values)
            {
                var name = NameFor(entry.ParticipantId, entry.Video.ProducerId);
                if (!string.IsNullOrEmpty(name) && name != entry.Name)
                {
                    entry.Name = name;
                    EmitSignal(SignalName.RemoteVideoRenamed, entry.Video.ProducerId, name);
                }
            }

            EmitSignal(SignalName.ParticipantsChanged,
                room.Participants.Where(p => !string.IsNullOrEmpty(p.DisplayName)).Select(p => p.DisplayName).ToArray());
        }

        private string NameFor(string participantId, string producerId)
        {
            var participant = _lastRoom?.Participants?.Find(p =>
                (!string.IsNullOrEmpty(participantId) && p.ParticipantId == participantId) ||
                p.VideoTrackId == producerId || p.ScreenTrackId == producerId || p.AudioTrackId == producerId);
            return string.IsNullOrEmpty(participant?.DisplayName) ? null : participant.DisplayName;
        }

        private void ReleaseMedia()
        {
            StopLocalVideo();
            foreach (var id in _videos.Keys.ToList())
            {
                OnTrackRemoved(id);
            }

            foreach (var id in _audio.Keys.ToList())
            {
                OnTrackRemoved(id);
            }

            try
            {
                _client?.Dispose();
            }
            catch (Exception error)
            {
                GD.PushWarning("[MediaSFU] Client dispose: " + error.Message);
            }

            try
            {
                _device?.Dispose();
            }
            catch (Exception error)
            {
                GD.PushWarning("[MediaSFU] Engine dispose: " + error.Message);
            }

            _client = null;
            _device = null;
            _engine = null;
            _lastRoom = null;
            InCall = false;
            MicrophoneOn = false;
            CameraOn = false;
        }

        // ---- Devices and the local camera picture (bridges with device selection and local frames) ----

#if MEDIASFU_DEVICE_OPS
        private static readonly MediaSFU.Unity.Json.JsonSerializerOptions DeviceJson = new MediaSFU.Unity.Json.JsonSerializerOptions
        {
            PropertyNamingPolicy = MediaSFU.Unity.Json.JsonNamingPolicy.CamelCase,
        };
#endif

        private void ApplyStartingDevices()
        {
            // Before any track exists: the camera choice applies to the next camera track, the audio choice to the audio
            // device the call opens. Empty means the bridge's own default, so nothing is sent.
            if (!string.IsNullOrWhiteSpace(CameraDevice))
            {
                ApplyDevice("camera", CameraDevice);
            }

            if (!string.IsNullOrWhiteSpace(MicrophoneDevice))
            {
                ApplyDevice("microphone", MicrophoneDevice);
            }

            if (!string.IsNullOrWhiteSpace(SpeakerDevice))
            {
                ApplyDevice("speaker", SpeakerDevice);
            }
        }

        private bool ApplyDevice(string kind, string device)
        {
#if MEDIASFU_DEVICE_OPS
            if (_engine == null)
            {
                return true; // Applied when the next call starts.
            }

            if ((kind == "camera" && VideoSource == VideoSourceKind.TestPattern) ||
                (kind != "camera" && AudioSource == AudioSourceKind.TestTone))
            {
                return true; // Test sources open no device (the bridge reports no audio device choice with the test tone).
            }

            var info = _engine.GetBackendInfo();
            var supported = kind == "camera" ? info?.SupportsDeviceSelection == true : info?.SupportsAudioDeviceSelection == true;
            if (!supported)
            {
                EmitError(kind + " device", "This platform's media bridge cannot choose devices; it uses the system default.");
                return false;
            }

            try
            {
                var target = string.IsNullOrWhiteSpace(device) ? (kind == "camera" ? "default" : "communications") : device.Trim();
                var result = kind == "camera" ? _engine.SetVideoDevice(target)
                    : kind == "microphone" ? _engine.SetAudioInputDevice(target)
                    : _engine.SetAudioOutputDevice(target);
                GD.Print($"[MediaSFU] {kind}: {result.Name}" + (result.RestartedLiveAudio ? " (live audio restarted)" : string.Empty) +
                         (result.AppliedToLiveTrack ? " (switched live)" : string.Empty) +
                         (string.IsNullOrEmpty(result.Warning) ? string.Empty : " warning: " + result.Warning));
                return true;
            }
            catch (Exception error)
            {
                EmitError(kind + " device", error.Message);
                return false;
            }
#else
            if (!string.IsNullOrWhiteSpace(device))
            {
                EmitError(kind + " device", "This SDK build cannot choose devices; it uses the system default.");
            }

            return false;
#endif
        }

        private void StartLocalVideo()
        {
#if MEDIASFU_DEVICE_OPS
            if (_engine == null || _localVideo != null || _engine.GetBackendInfo()?.SupportsLocalVideoFrames != true)
            {
                return;
            }

            _localVideo = MediaSfuRemoteVideoTexture.ForLocalCamera(_engine, Swizzle);
            _localVideoStarted = false;
            EmitSignal(SignalName.LocalVideoAdded, _localVideo.Texture);
#endif
        }

        private void StopLocalVideo()
        {
            if (_localVideo == null)
            {
                return;
            }

            _localVideo.Close();
            _localVideo = null;
            EmitSignal(SignalName.LocalVideoRemoved);
        }

        private void PollLocalVideo()
        {
            if (_localVideo == null)
            {
                return;
            }

            try
            {
                if (_localVideo.Poll(out var info) && !_localVideoStarted)
                {
                    _localVideoStarted = true;
                    GD.Print($"[MediaSFU] Self view from the sent camera track at {info.Width}x{info.Height}.");
                }
            }
            catch (Exception error)
            {
                EmitError("self view", error.Message);
                StopLocalVideo();
            }
        }

        private bool Check<T>(string operation, MediaSfuOperationResult<T> result)
        {
            if (result != null && result.Success)
            {
                return true;
            }

            EmitError(operation, $"{result?.Error} {result?.Detail}".Trim());
            return false;
        }

        private void SetStatus(string status) => EmitSignal(SignalName.StatusChanged, status);

        private void EmitError(string operation, string message)
        {
            GD.PushError($"[MediaSFU] {operation} failed: {message}");
            EmitSignal(SignalName.Failed, operation ?? string.Empty, message ?? string.Empty);
        }
    }
}
