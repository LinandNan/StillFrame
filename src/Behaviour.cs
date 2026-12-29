using System;

namespace StillFrame
{
    internal enum Cover { Desktop, Idle, Disconnected, Preview }
    internal enum Connection { Unknown, Disconnected, Connected }

    // A single dispatcher owns these transitions. All timestamps are monotonic milliseconds.
    internal sealed class Behaviour
    {
        private long resetAt;
        private long pauseUntil;
        private long uncertainAt = -1;
        public long IdleMs = 300000;
        public bool WatchUU = true;
        public bool Unavailable { get; private set; }
        public Cover Mode { get; private set; }
        public bool Remote { get; private set; }
        public DateTime? LastConnected { get; private set; }
        public DateTime? LastDisconnected { get; private set; }
        public bool Paused { get { return pauseUntil != 0; } }
        public long RemainingPause(long now) { return Math.Max(0, pauseUntil - now); }

        public Behaviour(long now) { resetAt = now; }

        public void Return(long now)
        {
            Mode = Cover.Desktop;
            resetAt = now;
        }

        public void Preview(long now)
        {
            if (Unavailable) return;
            if (Mode != Cover.Desktop) Return(now);
            else Mode = Cover.Preview;
        }

        public void Pause(long now, long duration)
        {
            pauseUntil = duration == 0 ? 0 : now + duration;
            Return(now);
        }

        public void SetUnavailable(long now, bool unavailable)
        {
            Unavailable = unavailable;
            Return(now);
            Remote = false;
            uncertainAt = -1;
        }

        public void Observe(long now, Connection state)
        {
            if (!WatchUU || Unavailable)
            {
                Remote = false;
                uncertainAt = -1;
                return;
            }
            if (state == Connection.Unknown)
            {
                // A failed reading never stands in for a disconnect event.
                if (uncertainAt < 0) uncertainAt = now;
                if (Remote && now - uncertainAt >= 15000)
                {
                    Remote = false;
                    if (Mode == Cover.Desktop) resetAt = now;
                }
                return;
            }
            uncertainAt = -1;
            bool wasRemote = Remote;
            Remote = state == Connection.Connected;
            if (Remote && !wasRemote)
            {
                LastConnected = DateTime.Now;
                Return(now);
            }
            if (!Remote && wasRemote)
            {
                LastDisconnected = DateTime.Now;
                if (!Paused && Mode != Cover.Preview) Mode = Cover.Disconnected;
            }
        }

        public long IdleFor(long now, long systemIdle)
        {
            return Math.Max(0, Math.Min(systemIdle, now - resetAt));
        }

        public void Tick(long now, long systemIdle)
        {
            if (Paused && now >= pauseUntil) Pause(now, 0);
            if (Paused || Unavailable || Remote || Mode != Cover.Desktop) return;
            if (IdleFor(now, systemIdle) >= IdleMs) Mode = Cover.Idle;
        }
    }

    // Ignore the mouse release from the preview button, cursor warps when UU restores
    // a monitor, and minor sensor jitter. A click or key press always exits immediately.
    internal sealed class MotionGate
    {
        private long after;
        private int x, y;
        public void Arm(long now, int x0, int y0, int guard)
        {
            after = now + guard;
            x = x0; y = y0;
        }
        public bool Moved(long now, int px, int py)
        {
            if (now < after)
            {
                x = px; y = py;
                return false;
            }
            long dx = (long)px - x;
            long dy = (long)py - y;
            return dx * dx + dy * dy >= 12 * 12;
        }
    }
}
