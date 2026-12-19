# fault-ticket — Arıza Fişi

- **Ana Dosyalar:** `Views/{FaultTicketWindow,FaultTicketView}.xaml`, `ViewModels/FaultTicketViewModel.cs`, `Shared/Models/ServiceJobEvidence.cs` (`DeviceProfileData`), `ViewModels/RepairListViewModel.PhaseB1.cs`
- **Tek Yazma & Okuma Yolu:** `FaultTicketViewModel.SaveFaultTicket` → scope + `IServiceJobCommandService.CreateRepairIntakeAsync`; PDF `PdfService.GenerateServiceForm`; okuma `IServiceJobReadService`. VM'de `db.SaveChangesAsync` yok; `Result` işlenir.
- **Olay & Yan Modül Etkisi:** Kayıt sonrası `WorkstationDataChangedEvent("ServiceJob", id)` → onarım listesi + iş emri sekmeleri tazelenir; mükerrer kontrol `FindRepeatRepairAsync`.
- **Kritik Tuzaklar:** `IsSaving` reentrancy kilidi; yeni cihazda Marka+Model zorunlu. Cihaz profili sektöre göre JSON (`GetFieldKeysForSector`/`Parse`) — kolon ekleme. Kaydet `Ctrl+S` KeyBinding.
- **Sık Komutlar:** `find SaveFaultTicket` · `find FindRepeatRepairAsync`
