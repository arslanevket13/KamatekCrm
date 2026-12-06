using System;
using System.Collections.Generic;
using System.Reflection;
using KamatekCrm.ApplicationCore.Events;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Bellek sızıntısına karşı WeakReference + IDisposable destekli thread-safe Domain Event Bus.
/// </summary>
public sealed class DomainEventBus : IDomainEventBus
{
    private readonly object _sync = new();
    private readonly Dictionary<Type, List<Subscription>> _subscriptions = new();
    private readonly ILogger<DomainEventBus>? _logger;

    public DomainEventBus(ILogger<DomainEventBus>? logger = null)
    {
        _logger = logger;
    }

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent
    {
        ArgumentNullException.ThrowIfNull(handler);
        var sub = new Subscription(typeof(TEvent), handler, Unsubscribe);

        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(typeof(TEvent), out var list))
            {
                list = new List<Subscription>();
                _subscriptions[typeof(TEvent)] = list;
            }
            list.Add(sub);
        }

        return sub;
    }

    public void Publish<TEvent>(TEvent domainEvent) where TEvent : IDomainEvent
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        List<Subscription> snapshot;

        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(typeof(TEvent), out var list) || list.Count == 0)
            {
                return;
            }

            list.RemoveAll(s => !s.IsAlive);
            snapshot = new List<Subscription>(list);
        }

        foreach (var sub in snapshot)
        {
            try
            {
                sub.Invoke(domainEvent);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "DomainEventBus handler hatası: {EventType}", typeof(TEvent).Name);
            }
        }
    }

    private void Unsubscribe(Subscription sub)
    {
        lock (_sync)
        {
            if (_subscriptions.TryGetValue(sub.EventType, out var list))
            {
                list.Remove(sub);
            }
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly WeakReference? _targetRef;
        private readonly MethodInfo _method;
        private readonly bool _isStatic;
        private readonly Action<Subscription> _onDispose;
        private bool _disposed;

        public Type EventType { get; }

        public bool IsAlive => !_disposed && (_isStatic || (_targetRef?.IsAlive ?? false));

        public Subscription(Type eventType, Delegate handler, Action<Subscription> onDispose)
        {
            EventType = eventType;
            _method = handler.Method;
            _isStatic = handler.Target is null;
            _targetRef = _isStatic ? null : new WeakReference(handler.Target);
            _onDispose = onDispose;
        }

        public void Invoke<TEvent>(TEvent evt)
        {
            if (_disposed) return;
            if (_isStatic)
            {
                _method.Invoke(null, new object?[] { evt });
                return;
            }

            var target = _targetRef?.Target;
            if (target is null) return;
            _method.Invoke(target, new object?[] { evt });
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _onDispose(this);
        }
    }
}
