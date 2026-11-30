namespace SearchServer.Threading;

/// <summary>
/// Fixed-size thread pool built on dedicated <see cref="Thread"/>s and a ring-buffer task queue
/// with <see cref="Monitor.Wait(object)"/> / <see cref="Monitor.Pulse(object)"/>.
/// </summary>
/// <remarks>
/// <para>Synchronization:</para>
/// <list type="bullet">
/// <item><c>_queueLock</c> guards <c>_queue</c>, <c>_head</c>, <c>_count</c> and <c>_shuttingDown</c>.
/// Idle workers wait on it; <see cref="Enqueue"/> pulses one worker, <see cref="Dispose"/> pulses all.</item>
/// <item><c>_completionLock</c> guards <c>_pending</c> (queued + running tasks) and <c>_errors</c>.
/// <see cref="WaitAll"/> waits on it; the worker that brings <c>_pending</c> to zero pulses all waiters.</item>
/// </list>
/// <para>Two separate monitors are used so that a pulse meant for a worker never wakes a
/// <see cref="WaitAll"/> caller instead (and vice versa). Lock order, where both are held: queue, then completion.</para>
/// <para>Invariants: <c>_pending</c> is incremented before a task becomes visible in the queue and decremented
/// only after it has finished, so <see cref="WaitAll"/> never returns while work is outstanding.
/// A task's exception never kills its worker: it is stored and rethrown by <see cref="WaitAll"/>.</para>
/// <para><see cref="WaitAll"/> and <see cref="Dispose"/> must not be called from a pool thread (deadlock).</para>
/// </remarks>
public sealed class FixedThreadPool : IDisposable
{
    private const int InitialQueueCapacity = 64;

    private readonly object _queueLock = new();
    private readonly object _completionLock = new();
    private readonly Thread[] _threads;
    private readonly List<Exception> _errors = [];

    private Action?[] _queue = new Action?[InitialQueueCapacity];
    private int _head;
    private int _count;
    private bool _shuttingDown;
    private int _pending;

    public FixedThreadPool(int threadCount, string name = "pool-worker")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threadCount, 1);

        _threads = new Thread[threadCount];
        for (var i = 0; i < threadCount; i++)
        {
            _threads[i] = new Thread(WorkerLoop) { IsBackground = true, Name = $"{name}-{i}" };
        }

        foreach (var thread in _threads)
        {
            thread.Start();
        }
    }

    public int ThreadCount => _threads.Length;

    public void Enqueue(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);

        lock (_queueLock)
        {
            ObjectDisposedException.ThrowIf(_shuttingDown, this);

            lock (_completionLock)
            {
                _pending++;
            }

            if (_count == _queue.Length)
            {
                GrowQueue();
            }

            _queue[(_head + _count) % _queue.Length] = work;
            _count++;
            Monitor.Pulse(_queueLock);
        }
    }

    /// <summary>
    /// Blocks until every enqueued task has finished. If any task threw, rethrows all their exceptions
    /// as an <see cref="AggregateException"/> and clears them.
    /// </summary>
    public void WaitAll()
    {
        lock (_completionLock)
        {
            while (_pending > 0)
            {
                Monitor.Wait(_completionLock);
            }

            if (_errors.Count > 0)
            {
                var exception = new AggregateException(_errors);
                _errors.Clear();
                throw exception;
            }
        }
    }

    /// <summary>Stops accepting tasks, lets workers drain the queue, and joins all threads.</summary>
    public void Dispose()
    {
        lock (_queueLock)
        {
            if (_shuttingDown)
            {
                return;
            }

            _shuttingDown = true;
            Monitor.PulseAll(_queueLock);
        }

        foreach (var thread in _threads)
        {
            thread.Join();
        }
    }

    private void WorkerLoop()
    {
        while (true)
        {
            Action work;
            lock (_queueLock)
            {
                while (_count == 0 && !_shuttingDown)
                {
                    Monitor.Wait(_queueLock);
                }

                if (_count == 0)
                {
                    // Shutting down and the queue is drained.
                    return;
                }

                work = _queue[_head] ?? throw new InvalidOperationException("Task queue is corrupted.");
                _queue[_head] = null;
                _head = (_head + 1) % _queue.Length;
                _count--;
            }

            try
            {
                work();
            }
            catch (Exception exception)
            {
                lock (_completionLock)
                {
                    _errors.Add(exception);
                }
            }
            finally
            {
                lock (_completionLock)
                {
                    _pending--;
                    if (_pending == 0)
                    {
                        Monitor.PulseAll(_completionLock);
                    }
                }
            }
        }
    }

    /// <summary>Doubles the ring buffer, unrolling it so that the head is at index 0. Caller holds <c>_queueLock</c>.</summary>
    private void GrowQueue()
    {
        var grown = new Action?[_queue.Length * 2];
        for (var i = 0; i < _count; i++)
        {
            grown[i] = _queue[(_head + i) % _queue.Length];
        }

        _queue = grown;
        _head = 0;
    }
}
