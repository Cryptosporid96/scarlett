using Scarlett.Services;
using System;
using System.Collections.Generic;

namespace Scarlett.HostApi
{
    /// <summary>
    /// The host's typed, in-process event bus (docs/host-events.md). Sources publish on whatever thread they are on;
    /// each handler runs on the publishing thread, in the order handlers subscribed, unless it subscribed with a
    /// <c>post</c> delegate, which then decides where it runs (the UI dispatcher, a plugin's worker thread). A handler
    /// that throws is logged and the others still run; the publisher never sees the exception.
    /// </summary>
    /// <remarks>
    /// Handlers are kept per exact event type. Publishing takes the lock only to read that type's array of subscriptions,
    /// which is replaced rather than changed, so handlers run outside the lock and may subscribe, unsubscribe or publish.
    /// A handler that publishes runs the inner event's handlers before returning (depth first). No XAML: linked into the
    /// tests.
    /// </remarks>
    public sealed class EventBus
    {
        private readonly object _gate = new();
        // Per event type, replaced (never changed in place) on every subscribe and unsubscribe.
        private readonly Dictionary<Type, Subscription[]> _byType = new();

        /// <summary>
        /// Call <paramref name="handler"/> for every <typeparamref name="T"/> published from now on, until the returned
        /// subscription is disposed. <paramref name="owner"/> names the subscriber in the log ("scarlett" or a plugin ID).
        /// With <paramref name="post"/>, each call is handed to it instead of running on the publishing thread: for the
        /// UI thread, <c>a => dispatcher.TryEnqueue(() => a())</c>.
        /// </summary>
        public IDisposable Subscribe<T>(Action<T> handler, string owner = "scarlett", Action<Action>? post = null) where T : HostEvent
        {
            ArgumentNullException.ThrowIfNull(handler);
            var subscription = new Subscription(this, typeof(T), owner, e => handler((T)e), post);
            lock (_gate)
            {
                var current = _byType.GetValueOrDefault(typeof(T)) ?? Array.Empty<Subscription>();
                var next = new Subscription[current.Length + 1];
                current.CopyTo(next, 0);
                next[^1] = subscription;
                _byType[typeof(T)] = next;
            }
            return subscription;
        }

        /// <summary>How many subscriptions there are, of every event type: the Debug check that a live rebuild of the shell gives back its own.</summary>
        public int SubscriberCount
        {
            get
            {
                lock (_gate)
                {
                    int count = 0;
                    foreach (var subscriptions in _byType.Values) count += subscriptions.Length;
                    return count;
                }
            }
        }

        /// <summary>Whether anything listens for <typeparamref name="T"/>: sources skip building an event nobody hears.</summary>
        public bool HasSubscribers<T>() where T : HostEvent => Subscriptions(typeof(T)).Length > 0;

        public void Publish<T>(T e) where T : HostEvent
        {
            ArgumentNullException.ThrowIfNull(e);
            Deliver(Subscriptions(typeof(T)), e);
        }

        /// <summary>
        /// Publish an event built only when something listens. A <paramref name="build"/> that returns null publishes
        /// nothing. A source's call can't fail through this: a build that throws is logged, and nothing is published.
        /// </summary>
        public void Publish<T>(Func<T?> build) where T : HostEvent
        {
            var subscriptions = Subscriptions(typeof(T));
            if (subscriptions.Length == 0) return;
            T? e;
            try { e = build(); }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Events] building a {typeof(T).Name} failed: {ex.Message}");
                return;
            }
            if (e != null) Deliver(subscriptions, e);
        }

        private Subscription[] Subscriptions(Type type)
        {
            lock (_gate) return _byType.GetValueOrDefault(type) ?? Array.Empty<Subscription>();
        }

        private static void Deliver(Subscription[] subscriptions, HostEvent e)
        {
            foreach (var s in subscriptions)
            {
                if (s.Post == null) { s.Invoke(e); continue; }
                try { s.Post(() => s.Invoke(e)); }
                catch (Exception ex) { DebugLogger.Log($"[Events] couldn't hand {e.Name} to {s.Owner}'s handler: {ex.Message}"); }
            }
        }

        private void Remove(Subscription subscription)
        {
            lock (_gate)
            {
                if (!_byType.TryGetValue(subscription.Type, out var current)) return;
                int at = Array.IndexOf(current, subscription);
                if (at < 0) return;
                var next = new Subscription[current.Length - 1];
                Array.Copy(current, 0, next, 0, at);
                Array.Copy(current, at + 1, next, at, current.Length - at - 1);
                if (next.Length == 0) _byType.Remove(subscription.Type);
                else _byType[subscription.Type] = next;
            }
        }

        private sealed class Subscription : IDisposable
        {
            private readonly EventBus _bus;
            private readonly Action<HostEvent> _handler;
            private volatile bool _disposed;

            public Subscription(EventBus bus, Type type, string owner, Action<HostEvent> handler, Action<Action>? post)
            {
                _bus = bus;
                Type = type;
                Owner = owner;
                _handler = handler;
                Post = post;
            }

            public Type Type { get; }
            public string Owner { get; }
            public Action<Action>? Post { get; }

            /// <summary>
            /// Run the handler, unless the subscription was disposed meanwhile: during this publish, or before a posted
            /// call got its turn.
            /// </summary>
            public void Invoke(HostEvent e)
            {
                if (_disposed) return;
                try { _handler(e); }
                catch (Exception ex) { DebugLogger.Log($"[Events] {Owner}'s {e.Name} handler failed: {ex}"); }
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                _bus.Remove(this);
            }
        }
    }
}
