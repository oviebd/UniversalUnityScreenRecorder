namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Decides when a frame is due and gives it a timestamp from a real clock.
    /// Time spent paused is removed.
    /// </summary>
    internal struct FrameClock
    {
        // A game running at a multiple of the recording rate lands a hair before or after each
        // due time. Accepting frames slightly early keeps the spacing even.
        const double EarlyTolerance = 0.25;

        double _origin;
        double _interval;
        double _pausedTotal;
        double _pausedAt;
        double _lastTimestamp;
        long _nextIndex;
        bool _paused;

        /// <summary>Frames the game loop was too slow to offer.</summary>
        public long MissedFrames { get; private set; }

        public void Start(double now, int frameRate)
        {
            this = default;
            _origin = now;
            _interval = 1.0 / frameRate;
            _lastTimestamp = -1;
        }

        public void Pause(double now)
        {
            if (_paused) return;
            _paused = true;
            _pausedAt = now;
        }

        public void Resume(double now)
        {
            if (!_paused) return;
            _paused = false;
            _pausedTotal += now - _pausedAt;
        }

        /// <summary>Recorded time so far, without pauses.</summary>
        public double Elapsed(double now) => (_paused ? _pausedAt : now) - _origin - _pausedTotal;

        public bool TryTick(double now, out double timestamp)
        {
            timestamp = 0;
            if (_paused) return false;

            double elapsed = Elapsed(now);
            long index = (long)System.Math.Floor(elapsed / _interval + EarlyTolerance);
            if (index < _nextIndex) return false;

            // The first frame covers the time since Start, while the encoder was opening.
            // Every later timestamp is the real capture time.
            bool first = _lastTimestamp < 0;
            timestamp = first ? 0 : elapsed;
            if (!first && timestamp <= _lastTimestamp) return false;

            if (!first) MissedFrames += index - _nextIndex;
            _nextIndex = index + 1;
            _lastTimestamp = timestamp;
            return true;
        }
    }
}
