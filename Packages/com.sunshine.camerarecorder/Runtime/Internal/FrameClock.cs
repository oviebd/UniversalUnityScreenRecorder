namespace SunShine.CameraRecorder
{
    /// <summary>
    /// Decides when a frame is due and gives it a timestamp from a real clock.
    /// Time spent paused is removed.
    /// </summary>
    internal struct FrameClock
    {
        // Due times are aligned to the game's own frames, starting with the second capture. Those
        // frames still arrive a few milliseconds early or late, so slightly early ones count.
        const double EarlyTolerance = 0.25;

        // Phones deliver frames unevenly. After a late frame, the next one may catch up on this many.
        const long MaxBehind = 1;

        double _origin;
        double _interval;
        double _pausedTotal;
        double _pausedAt;
        double _lastTimestamp;
        double _firstCapture;
        double _gridStart;
        long _nextIndex;
        int _captures;
        bool _paused;

        /// <summary>Frames the game loop was too slow to offer.</summary>
        public long MissedFrames { get; private set; }

        public void Start(double now, int frameRate)
        {
            this = default;
            _origin = now;
            _interval = 1.0 / frameRate;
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
            if (_captures == 0)
            {
                // The first frame covers the time since Start, while the encoder was opening.
                // Every later timestamp is the real capture time.
                _captures = 1;
                _firstCapture = elapsed;
                return true;
            }

            double since = elapsed - (_captures == 1 ? _firstCapture : _gridStart);
            long index = (long)System.Math.Floor(since / _interval + EarlyTolerance);
            long due = _captures == 1 ? 1 : _nextIndex;
            if (index < due || elapsed <= _lastTimestamp) return false;

            if (_captures == 1)
            {
                MissedFrames += index - due;
                _captures = 2;
                _gridStart = elapsed;
                _nextIndex = 1;
            }
            else
            {
                long missed = System.Math.Max(0, index - due - MaxBehind);
                MissedFrames += missed;
                _nextIndex = due + missed + 1;
            }
            _lastTimestamp = elapsed;
            timestamp = elapsed;
            return true;
        }
    }
}
