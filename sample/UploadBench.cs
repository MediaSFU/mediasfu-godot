using System;
using System.Diagnostics;
using System.Globalization;
using Godot;
using MediaSFU.Godot;

namespace MediaSfuGodotSample
{
    /// <summary>
    /// Measures the main-thread cost of showing one 1280x720 BGRA frame per process frame, without a call: CPU swizzle
    /// (scalar vs SIMD) and the upload paths. Run: Godot --path . res://sample/UploadBench.tscn [-- --frames=300]
    /// With the Forward+ or Mobile renderer it also measures a RenderingDevice texture in B8G8R8A8 (no swizzle at all).
    /// </summary>
    public partial class UploadBench : Control
    {
        private const int Width = 1280;
        private const int Height = 720;
        private int _frames = 300;
        private byte[] _bgra;
        private byte[] _work;
        private Image _image;
        private ImageTexture _texture;
        private TextureRect _view;
        private int _phase;
        private int _count;
        private double _total;
        private Rid _rdTexture;
        private RenderingDevice _rd;
        private Texture2Drd _rdWrapper;
        private readonly System.Collections.Generic.List<string> _results = new System.Collections.Generic.List<string>();

        public override void _Ready()
        {
            foreach (var argument in OS.GetCmdlineUserArgs())
            {
                if (argument.StartsWith("--frames=", StringComparison.Ordinal))
                {
                    _frames = int.Parse(argument.Substring(9), CultureInfo.InvariantCulture);
                }
            }

            _bgra = new byte[Width * Height * 4];
            var random = new Random(1);
            random.NextBytes(_bgra);
            _work = new byte[_bgra.Length];
            _image = Image.CreateFromData(Width, Height, false, Image.Format.Rgba8, _bgra);
            _texture = ImageTexture.CreateFromImage(_image);
            _view = new MediaSfuVideoRect { Texture = _texture, AnchorRight = 1, AnchorBottom = 1 };
            AddChild(_view);
            _rd = RenderingServer.GetRenderingDevice();
            GD.Print($"[Bench] renderer {RenderingServer.GetCurrentRenderingMethod()}, RenderingDevice {(_rd != null)}, " +
                     $"AVX2 {System.Runtime.Intrinsics.X86.Avx2.IsSupported}, frames per case {_frames}.");
        }

        public override void _Process(double delta)
        {
            var names = new[] { "scalar swizzle", "SIMD swizzle", "Image.SetData + ImageTexture.Update", "RenderingServer.Texture2DUpdate",
                "RenderingDevice.TextureUpdate (B8G8R8A8)", "Image.SetData alone", "ImageTexture.Update alone" };
            if (_phase == 4 && _rd == null) { _phase = 5; }
            if (_phase >= names.Length)
            {
                Finish();
                return;
            }

            Buffer.BlockCopy(_bgra, 0, _work, 0, _bgra.Length);
            var started = Stopwatch.GetTimestamp();
            switch (_phase)
            {
                case 0:
                    ScalarSwizzle(_work);
                    break;
                case 1:
                    MediaSfuRemoteVideoTexture.BgraToRgbaInPlace(_work);
                    break;
                case 2:
                    _image.SetData(Width, Height, false, Image.Format.Rgba8, _work);
                    _texture.Update(_image);
                    break;
                case 3:
                    _image.SetData(Width, Height, false, Image.Format.Rgba8, _work);
                    RenderingServer.Texture2DUpdate(_texture.GetRid(), _image, 0);
                    break;
                case 5:
                    _image.SetData(Width, Height, false, Image.Format.Rgba8, _work);
                    break;
                case 6:
                    _texture.Update(_image);
                    break;
                case 4:
                    EnsureRdTexture();
                    _rd.TextureUpdate(_rdTexture, 0, _work);
                    break;
            }

            _total += (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            _count++;
            if (_count == _frames)
            {
                var line = string.Format(CultureInfo.InvariantCulture, "{0}: {1:0.00} ms per 1280x720 frame", names[_phase], _total / _count);
                GD.Print("[Bench] " + line);
                _results.Add(line);
                _phase++;
                _count = 0;
                _total = 0;
            }
        }

        private void EnsureRdTexture()
        {
            if (_rdTexture.IsValid)
            {
                return;
            }

            var format = new RDTextureFormat
            {
                Width = Width,
                Height = Height,
                Format = RenderingDevice.DataFormat.B8G8R8A8Unorm,
                UsageBits = RenderingDevice.TextureUsageBits.SamplingBit | RenderingDevice.TextureUsageBits.CanUpdateBit,
            };
            _rdTexture = _rd.TextureCreate(format, new RDTextureView(), new Godot.Collections.Array<byte[]> { _bgra });
            _rdWrapper = new Texture2Drd { TextureRdRid = _rdTexture };
            _view.Texture = _rdWrapper;
            ((MediaSfuVideoRect)_view).BgraSource = false;
        }

        private void Finish()
        {
            SetProcess(false);
            GD.Print("[Bench] done");
            GetTree().Quit();
        }

        private static void ScalarSwizzle(byte[] data)
        {
            var pixels = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(data.AsSpan());
            for (var i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                pixels[i] = (p & 0xFF00FF00u) | ((p >> 16) & 0xFFu) | ((p & 0xFFu) << 16);
            }
        }
    }
}
