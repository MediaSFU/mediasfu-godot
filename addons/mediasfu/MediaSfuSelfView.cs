using System;
using Godot;
using Godot.Collections;

namespace MediaSFU.Godot
{
    /// <summary>
    /// Shows the local camera through Godot's <see cref="CameraServer"/>, mirrored like a video call self-view.
    /// On Windows prefer <c>MediaSfuRoom.LocalVideoAdded</c>, the picture that is really sent. This one opens the camera a second time through the OS (Windows shares
    /// a camera between readers). Which camera the bridge sends is not reported by the bridge: on Windows it is capture
    /// device 0. Set <see cref="CameraName"/> to show that camera when it isn't Godot's first feed.
    /// <para>Godot 4.7.2 on Windows listed no camera feeds in testing; there this emits <see cref="FeedUnavailable"/>
    /// after <see cref="FeedTimeoutSeconds"/>.</para>
    /// </summary>
    [GlobalClass]
    public partial class MediaSfuSelfView : TextureRect
    {
        [Signal] public delegate void FeedStartedEventHandler(string cameraName, int width, int height);
        [Signal] public delegate void FeedUnavailableEventHandler(string reason);

        /// <summary>Part of the camera's name to pick (case-insensitive). Empty: Godot's first camera feed.</summary>
        [Export] public string CameraName { get; set; } = string.Empty;

        /// <summary>Wanted capture width; the closest format the camera offers is used.</summary>
        [Export] public int PreferredWidth { get; set; } = 640;

        [Export] public bool Mirror { get; set; } = true;

        private CameraFeed _feed;
        private bool _wanted;
        private bool _waitingForFeeds;
        private double _waitedSeconds;
        private bool _reportedUnavailable;

        /// <summary>Seconds to wait for Godot to list the cameras before reporting <see cref="FeedUnavailable"/>.</summary>
        [Export] public double FeedTimeoutSeconds { get; set; } = 5;

        public MediaSfuSelfView()
        {
            ExpandMode = ExpandModeEnum.IgnoreSize;
            StretchMode = StretchModeEnum.KeepAspectCentered;
        }

        /// <summary>The camera shown, or empty.</summary>
        public string ActiveCameraName => _feed?.GetName() ?? string.Empty;

        /// <summary>Frames the feed delivered since it started.</summary>
        public long FramesReceived { get; private set; }

        public bool Active => _feed != null && _feed.FeedIsActive;

        /// <summary>Starts or stops the camera preview.</summary>
        public void SetActive(bool on)
        {
            _wanted = on;
            if (on)
            {
                Start();
            }
            else
            {
                Stop();
            }
        }

        public override void _ExitTree()
        {
            Stop();
            if (_waitingForFeeds)
            {
                CameraServer.CameraFeedsUpdated -= OnFeedsUpdated;
                CameraServer.CameraFeedAdded -= OnFeedAdded;
                _waitingForFeeds = false;
            }
        }

        public override void _Process(double delta)
        {
            // Godot lists cameras asynchronously, and not every platform reports when the list is ready.
            if (!_wanted || _feed != null || _reportedUnavailable)
            {
                return;
            }

            if (CameraServer.GetFeedCount() > 0)
            {
                OpenFeed();
                return;
            }

            _waitedSeconds += delta;
            if (_waitedSeconds >= FeedTimeoutSeconds)
            {
                ReportUnavailable($"No camera feeds after {FeedTimeoutSeconds:0} s (CameraServer found none).");
            }
        }

        private void Start()
        {
            if (Active)
            {
                return;
            }

            _waitedSeconds = 0;
            _reportedUnavailable = false;

            if (!CameraServer.MonitoringFeeds)
            {
                // Feeds are enumerated asynchronously once monitoring starts.
                if (!_waitingForFeeds)
                {
                    _waitingForFeeds = true;
                    CameraServer.CameraFeedsUpdated += OnFeedsUpdated;
                    CameraServer.CameraFeedAdded += OnFeedAdded;
                }

                CameraServer.MonitoringFeeds = true;
            }

            if (CameraServer.GetFeedCount() > 0)
            {
                OpenFeed();
            }
        }

        private void OnFeedsUpdated()
        {
            if (_wanted && _feed == null && !_reportedUnavailable)
            {
                OpenFeed();
            }
        }

        private void OnFeedAdded(long id) => OnFeedsUpdated();

        private void ReportUnavailable(string reason)
        {
            _reportedUnavailable = true;
            EmitSignal(SignalName.FeedUnavailable, reason);
        }

        private void OpenFeed()
        {
            CameraFeed chosen = null;
            var names = new System.Collections.Generic.List<string>();
            foreach (var feed in CameraServer.Feeds())
            {
                names.Add(feed.GetName());
                if (chosen == null && (string.IsNullOrEmpty(CameraName) ||
                                       feed.GetName().IndexOf(CameraName, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    chosen = feed;
                }
            }

            if (chosen == null)
            {
                if (names.Count > 0)
                {
                    ReportUnavailable($"No camera matches '{CameraName}'. Cameras: {string.Join(", ", names)}.");
                }

                return;
            }

            var formats = chosen.Formats;
            var best = -1;
            var bestScore = int.MaxValue;
            for (var i = 0; i < formats.Count; i++)
            {
                var format = formats[i].AsGodotDictionary();
                var width = format.TryGetValue("width", out var w) ? w.AsInt32() : 0;
                var score = Math.Abs(width - PreferredWidth);
                if (width > 0 && score < bestScore)
                {
                    bestScore = score;
                    best = i;
                }
            }

            if (best >= 0)
            {
                chosen.SetFormat(best, new Dictionary());
            }

            _feed = chosen;
            FramesReceived = 0;
            _feed.FrameChanged += OnFrame;
            _feed.FeedIsActive = true;
            Texture = new CameraTexture { CameraFeedId = _feed.GetId(), WhichFeed = CameraServer.FeedImage.RgbaImage };
            FlipH = Mirror;
            var size = best >= 0 ? formats[best].AsGodotDictionary() : new Dictionary();
            EmitSignal(SignalName.FeedStarted, _feed.GetName(),
                size.TryGetValue("width", out var fw) ? fw.AsInt32() : 0,
                size.TryGetValue("height", out var fh) ? fh.AsInt32() : 0);
        }

        private void OnFrame()
        {
            FramesReceived++;
        }

        private void Stop()
        {
            if (_feed != null)
            {
                _feed.FrameChanged -= OnFrame;
                _feed.FeedIsActive = false;
                _feed = null;
            }

            Texture = null;
        }
    }
}
