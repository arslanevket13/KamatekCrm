# shell-nav — Kabuk & Sekme Motoru

- **Ana Dosyalar:** `App.xaml(.cs)`, `MainWindow.xaml(.cs)`, `ViewModels/{Main,MainContent}ViewModel.cs`, `Services/{WorkspaceTabEngine,WorkspaceTabLauncher,EventAggregator,NavigationService}.cs`
- **Tek Yazma & Okuma Yolu:** Yeni sekme → `WorkspaceTabLauncher.Open*`; var olan → `WorkspaceTabEngine.OpenOrActivate`; oturum/rol → `IAuthService`. Sayfa geçişi `NavigationService`; `MainWindow` XAML'ine iş kuralı yazma.
- **Olay & Yan Modül Etkisi:** `EventAggregator` singleton + WeakReference. `WorkstationDataChangedEvent(scope,id)` kapsamları `"ServiceJob"`, `"Product"`, `"Customer"` → açık liste/sekme tazelenir; tema `ThemeService`, bildirim `ToastService`.
- **Kritik Tuzaklar:** `WorkspaceTabEngine` sekme kilidi zombi EXE sonrası takılır; `Publish` sonrası UI'a `Dispatcher` ile dön. Yeni `x:Key` üç temada da olmalı (G04), Views'te hex yasak (G01).
- **Sık Komutlar:** `find WorkstationDataChangedEvent` · `find WorkspaceTabEngine --kind method`
