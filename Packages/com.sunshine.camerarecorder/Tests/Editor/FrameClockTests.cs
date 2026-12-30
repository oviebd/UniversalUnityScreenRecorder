using NUnit.Framework;

namespace SunShine.CameraRecorder.Tests
{
    public class FrameClockTests
    {
        static FrameClock Started(double now = 100, int fps = 30)
        {
            var clock = new FrameClock();
            clock.Start(now, fps);
            return clock;
        }

        [Test]
        public void SixtyHertzGameGivesThirtyEvenFrames()
        {
            FrameClock clock = Started();
            int frames = 0;
            for (int i = 0; i < 600; i++)
                if (clock.TryTick(100 + i / 60.0 + (i % 3 - 1) * 0.001 + 0.001, out _)) frames++;
            Assert.AreEqual(300, frames);
            Assert.AreEqual(0, clock.MissedFrames);
        }

        [TestCase(60, 60)]
        [TestCase(60, 30)]
        [TestCase(60, 24)]
        public void UnsteadyGameLosesNoFrames(int gameRate, int fps)
        {
            // Phones: 60 frames per second on average, but each up to 8 ms early or late.
            var random = new System.Random(3);
            for (int run = 0; run < 50; run++)
            {
                FrameClock clock = Started(fps: fps);
                int frames = 0;
                for (int i = 0; i < gameRate * 10; i++)
                    if (clock.TryTick(100.01 + i / (double)gameRate + (random.NextDouble() - 0.5) * 0.016, out _)) frames++;
                Assert.AreEqual(fps * 10, frames, 2);
                Assert.LessOrEqual(clock.MissedFrames, 1);
            }
        }

        [Test]
        public void SpacingStaysEvenForAnyStartPhase()
        {
            var random = new System.Random(2);
            for (int phase = 0; phase < 50; phase++)
            {
                FrameClock clock = Started();
                double previous = -1;
                int captures = 0;
                for (int i = 0; i < 600; i++)
                {
                    double now = 100.1 + phase * 0.001 + i / 60.0 + random.NextDouble() * 0.004;
                    if (!clock.TryTick(now, out double timestamp)) continue;
                    if (++captures > 2) Assert.AreEqual(1 / 30.0, timestamp - previous, 0.0045);
                    previous = timestamp;
                }
                Assert.AreEqual(0, clock.MissedFrames);
            }
        }

        [Test]
        public void TimestampsAreRealTimeAndStrictlyIncrease()
        {
            FrameClock clock = Started();
            var random = new System.Random(1);
            double now = 100, last = -1;
            bool first = true;
            for (int i = 0; i < 5000; i++)
            {
                now += random.NextDouble() * 0.05;
                if (!clock.TryTick(now, out double timestamp)) continue;
                Assert.Greater(timestamp, last);
                if (!first) Assert.AreEqual(now - 100, timestamp, 1e-9);
                first = false;
                last = timestamp;
            }
        }

        [Test]
        public void FirstFrameCoversEncoderStartup()
        {
            FrameClock clock = Started();
            Assert.IsTrue(clock.TryTick(100.08, out double timestamp));
            Assert.AreEqual(0, timestamp);
            Assert.AreEqual(0, clock.MissedFrames);
        }

        [Test]
        public void PauseIsRemovedFromTimestamps()
        {
            FrameClock clock = Started();
            clock.TryTick(100, out _);
            clock.Pause(101);
            Assert.IsFalse(clock.TryTick(103, out _));
            Assert.AreEqual(1, clock.Elapsed(105), 1e-9);
            clock.Resume(106);
            Assert.IsTrue(clock.TryTick(106.5, out double timestamp));
            Assert.AreEqual(1.5, timestamp, 1e-9);
        }

        [Test]
        public void SlowGameIsCountedAsMissed()
        {
            FrameClock clock = Started(fps: 30);
            clock.TryTick(100, out _);
            clock.TryTick(100.1, out _); // frames 1 and 2 never happened
            Assert.AreEqual(2, clock.MissedFrames);
        }
    }
}
