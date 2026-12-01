using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Threading.Tasks;
using Godot;
using MediaSFU.Unity;

namespace MediaSFU.Godot
{
    /// <summary>How the bridge's B,G,R,A bytes become Godot colours.</summary>
    public enum MediaSfuSwizzle
    {
        /// <summary>
        /// Upload the bytes unchanged and swap red and blue on the GPU. Show the texture with
        /// <see cref="MediaSfuVideo.BgraMaterial"/> (or a <see cref="MediaSfuVideoRect"/>, which sets it). Cheapest.
        /// </summary>
        Shader,

        /// <summary>
        /// Swap on the CPU (SIMD) before upload, so the texture has correct colours anywhere, such as a 3D material.
        /// </summary>
        Cpu,
    }

    /// <summary>
    /// One remote video track as a Godot <see cref="ImageTexture"/>. Call <see cref="Poll"/> once per frame on the
    /// main thread (<see cref="MediaSfuRoom"/> does). The bridge hands out top-down BGRA32 frames; Godot has no BGRA
    /// format. No vertical flip is needed: Godot images are top-down too (Unity flips only because of its texture origin).
    ///
    /// <para>Cost: most of the work is copying a frame out of the bridge and into a Godot <see cref="Image"/>
    /// (Image.SetData copies the managed buffer into engine memory), so by default that runs on a worker thread. The main
    /// thread only uploads the finished Image to the GPU (ImageTexture.Update), one frame later. Call
    /// <see cref="Close"/> before the engine is disposed.</para>
    /// </summary>
    public sealed class MediaSfuRemoteVideoTexture
    {
        // Three Images in turn: one being filled on the worker, one just handed to the renderer, one spare, so a
        // renderer that keeps a reference to the last upload (threaded rendering) never sees it change.
        private const int Ring = 3;

        private readonly MediaSfuNativePluginWebRtcEngine _engine;
        private readonly Image[] _images = new Image[Ring];
        private readonly object _gate = new object();
        private byte[] _buffer;
        private int _next;
        private long _sequence = -1;
        private long _workerSequence = -1;
        private Task<Filled> _job;
        private volatile bool _closed;
        private long _frames;
        private double _mainMsTotal;
        private double _workerMsTotal;
        private double _swizzleMsTotal;
        private long _skipped;

        private sealed class Filled
        {
            public Image Image;
            public MediaSfuNativePluginRemoteVideoFrameInfo Info;
            public double WorkerMs;
            public double SwizzleMs;
        }

        public MediaSfuRemoteVideoTexture(MediaSfuNativePluginWebRtcEngine engine, string remoteProducerId,
            MediaSfuSwizzle swizzle = MediaSfuSwizzle.Shader, bool useWorkerThread = true)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            ProducerId = remoteProducerId;
            Swizzle = swizzle;
            UseWorkerThread = useWorkerThread;
        }

#if MEDIASFU_DEVICE_OPS
        /// <summary>
        /// The engine's own camera track, for a self view: the frames the call sends, with no second capture. Needs a
        /// bridge that reports supportsLocalVideoFrames (Windows). Black while the camera producer is paused.
        /// </summary>
        public static MediaSfuRemoteVideoTexture ForLocalCamera(MediaSfuNativePluginWebRtcEngine engine,
            MediaSfuSwizzle swizzle = MediaSfuSwizzle.Shader, bool useWorkerThread = true) =>
            new MediaSfuRemoteVideoTexture(engine, LocalProducerId, swizzle, useWorkerThread) { IsLocal = true };
#endif

        /// <summary>The <see cref="ProducerId"/> of a local camera texture.</summary>
        public const string LocalProducerId = "local";

        /// <summary>Shows the engine's own camera track instead of a remote producer.</summary>
        public bool IsLocal { get; private set; }

        public string ProducerId { get; }

        public MediaSfuSwizzle Swizzle { get; }

        /// <summary>Copy frames on a worker thread (default). Off: everything happens inside <see cref="Poll"/>.</summary>
        public bool UseWorkerThread { get; }

        /// <summary>The texture to show. The same object for the life of the track, also across size changes.</summary>
        public ImageTexture Texture { get; } = new ImageTexture();

        public int Width { get; private set; }

        public int Height { get; private set; }

