# interactions-agenda — Etkileşim & Ajanda

- **Ana Dosyalar:** `Views/{CustomerInteractionsView,ManagerAgendaView}.xaml`, `ViewModels/CustomerInteractionsViewModel{.cs,.Omnichannel.cs,.SavedViews.cs}`, `ViewModels/ManagerAgendaViewModel.cs`, `Infrastructure/Services/CustomerInteraction{Command,Read}Service.cs`
- **Tek Yazma & Okuma Yolu:** Yazma → `ICustomerInteractionCommandService` (`CreateAsync`, `UpdateStatusAsync`, `RescheduleAsync`); okuma → `ICustomerInteractionReadService`. SMS/e-posta `SmsService`/`EmailService`; VM'de kanal servisi taklidi yok.
- **Olay & Yan Modül Etkisi:** `CustomerInteractionChangedEvent` üç yerden yayınlanır (`InteractionEventNotifier`, `EmailService`, `SmsService`) ve müşteri detayını tazeler; `AppointmentRescheduledEvent` ajanda şeridini kaydırır.
- **Kritik Tuzaklar:** Kanal/tip `InteractionChannel` + `InteractionRequestType` enum; string yazma. Kayıtlı filtre JSON (`InteractionSavedFilterPayload`). Ajanda gün sınırı yerel, DB UTC (G14).
- **Sık Komutlar:** `find CustomerInteractionChangedEvent` · `find RescheduleAsync`
