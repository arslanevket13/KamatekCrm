# repair-list — Onarım, Kanıt, Teslim

- **Ana Dosyalar:** `Views/RepairListView.xaml`, `ViewModels/RepairListViewModel{.cs,.PhaseB1.cs}`, `Shared/Models/ServiceJobEvidence.cs`, `Views/DeliveryEditorWindow.xaml` + `ViewModels/{DeliveryEditor,Workspace/WorkspaceDelivery}ViewModel.cs`, `Infrastructure/Services/{ServiceJobCommand,ServiceJobRead}Service.cs`
- **Tek Yazma & Okuma Yolu:** Tüm yazma `IServiceJobCommandService`: `ChangeRepairStatusAsync`, `UpdateBenchCheckpointAsync`, `AddJobEvidenceAsync`, `DeleteJobEvidenceAsync`, `UpdateRepairMetadataAsync`, `CompleteDeliveryAsync`. Okuma `IServiceJobReadService`.
- **Olay & Yan Modül Etkisi:** `WorkstationDataChangedEvent("ServiceJob")` listeyi tazeler; `StockReceivedEvent` → `PromoteReadyInstallationsOnStockReceivedAsync`; teslim DMS/teklif sekmelerini etkiler.
- **Kritik Tuzaklar:** Tezgâh yeri ayrı tip değil → `UpdateBenchCheckpointAsync`. Teslim kapısı = `CompleteDeliveryAsync` ön koşulları; VM'de alan set etme. Kanıt dosyası `EvidenceStorageHelper`.
- **Sık Komutlar:** `find UpdateBenchCheckpointAsync` · `find AddJobEvidenceAsync`
