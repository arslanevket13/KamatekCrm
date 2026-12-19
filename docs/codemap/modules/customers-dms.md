# customers-dms — Müşteri & DMS

- **Ana Dosyalar:** `Views/{Customers,CustomerDetail}View.xaml`, `ViewModels/{Customers,CustomerDetail,CustomerAdd,CustomerDocuments}ViewModel.cs`, `Application/Services/CustomerAppService.cs`, `Infrastructure/Services/{CustomerRead,CustomerDocument}Service.cs`
- **Tek Yazma & Okuma Yolu:** Yazma → `ICustomerAppService` (`CreateAsync`, `FindDuplicateAsync`); okuma → `ICustomerReadService` (`GetPagedAsync`, `GetKeysetPageAsync`); DMS → yalnız `ICustomerDocumentService` (`UploadFromFileAsync/StreamAsync/BytesAsync`). `db.Customers` yazımı yasak.
- **Olay & Yan Modül Etkisi:** `CustomerInteractionChangedEvent` → `CustomerDetailViewModel` + `CustomerInteractionsViewModel`; `WorkstationDataChangedEvent("Customer")` listeyi tazeler.
- **Kritik Tuzaklar:** `CustomerDetailViewModel` doğrudan `IDbContextFactory<AppDbContext>` yazıyor → yeni alan AppService'e. TCKN/IBAN `IPersonalDataProtectionService`. DMS'te dosya yolu DB'ye yazılmaz; meta + `EvidenceStorageHelper`.
- **Sık Komutlar:** `find CustomerAppService --kind method` · `find UploadFromFileAsync`
