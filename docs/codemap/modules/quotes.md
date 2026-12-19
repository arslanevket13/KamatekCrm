# quotes — Teklifler & PDF

- **Ana Dosyalar:** `Views/{QuoteListView,ProjectQuoteEditorWindow,ProjectQuoteEditorView,WorkOrderQuotationWindow,WorkOrderQuotationView}.xaml`, `ViewModels/{QuoteList,ProjectQuoteEditor,ProjectQuoteEditor.Phase18B,WorkOrderQuotation}ViewModel.cs`, `Services/PdfService.cs`
- **Tek Yazma & Okuma Yolu:** Proje teklifi → `IProjectQuoteCommandService` (`SaveAsync`, `ChangeStatusAsync`, `DuplicateAsync`, `DeleteDraftAsync`); iş emri teklifi → `IServiceJobCommandService`; okuma `IProjectQuoteReadService`; PDF yalnız `PdfService`.
- **Olay & Yan Modül Etkisi:** `QuoteRevisedEvent` revizyonu yayınlar; `WorkstationDataChangedEvent("ServiceJob")` iş emri teklif listesini tazeler; PDF üretimi DMS'e kanıt yazabilir.
- **Kritik Tuzaklar:** `PdfService` 3000+ satır → yalnız `peek` dar aralık. Fiyat/iskonto `ProjectQuotePricingPolicy` + `StandardQuotePricingPolicy` içinde; VM'e kopyalama. Taslak `IDraftStorageService`, para `decimal`.
- **Sık Komutlar:** `find ProjectQuoteCommandService --kind method` · `find GenerateWorkOrderQuotationPdf`
