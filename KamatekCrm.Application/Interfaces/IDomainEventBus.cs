using System;
using KamatekCrm.ApplicationCore.Events;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Modüller arası canlı senkronizasyon için WeakReference + IDisposable destekli Domain Event Bus.
/// </summary>
public interface IDomainEventBus
{
    IDisposable Subscribe<TEvent>(Action<TEvent> handler) where TEvent : IDomainEvent;
    void Publish<TEvent>(TEvent domainEvent) where TEvent : IDomainEvent;
}