        public bool HasFrame => _sequence >= 0;

        public long FramesUploaded => _frames;

        /// <summary>Mean main-thread time per shown frame (GPU upload and bookkeeping), in milliseconds.</summary>
        public double MeanMainThreadMs => _frames == 0 ? 0 : _mainMsTotal / _frames;

        /// <summary>Mean time per shown frame to copy it out of the bridge into an Image (a worker thread by default).</summary>
        public double MeanWorkerMs => _frames == 0 ? 0 : _workerMsTotal / _frames;

        /// <summary>Mean CPU swizzle time per frame (part of <see cref="MeanWorkerMs"/>); zero with the shader swizzle.</summary>
        public double MeanSwizzleMs => _frames == 0 ? 0 : _swizzleMsTotal / _frames;

        /// <summary>Frames the engine decoded that were replaced by a newer one before this texture read them.</summary>
        public long FramesSkipped => _skipped;

        /// <summary>
        /// Shows the newest frame if one is ready. Returns true when the texture changed; <paramref name="info"/> then
        /// describes that frame. Main thread only.
        /// </summary>
        public bool Poll(out MediaSfuNativePluginRemoteVideoFrameInfo info)
        {
            info = null;
            if (_closed)
            {
                return false;
            }

            if (!UseWorkerThread)
            {
                return Show(Fill(), out info);
            }

            var changed = false;
            if (_job != null)
            {
                if (!_job.IsCompleted)
                {
                    return false;
                }

                var job = _job;
                _job = null;
                if (job.IsFaulted)
                {
                    throw job.Exception.GetBaseException();
                }

                changed = Show(job.Result, out info);
            }

            _job = Task.Run(Fill);
            return changed;
        }

        /// <summary>The engine's frame state with receive stats (a JSON array), for occasional diagnostics: it costs a
        /// signaling-thread round trip.</summary>
        public MediaSfuNativePluginRemoteVideoFrameInfo ReadInfoWithStats() =>
            _closed || IsLocal ? null : _engine.GetRemoteVideoFrameInfo(ProducerId, true);

        /// <summary>Stops reading from the engine and waits for a frame copy in progress. Call before disposing the engine.</summary>
        public void Close()
        {
            var pending = _job;
            _closed = true;
            try
            {
                pending?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception)
            {
                // A failed copy during leave changes nothing.
            }

            // Any copy that starts later sees _closed under the gate and does nothing.
            lock (_gate)
            {
                _job = null;
            }
        }

