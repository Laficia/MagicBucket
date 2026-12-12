using System;

namespace SrankFlag;

// A refresh can change hundreds of records. Outside a batch, persist immediately.
internal sealed class BatchedSave(Action write)
{
    private readonly Action save = write;
    private int depth;
    private bool dirty;

    internal IDisposable Defer()
    {
        lock (this) depth++;
        return new Scope(this);
    }

    internal void Request()
    {
        lock (this)
        {
            if (depth == 0) save();
            else dirty = true;
        }
    }

    private sealed class Scope(BatchedSave owner) : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            lock (owner)
            {
                if (disposed) return;
                disposed = true;
                if (--owner.depth != 0 || !owner.dirty) return;
                owner.dirty = false;
                owner.save();
            }
        }
    }
}
