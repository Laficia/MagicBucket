using System;

namespace SrankFlag;

// Every delayed action belongs to the trip that scheduled it. A stop invalidates
// pending ticks even if another trip starts before they run.
internal sealed class TravelSchedule(Action<Action, TimeSpan> enqueue, Func<bool> ready, Action<Exception> onError)
{
    internal int Generation { get; private set; }
    internal bool Halted { get; private set; }

    internal void Stop()
    {
        Halted = true;
        Generation++;
    }

    internal void Resume() => Halted = false;

    // Delayed frames may skip the exact 60-second tick. Never repeat the retry
    // or dispatch it after the wait has expired.
    internal static (int Remaining, bool CrossedMinute) AdvanceWait(int limit, int previous, TimeSpan elapsed)
    {
        int remaining = Math.Max(0, limit - (int)elapsed.TotalSeconds);
        return (remaining, previous > 60 && remaining is > 0 and <= 60);
    }

    internal void Schedule(Action action, TimeSpan delay)
    {
        if (Halted) return;
        int generation = Generation;
        enqueue(() =>
        {
            if (generation != Generation || Halted) return;
            try
            {
                if (ready() && generation == Generation && !Halted) action();
            }
            catch (Exception error)
            {
                // A failed action may already have sent a game command. Never replay it.
                if (generation == Generation) onError(error);
            }
        }, delay);
    }

    internal void WaitUntil(Func<bool> condition, Action then, Action? timeout, int retries, int intervalMs)
    {
        var interval = TimeSpan.FromMilliseconds(intervalMs);
        int generation = Generation;
        Schedule(Poll, interval);

        void Poll()
        {
            bool met;
            try { met = condition(); }
            catch { met = false; }
            if (generation != Generation || Halted) return;
            if (met) then();
            else if (retries-- > 0) Schedule(Poll, interval);
            else timeout?.Invoke();
        }
    }
}