        // Worker side (or inline): read the newest frame into the next Image of the ring.
        private Filled Fill()
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return null;
                }

                var started = Stopwatch.GetTimestamp();
                var info = ReadInfo();
                if (info == null || !info.Available || info.Width <= 0 || info.Height <= 0 ||
                    info.Sequence == _workerSequence || info.ByteCount != info.Width * info.Height * 4)
                {
                    return null;
                }

                if (_buffer == null || _buffer.Length != info.ByteCount)
                {
                    _buffer = new byte[info.ByteCount];
                }

                if (Copy(_buffer) != _buffer.Length)
                {
                    return null;
                }

                var swizzleStarted = Stopwatch.GetTimestamp();
                if (Swizzle == MediaSfuSwizzle.Cpu)
                {
                    BgraToRgbaInPlace(_buffer);
                }

                var swizzleMs = Ms(Stopwatch.GetTimestamp() - swizzleStarted);
                var image = _images[_next];
                if (image == null || image.GetWidth() != info.Width || image.GetHeight() != info.Height)
                {
                    image = Image.CreateFromData(info.Width, info.Height, false, Image.Format.Rgba8, _buffer);
                    _images[_next] = image;
                }
                else
                {
                    image.SetData(info.Width, info.Height, false, Image.Format.Rgba8, _buffer);
                }

                _next = (_next + 1) % Ring;
                _workerSequence = info.Sequence;
                return new Filled
                {
                    Image = image, Info = info, WorkerMs = Ms(Stopwatch.GetTimestamp() - started), SwizzleMs = swizzleMs,
                };
            }
        }

        private MediaSfuNativePluginRemoteVideoFrameInfo ReadInfo()
        {
            if (!IsLocal)
            {
                return _engine.GetRemoteVideoFrameInfo(ProducerId, false);
            }

#if MEDIASFU_DEVICE_OPS
            var local = _engine.GetLocalVideoFrameInfo();
            return new MediaSfuNativePluginRemoteVideoFrameInfo
            {
                Available = local.Available && local.Active,
                Sequence = local.Sequence,
                Width = local.Width,
                Height = local.Height,
                Rotation = local.Rotation,
                TimestampNs = local.TimestampNs,
                ByteCount = local.ByteCount,
                RemoteProducerId = LocalProducerId,
            };
#else
            return null;
#endif
        }

        private int Copy(byte[] buffer)
        {
#if MEDIASFU_DEVICE_OPS
            if (IsLocal)
            {
                return _engine.CopyLocalVideoFrame(buffer);
            }
#endif
            return _engine.CopyRemoteVideoFrame(ProducerId, buffer);
        }

        // Main thread: hand the filled Image to the renderer.
        private bool Show(Filled filled, out MediaSfuNativePluginRemoteVideoFrameInfo info)
        {
            info = filled?.Info;
            if (filled == null)
            {
                return false;
            }

            var started = Stopwatch.GetTimestamp();
            if (!HasFrame || Width != info.Width || Height != info.Height)
            {
                // SetImage (not Update) when the size changes: Update needs the same size and format.
                Texture.SetImage(filled.Image);
                Width = info.Width;
                Height = info.Height;
            }
            else
            {
                Texture.Update(filled.Image);
            }

            _mainMsTotal += Ms(Stopwatch.GetTimestamp() - started);
            _workerMsTotal += filled.WorkerMs;
            _swizzleMsTotal += filled.SwizzleMs;
            if (_sequence >= 0 && info.Sequence > _sequence + 1)
            {
                _skipped += info.Sequence - _sequence - 1;
            }

            _frames++;
            _sequence = info.Sequence;
            return true;
        }

        private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

        /// <summary>B,G,R,A to R,G,B,A in place: swaps bytes 0 and 2 of every pixel, 32 or 16 bytes at a time.</summary>
        public static void BgraToRgbaInPlace(Span<byte> data)
        {
            var i = 0;
            if (Avx2.IsSupported && data.Length >= 32)
            {
                // vpshufb shuffles within each 128-bit lane; the mask repeats every 4 bytes, so lanes don't matter.
                var mask = Vector256.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15,
                    2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
                var vectors = MemoryMarshal.Cast<byte, Vector256<byte>>(data);
                for (var v = 0; v < vectors.Length; v++)
                {
                    vectors[v] = Avx2.Shuffle(vectors[v], mask);
                }

                i = vectors.Length * 32;
            }
            else if (Vector128.IsHardwareAccelerated && data.Length >= 16)
            {
                // Ssse3 pshufb on x64, tbl on Arm64.
                var mask = Vector128.Create((byte)2, 1, 0, 3, 6, 5, 4, 7, 10, 9, 8, 11, 14, 13, 12, 15);
                var vectors = MemoryMarshal.Cast<byte, Vector128<byte>>(data);
                for (var v = 0; v < vectors.Length; v++)
                {
                    vectors[v] = Vector128.Shuffle(vectors[v], mask);
                }

                i = vectors.Length * 16;
            }

            for (; i + 3 < data.Length; i += 4)
            {
                (data[i], data[i + 2]) = (data[i + 2], data[i]);
            }
        }
    }

    /// <summary>Shared resources for showing MediaSFU video.</summary>
    public static class MediaSfuVideo
    {
        public const string BgraShaderPath = "res://addons/mediasfu/mediasfu_bgra.gdshader";

        private static ShaderMaterial _bgraMaterial;

        /// <summary>
        /// A CanvasItem material that swaps red and blue, for textures made with <see cref="MediaSfuSwizzle.Shader"/>.
        /// One shared instance; assign it to any TextureRect or Sprite2D that shows remote video.
        /// </summary>
        public static ShaderMaterial BgraMaterial
        {
            get
            {
                if (_bgraMaterial == null || !GodotObject.IsInstanceValid(_bgraMaterial))
                {
                    _bgraMaterial = new ShaderMaterial { Shader = GD.Load<Shader>(BgraShaderPath) };
                }

                return _bgraMaterial;
            }
        }
    }
}
