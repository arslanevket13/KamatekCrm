# service-jobs — İş Emirleri & Workbench

- **Ana Dosyalar:** `Views/{ServiceJobsView,NewServiceJobView,NewServiceJobWindow,WorkOrderWorkspaceWindow,SchedulePlanningView}.xaml`, `ViewModels/{WorkOrderWorkspaceViewModel,Workspace/*,SchedulePlanningViewModel}.cs`, `Infrastructure/Services/ServiceJobCommandService.cs`
- **Tek Yazma & Okuma Yolu:** Yazma yalnız `IServiceJobCommandService` (`SaveAsync`, `ChangeStatusAsync`); okuma `IServiceJobReadService` (`GetWorkspaceAsync`, `SearchAsync`); sekmeler `WorkspaceTabViewModelBase` türevi — servis çağrısını base akışa bırak.
- **Olay & Yan Modül Etkisi:** `WorkstationDataChangedEvent("ServiceJob")` ana liste; `AppointmentRescheduledEvent` ajanda; `StockReceivedEvent` kurulum hazırlığı. Sekmeler `WorkspaceTabEngine` ile tekilleşir.
- **Kritik Tuzaklar:** `WorkOrderWorkspaceViewModel` iki partial (`.Cockpit`) — `find` ile aralık seç. Planlama DB UTC, gösterim yerel. `CompleteDeliveryRequest` zorunluları DTO'da doğrulanır.
- **Sık Komutlar:** `find WorkOrderWorkspace --module service-jobs` · `find SchedulePlanningViewModel --kind method`
