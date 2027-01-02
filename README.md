# MediaSFU for Godot

This is a Godot 4 (.NET) add-on for MediaSFU video and audio calls. It also includes a sample scene with these parts:

- create or join a room;
- one tile per remote participant;
- buttons for the microphone and the camera;
- a button to leave.

Everything it needs is in this repository: copy one folder, enable the plugin, build, join. It runs on the C# of the MediaSFU Unity SDK and its native WebRTC bridge; you don't need Unity.

## What people get with MediaSFU

One room for people who otherwise couldn't talk to each other:

- **[Sign language](https://mediasfu.com/sign-language).** A 3D avatar signs what people say, in American or British Sign Language. Signing in ASL becomes captions and a voice (beta).
- **[Live translation](https://mediasfu.com/live-translation-api).** Everyone speaks their own language and hears the others in theirs, with live captions, in 50+ languages. It's built into our web, mobile and desktop SDKs.
- **[AI agents by web and phone](https://mediasfu.com/ai-agents).** They hold a real conversation. You read along live, and a person can take over mid-call.
- **[Widgets](https://mediasfu.com/widgets/).** Calls and AI agents to embed in your website.

**Already meeting in Zoom, Teams or Google Meet?** [Meeting Assist](https://mediasfu.com/meeting-assist) adds live translation, captions and AI notes to the call you are in, with the Chrome extension or the MediaSFU app on Windows, Mac, Linux, iPhone and Android. Nobody else in the call installs anything. It's a separate MediaSFU product.

**New here?** [Set it up](#setup) · [All SDKs](https://mediasfu.com/docs/sdks/) · [Recipes to copy](https://mediasfu.com/docs/usage/copy-paste-recipes/)

## Sign language in every conversation

<a href="https://mediasfu.com/sign-language"><img align="right" width="220" src="https://mediasfu.com/images/usecases/sign-assist-signer-560.webp" alt="A woman signs hello to her camera"></a>

Deaf and hearing people meet in the same room, each in their own language.

- **Speech becomes signing.** A 3D avatar signs what people say, in American (ASL) or British Sign Language (BSL).
- **Signing becomes captions and a voice (beta).** Someone signs ASL to an ordinary camera, one sign at a time for now. Everyone reads it, and can hear it, in English or over 90 other languages.
- **One field on your server.** Your players' room doesn't change. The avatar arrives as one more person with video, the captions as a stream your server can read.

```js
// On your server, with your account's API key
import { randomUUID } from 'node:crypto';

const response = await fetch('https://mediasfu.com/v1/rooms/', {
  method: 'POST',
  headers: {
    'Content-Type': 'application/json',
    Authorization: `Bearer ${process.env.MEDIASFU_API_USERNAME}:${process.env.MEDIASFU_API_KEY}`,
    'Idempotency-Key': randomUUID(),
  },
  body: JSON.stringify({
    action: 'create', userName: 'dana', duration: 60, capacity: 5, eventType: 'conference',
    signAssist: {
      signers: ['dana'],
      avatar: true,
      voice: true, // also speak what is signed
      outputLanguage: 'es', // captions and voice from signing; English when left out
    },
  }),
});
const room = await response.json(); // room.signAssist.state is "joining" or "joined"
```

`signers` are the user names whose signing is read. For BSL, use `signLanguage: 'bfi'` with `signers: []`: the avatar signs
what is said.

In meetings from $0.06 a minute for the avatar alone. This example, with one person signing, the avatar and the voice, is
$0.25 a minute. On any paid plan, and we turn it on for your account when you ask. [All prices](https://mediasfu.com/docs/usage/sign-assist-pricing/)

**[See it](https://mediasfu.com/sign-language)** · **[API](https://mediasfu.com/sign-language-api)** · **[Guide](https://mediasfu.com/docs/usage/sign-assist/)** · **[Request access](https://mediasfu.com/support)**

| | |
|---|---|
| Godot | 4.7 .NET (tested with 4.7.2 stable, mono build) |
| .NET | 8 SDK |
| Platform | Windows x86_64 |
| Renderers | Compatibility (tested) and Forward+ |

## What's in it

```
addons/mediasfu/
  plugin.cfg, plugin.gd           editor plugin: adds the add-on to your .csproj when you enable it
  MediaSfu.Godot.targets          what that line in your .csproj imports
  MediaSfuRoom.cs                 the node: create, join, leave, mic, camera; SDK events as Godot signals
  MediaSfuRemoteVideoTexture.cs   one remote video track as an ImageTexture
  MediaSfuVideoRect.cs            TextureRect that shows a remote video texture with correct colours
  MediaSfuSelfView.cs             fallback camera preview via Godot's CameraServer (where the bridge has no local frames)
  MediaSfuGodotRuntime.cs         native library resolver, main-thread queue, log routing
  mediasfu_bgra.gdshader          swaps red and blue on the GPU
  bin/windows-x86_64/MediaSFUNativeBridge.dll
  lib/                            the two SDK assemblies, and the projects that build them
sample/                           backend/: the small server that holds your API key; Main.tscn: the sample call screen; UploadBench.tscn: video upload benchmark
```

## Setup

You need Windows, [Godot 4.7, the .NET version](https://godotengine.org/download/windows/), and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

### Try the sample first

1. Get this repository: [download the ZIP](https://github.com/MediaSFU/mediasfu-godot/archive/refs/heads/main.zip) and unpack it, or

   ```
   git clone https://github.com/MediaSFU/mediasfu-godot.git
   ```

2. Import the folder in Godot's Project Manager and open it.
3. Start the sample's backend with the API user name and key from your [dashboard](https://mediasfu.com/dashboard). It needs [Node.js](https://nodejs.org) and keeps the key out of the game. In PowerShell, in the repository's folder:

   ```powershell
   $env:MEDIASFU_API_USERNAME = "your-api-username"
   $env:MEDIASFU_API_KEY = "your-api-key"
   node sample/backend/server.mjs
   ```
4. Press Play, then **Create room**. The room name appears at the top. Start a second copy with *Debug → Customize Run Instances*, enter that name and press **Join**.

### Add it to your game

1. **Copy the `addons/mediasfu/` folder** into your project, so that you have `res://addons/mediasfu/plugin.cfg`.
2. **If your project has no C# yet,** create its solution: *Project → Tools → C# → Create C# Solution*. You can still write your game in GDScript.
3. **Enable the plugin** in *Project → Project Settings → Plugins*. It adds this line to your game's `.csproj`, just before `</Project>`:

   ```xml
   <Import Project="addons/mediasfu/MediaSfu.Godot.targets" />
   ```

   Then press **Build** (the hammer, top right) once. The first build needs the internet for one NuGet package.

4. **Add a `MediaSfuRoom` node** and connect its signals. The node works from C# and from GDScript:

   ```gdscript
   # The scene: a Control with a MediaSfuRoom node and a GridContainer named Grid.
   extends Control

   @onready var room = $MediaSfuRoom

   func _ready():
       room.BaseUrl = "https://your-backend.example"   # adds your API key, see Credentials
       room.DisplayName = "player1"                    # 2 to 10 letters or digits
       room.Joined.connect(func(room_name, me): print("in ", room_name))
       room.RemoteVideoAdded.connect(_on_video)
       room.RemoteVideoRemoved.connect(_on_video_removed)
       room.Failed.connect(func(op, msg): push_error(op + ": " + msg))
       room.JoinRoom("s1234567")   # or room.CreateRoom()

   func _on_video(producer_id, who, texture):
       var tile = MediaSfuVideoRect.new()   # sets the BGRA material for you
       tile.name = producer_id
       tile.texture = texture
       tile.custom_minimum_size = Vector2(320, 180)
       $Grid.add_child(tile)

   func _on_video_removed(producer_id):   # their camera is off, or they left
       $Grid.get_node(producer_id).queue_free()
   ```

### Credentials

`MediaSfuRoom.BaseUrl` should point at **your own backend.** The backend adds your MediaSFU API user name and key and forwards the call. Leave `ApiUserName` and `ApiKey` on the node empty: anything in an exported game can be read by its players.


[`sample/backend/server.mjs`](sample/backend/server.mjs) is a small one to start from: it sets the room length and size itself and passes only create and join. For the full pattern, see the [secure backend guide](https://mediasfu.com/docs/usage/secure-backend-proxy/).

## The node

**Signals**

| Signal | When |
|---|---|
| `StatusChanged(status)` | the status text changes |
| `Joined(room_name, display_name)` | the join completes |
| `Left()` | the leave completes |
| `Failed(operation, message)` | a call fails |
| `ParticipantsChanged(display_names)` | someone joins or leaves |
| `RemoteVideoAdded(producer_id, participant_name, texture)` | a remote video arrives. The texture stays the same object for the life of the track, so assign it once. |
| `RemoteVideoStarted(producer_id, w, h)` | the first frame of a remote video arrives |
| `RemoteVideoRenamed` | a remote video's participant name changes |
| `RemoteVideoRemoved` | a remote video ends |
| `RemoteAudioAdded` | a remote audio track arrives. Playout goes to the system output directly; you don't need a node for it. |
| `RemoteAudioRemoved` | a remote audio track ends |
| `MicrophoneChanged(on)` | the microphone turns on or off |
| `CameraChanged(on)` | the camera turns on or off |
| `LocalVideoAdded(texture)` | the picture the camera sends is available, for a self view (bridges with local frames; Windows) |
| `LocalVideoRemoved()` | the camera stops sending |

All signals fire on the main thread.

**Methods**

- `CreateRoom()`
- `JoinRoom(name)`
- `Leave()`
- `SetMicrophone(on)`
- `SetCamera(on)`: off clears your picture for everybody, on brings it back
- `GetRemoteStatsJson(producer_id)`
- `GetDevicesJson()`: cameras, microphones and speakers, with the current choice
- `SetMicrophoneDevice(name)`, `SetSpeakerDevice(name)`, `SetCameraDevice(name)`: switch now, live media included

From C#, the same calls have awaitable forms: `CreateRoomAsync`, `JoinRoomAsync`, `LeaveAsync(endRoomForEveryone)`, `SetMicrophoneEnabledAsync` and `SetCameraEnabledAsync`. The SDK objects are available as `Client` and `MediaEngine`.

**Properties**

| Property | What it sets |
|---|---|
| `BaseUrl` | your backend |
| `DisplayName` | your name in the room |
| `StartWithMicrophone`, `StartWithCamera` | which devices are on at join |
| `VideoSource` | `Camera` or `TestPattern` |
| `AudioSource` | `Microphone`, or `TestTone` for tests: it sends audio packets without opening a microphone or speaker, and you won't hear it |
| `MicrophoneDevice`, `SpeakerDevice`, `CameraDevice` | the devices to use: an id from `GetDevicesJson()`, a name or part of one, or `default`. Empty: Windows' default communications microphone and speaker, and the first camera. |
| `PreferredSendVideoCodec` | the send codec; empty means VP8 |
| `Swizzle` | how red and blue are swapped (see below) |
| `VerboseSdkLog` | print every SDK log line |
| `CreateDurationMinutes`, `CreateCapacity` | the room `CreateRoom()` makes: 30 minutes and 5 people unless you change them. For more than 5 people, let your backend set the size together with `supportSIP: false`, as the sample backend does |

## Video

The bridge delivers remote video as top-down BGRA frames. Godot has no BGRA texture format, so red and blue must be swapped. `Swizzle` chooses where:

- **`Shader`** (default) uploads the bytes unchanged and swaps on the GPU with `mediasfu_bgra.gdshader`. Show the texture with a `MediaSfuVideoRect`, or set `MediaSfuVideo.BgraMaterial` on your own CanvasItem.
- **`Cpu`** swaps with SIMD (AVX2, or SSSE3/NEON through `Vector128`) before upload. The texture then has correct colours anywhere, such as in a 3D material.

Copying each frame from the bridge into a Godot `Image` runs on a worker thread. The main thread only uploads the finished Image, one frame later. The worker uses three Images in turn, so the renderer never sees one change.

Measured at 1280×720 on the test PC (Compatibility renderer, two players and a call running):

| Step | Time per frame |
|---|---|
| Main thread (GPU upload) | 1.5 ms |
| Worker (copy out of the bridge and into the Image) | about 8 ms |
| Swizzle, scalar code | 2.3–3.2 ms |
| Swizzle, SIMD | 0.5–0.7 ms |
| `Image.SetData` | about 4 ms; the largest single cost, and the reason the copy runs on a worker |

A RenderingDevice texture in B8G8R8A8 (Forward+) was no faster. `sample/UploadBench.tscn` measures all of these on your machine:

```
godot --path . res://sample/UploadBench.tscn
```

## Self view

Where the bridge hands out its own camera frames (Windows), `LocalVideoAdded` gives a texture of exactly what the camera sends, filled like a remote video (same `Swizzle`, worker-thread copy). Show it with a `MediaSfuVideoRect`; set `FlipH` to mirror it. The sample does this. While the camera is paused the picture is black. At 1280×720 it costs 1.1 ms per frame on the main thread and about 5.5 ms on a worker.

Elsewhere, `MediaSfuSelfView` shows a local camera through Godot's `CameraServer`. It is independent of what the bridge sends.

- It picks a camera whose name contains `CameraName`, or the first camera if `CameraName` is empty.
- It chooses the format closest to `PreferredWidth`.
- `Mirror` flips the picture.

Set `CameraName` to match the camera the bridge sends.

**Windows:** Godot 4.7.2's `CameraServer` listed no cameras on the test PC, even after 10 seconds with three cameras installed. There, `MediaSfuSelfView` emits `FeedUnavailable` after `FeedTimeoutSeconds` (5 by default); use `LocalVideoAdded` instead.

## Export

1. Install the export templates for your Godot version. For 4.7.2 mono they go in `%APPDATA%\Godot\export_templates\4.7.2.stable.mono\`.
2. Export with the `Windows Desktop` preset:

   ```
   godot --headless --path . --export-release "Windows Desktop" build/windows/MediaSfuGodotSample.exe
   ```

The bridge DLL ends up in `data_<assembly>_windows_x86_64/`, and the add-on's resolver finds it there. The sample logs the path it loaded at startup.

Exported Godot .NET projects need a solution file. This repo has `MediaSfuGodot.sln`; your project needs its own.

## The sample

Run the sample from the editor, or from the command line with your own backend. Build once first, in the editor or with `dotnet build`:

```
godot --path . -- --mediasfu-base-url=http://127.0.0.1:8080 --mediasfu-create --mediasfu-name=me
```

| Flag | What it does |
|---|---|
| `--mediasfu-base-url=URL` | sets the backend |
| `--mediasfu-room=NAME` | sets the room to join |
| `--mediasfu-name=NAME` | sets your display name |
| `--mediasfu-create`, `--mediasfu-join` | start the call on launch |
| `--mediasfu-leave-after=S` | leave after S seconds |
| `--mediasfu-quit-after-leave` | quit once left |
| `--mediasfu-screenshot=PATH` | save a screenshot |
| `--mediasfu-camera=off`, `--mediasfu-mic=off` | start with the device off |
| `--mediasfu-video-source=test-pattern` | send a test pattern instead of the camera |
| `--mediasfu-audio-source=test-tone` | send test audio instead of the microphone; you won't hear it |
| `--mediasfu-mic-off-at=S`, `--mediasfu-mic-on-at=S` | mute and unmute at set times |
| `--mediasfu-stats-every=S` | log stats every S seconds |
| `--mediasfu-self-view=off\|NAME` | turn off the self view, or pick its CameraServer camera |
| `--mediasfu-mic-device=NAME`, `--mediasfu-speaker-device=NAME`, `--mediasfu-camera-device=NAME` | choose the devices; the log lists them after the join |
| `--mediasfu-swizzle=cpu` | swap red and blue on the CPU |
| `--mediasfu-send-codec=VP9` | choose the send codec |
| `--mediasfu-verbose` | print every SDK log line |

## Build the SDK assemblies yourself

`addons/mediasfu/lib/netstandard2.1/` holds two assemblies, built unchanged from the public sources: [mediasfu-unity-sdk](https://github.com/MediaSFU/mediasfu-unity-sdk) at commit `768bf6b` and [mediasfu-mediasoup-client-unity](https://github.com/MediaSFU/mediasfu-mediasoup-client-unity) `0.1.0-preview.3`. To build them from source, clone both anywhere and give their full paths:

```
git clone https://github.com/MediaSFU/mediasfu-unity-sdk.git C:/src/mediasfu-unity-sdk
git -C C:/src/mediasfu-unity-sdk checkout 768bf6b756709c6dda85b19591a58f5d290588b5
git clone --branch 0.1.0-preview.3 https://github.com/MediaSFU/mediasfu-mediasoup-client-unity.git C:/src/mediasfu-mediasoup-client-unity
dotnet build addons/mediasfu/lib/MediaSFU.Unity.Runtime -c Release -p:MediaSfuUnitySdkDir=C:/src/mediasfu-unity-sdk -p:MediaSfuUnityClientDir=C:/src/mediasfu-mediasoup-client-unity
```

The two DLLs are then in `addons/mediasfu/lib/MediaSFU.Unity.Runtime/bin/Release/netstandard2.1/`. With the same two properties set as environment variables, your game builds against the sources directly.

## Limitations

- **Windows x86_64 only.** Other platforms are untested in Godot.
- **Devices can't be chosen while `AudioSource` is `TestTone`.**
- **The bridge sends VP8, VP9 or H264, VP8 first.** The Windows bridge decodes H264 with Media Foundation. The add-on sends VP8 unless you set `PreferredSendVideoCodec`; sending H264 from Godot is untested.
- **Remote audio plays straight to the system output,** not through Godot's audio buses, so it cannot be positioned in 3D.
