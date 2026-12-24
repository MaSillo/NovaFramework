using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;

namespace Nova.Framework.Network
{
    // One writer per router. The gate covers the frame write only, never its response.
    internal sealed class PrioritySendGate
    {
        private const int MaxHighBurst = 4;
        private readonly object _gate = new object();
        private readonly LinkedList<UniTaskCompletionSource> _normal = new LinkedList<UniTaskCompletionSource>();
        private readonly LinkedList<UniTaskCompletionSource> _high = new LinkedList<UniTaskCompletionSource>();
        private int _highBurst;
        private bool _writing;
        private bool _draining;

        public UniTask EnterAsync(MessagePriority priority, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            LinkedListNode<UniTaskCompletionSource> waiter;
            lock (_gate)
            {
                if (!_writing && !_draining)
                {
                    _writing = true;
                    return UniTask.CompletedTask;
                }

                var queue = priority == MessagePriority.High ? _high : _normal;
                waiter = queue.AddLast(new UniTaskCompletionSource());
            }
            return WaitAsync(waiter, ct);
        }

        private async UniTask WaitAsync(LinkedListNode<UniTaskCompletionSource> waiter, CancellationToken ct)
        {
            using var registration = ct.Register(() =>
            {
                lock (_gate)
                {
                    if (waiter.List == null) return; // Grant or reset already owns this waiter.
                    waiter.List.Remove(waiter);
                }
                waiter.Value.TrySetCanceled(ct);
            });
            await waiter.Value.Task;
        }

        public void Exit()
        {
            lock (_gate)
            {
                _writing = false;
                if (_draining) return;
                _draining = true;
            }

            // UniTask continuations can finish a synchronous send and re-enter Exit inline.
            // Drain iteratively and always invoke continuations outside the lock.
            while (true)
            {
                UniTaskCompletionSource next;
                lock (_gate)
                {
                    if (_writing || (_high.Count == 0 && _normal.Count == 0))
                    {
                        if (!_writing) _highBurst = 0;
                        _draining = false;
                        return;
                    }

                    var urgent = _high.Count > 0 && (_normal.Count == 0 || _highBurst < MaxHighBurst);
                    var queue = urgent ? _high : _normal;
                    _highBurst = urgent && _normal.Count > 0 ? _highBurst + 1 : 0;
                    next = queue.First.Value;
                    queue.RemoveFirst();
                    _writing = true;
                }
                next.TrySetResult();
            }
        }

        // Do not forward queued writes from a previous connection into a new session.
        public void CancelQueued()
        {
            List<UniTaskCompletionSource> waiting;
            lock (_gate)
            {
                _highBurst = 0;
                if (_high.Count == 0 && _normal.Count == 0) return;
                waiting = new List<UniTaskCompletionSource>(_high);
                waiting.AddRange(_normal);
                _high.Clear();
                _normal.Clear();
            }
            foreach (var waiter in waiting) waiter.TrySetCanceled();
        }
    }
}
