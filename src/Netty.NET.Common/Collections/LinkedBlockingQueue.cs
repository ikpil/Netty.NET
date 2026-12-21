using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Netty.NET.Common.Internal;

namespace Netty.NET.Common.Collections;

// CLR adapter for the JDK queue used by Netty executors. A shared monitor keeps
// offer/poll/peek/remove atomic without draining and rebuilding a live queue.
public class LinkedBlockingQueue<T> : IQueue<T>, IBlockingQueue<T>
{
    private readonly object gate = new();
    private readonly LinkedList<T> queue = new();
    private readonly int capacity;
    private readonly IEqualityComparer<T> comparer;
    private int count;
    private ManualResetEvent notEmpty;

    public LinkedBlockingQueue(int boundedCapacity)
        : this(boundedCapacity, EqualityComparer<T>.Default)
    {
    }

    public LinkedBlockingQueue(int boundedCapacity, IEqualityComparer<T> comparer)
    {
        if (boundedCapacity <= 0)
        {
            throw new ArgumentException("capacity must be positive", nameof(boundedCapacity));
        }
        ArgumentNullException.ThrowIfNull(comparer);

        capacity = boundedCapacity;
        this.comparer = comparer;
    }

    // CLR compatibility overload: import the supplied collection's initial FIFO
    // snapshot. The adapter owns subsequent queue mutations and synchronization.
    public LinkedBlockingQueue(IProducerConsumerCollection<T> collection, int boundedCapacity)
        : this(boundedCapacity)
    {
        ArgumentNullException.ThrowIfNull(collection);

        foreach (T item in collection.ToArray())
        {
            Add(item);
        }
    }

    public int Size()
    {
        return Volatile.Read(ref count);
    }

    public bool IsEmpty()
    {
        return Size() == 0;
    }

    public bool TryEnqueue(T item)
    {
        if (item is null)
        {
            throw new ArgumentNullException(nameof(item));
        }

        using (UninterruptibleMonitor.Enter(gate))
        {
            if (queue.Count >= capacity)
            {
                return false;
            }

            queue.AddLast(item);
            Volatile.Write(ref count, queue.Count);
            if (queue.Count == 1)
            {
                notEmpty?.Set();
            }

            return true;
        }
    }

    public void Add(T item)
    {
        if (!TryEnqueue(item))
        {
            throw new InvalidOperationException("Queue full");
        }
    }

    public bool TryDequeue(out T item)
    {
        return TryTake(out item);
    }

    public bool TryTake(out T item)
    {
        using (UninterruptibleMonitor.Enter(gate))
        {
            return Poll(out item);
        }
    }

    private bool Poll(out T item)
    {
        var head = queue.First;
        if (head == null)
        {
            item = default;
            return false;
        }

        item = head.Value;
        queue.RemoveFirst();
        Volatile.Write(ref count, queue.Count);
        return true;
    }

    public bool TryPeek(out T item)
    {
        using (UninterruptibleMonitor.Enter(gate))
        {
            var head = queue.First;
            if (head == null)
            {
                item = default;
                return false;
            }

            item = head.Value;
            return true;
        }
    }

    public virtual bool TryRemove(T item)
    {
        if (item is null)
        {
            return false;
        }

        using (UninterruptibleMonitor.Enter(gate))
        {
            var node = queue.First;

            while (node != null && !comparer.Equals(node.Value, item))
            {
                node = node.Next;
            }

            if (node == null)
            {
                return false;
            }

            queue.Remove(node);
            Volatile.Write(ref count, queue.Count);
            return true;
        }
    }

    public T Take()
    {
        // JDK take/lockInterruptibly observes a pending interrupt even if the
        // queue is populated. CLR only exposes it at an interruptible wait.
        Thread.Sleep(0);

        while (true)
        {
            lock (gate)
            {
                if (Poll(out T item))
                {
                    return item;
                }

                PrepareWait();
            }

            notEmpty.WaitOne();
        }
    }

    public bool TryTake(out T item, TimeSpan timeout)
    {
        Thread.Sleep(0);
        long started = Stopwatch.GetTimestamp();

        while (true)
        {
            int millis;

            lock (gate)
            {
                if (Poll(out item))
                {
                    return true;
                }

                long elapsed = Stopwatch.GetElapsedTime(started).Ticks;
                if (timeout.Ticks <= elapsed)
                {
                    return false;
                }

                long remaining = timeout.Ticks - elapsed;
                millis = (int)Math.Min(int.MaxValue, 1 + (remaining - 1) / TimeSpan.TicksPerMillisecond);
                PrepareWait();
            }

            notEmpty.WaitOne(millis);
        }
    }

    // Keep interruption outside the queue monitor. On .NET 11 an interrupt after Pulse
    // can leave Monitor.Wait without ownership of the lock it must release.
    private void PrepareWait()
    {
        if (notEmpty == null)
        {
            notEmpty = new ManualResetEvent(false);
        }
        else
        {
            notEmpty.Reset();
        }
    }

    public void Clear()
    {
        using (UninterruptibleMonitor.Enter(gate))
        {
            queue.Clear();
            Volatile.Write(ref count, 0);
        }
    }
}
