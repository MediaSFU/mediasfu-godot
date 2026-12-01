using Godot;

namespace MediaSFU.Godot
{
    /// <summary>
    /// A TextureRect for MediaSFU remote video. With <see cref="BgraSource"/> on (the default), it uses the shared
    /// BGRA material, so a texture from <see cref="MediaSfuRoom.RemoteVideoAdded"/> shows with correct colours.
    /// </summary>
    [GlobalClass]
    public partial class MediaSfuVideoRect : TextureRect
    {
        private bool _bgraSource = true;

        public MediaSfuVideoRect()
        {
            ExpandMode = ExpandModeEnum.IgnoreSize;
            StretchMode = StretchModeEnum.KeepAspectCentered;
        }

        /// <summary>True for textures made with <see cref="MediaSfuSwizzle.Shader"/> (the room's default).</summary>
        [Export]
        public bool BgraSource
        {
            get => _bgraSource;
            set
            {
                _bgraSource = value;
                Material = value ? MediaSfuVideo.BgraMaterial : null;
            }
        }

        public override void _Ready()
        {
            Material = _bgraSource ? MediaSfuVideo.BgraMaterial : null;
        }
    }
}
