using System;
using System.Collections.Generic;

namespace DVRAT
{
    /// <summary>
    /// Sends sound packets at the pace they play. A track's reader runs up to its buffer ahead of the speakers, and sent
    /// at once, that burst overflowed the other players' <see cref="JitterBuffer"/>. Thread-safe: pushed on the reader
    /// thread, sent on the main thread.
    /// </summary>
    public class AudioPacer
    {
        /// <summary>Above this much waiting, the oldest is dropped, e.g. after a long hitch.</summary>
        public const double MaxQueuedSeconds = 4;

        // At most this many go out in one pump, so a late frame does not flood the others.
        public const double MaxBurstPackets = 3;

        private readonly Queue<Packet> _queue = new Queue<Packet>();
        private readonly object _lock = new object();
        private readonly double _packetMs;
        private readonly int _maxQueued;
        private uint _epoch;
        private double _credit;
        private long _lastPumpMs = -1;
        private bool _scheduled;

        /// <param name="packetMs">How long one packet plays.</param>
        public AudioPacer(double packetMs)
        {
            _packetMs = packetMs;
            _maxQueued = (int)Math.Ceiling(MaxQueuedSeconds * 1000 / packetMs);
        }

        public int Count
        {
            get { lock (_lock) return _queue.Count; }
        }

        /// <summary>A new epoch drops what still waits of the last one.</summary>
        /// <returns>True when no pump is scheduled, so the caller schedules <see cref="Pump"/>.</returns>
        public bool Push(uint epoch, uint seq, byte[] data)
        {
            lock (_lock)
            {
                if (epoch != _epoch)
                {
                    _epoch = epoch;
                    _queue.Clear();
                    _lastPumpMs = -1;
                }
                _queue.Enqueue(new Packet { Epoch = epoch, Seq = seq, Data = data });
                while (_queue.Count > _maxQueued)
                    _queue.Dequeue();
                if (_scheduled) return false;
                _scheduled = true;
                return true;
            }
        }

        /// <summary>Sends what is due at <paramref name="nowMs"/>, the first packet at once.</summary>
        /// <returns>True while packets wait, so the caller pumps again next frame.</returns>
        public bool Pump(long nowMs, Action<uint, uint, byte[]> send)
        {
            var due = new List<Packet>();
            bool more;
            lock (_lock)
            {
                if (_lastPumpMs < 0)
                    _credit = 1;
                else
                    _credit = Math.Min(MaxBurstPackets, _credit + (nowMs - _lastPumpMs) / _packetMs);
                _lastPumpMs = nowMs;
                while (_credit >= 1 && _queue.Count > 0)
                {
                    due.Add(_queue.Dequeue());
                    _credit -= 1;
                }
                more = _queue.Count > 0;
                _scheduled = more;
                // Idle until the next push, which then goes out at once.
                if (!more) _lastPumpMs = -1;
            }
            foreach (var packet in due)
                send(packet.Epoch, packet.Seq, packet.Data);
            return more;
        }

        private struct Packet
        {
            public uint Epoch;
            public uint Seq;
            public byte[] Data;
        }
    }
}
