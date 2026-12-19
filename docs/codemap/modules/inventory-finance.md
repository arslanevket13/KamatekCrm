# inventory-finance — Stok, Satın Alma, Cari

- **Ana Dosyalar:** `Views/{Products,StockCount,Purchasing,Finance}View.xaml`, `Views/DirectSalesWindow.xaml`, `ViewModels/{Product,StockCount,Purchasing,DirectSales,Finance}ViewModel.cs`, `Services/Domain/InventoryDomainService.cs`, `Infrastructure/Services/{StockCountCommand,PurchasingCommand,RetailTransaction,TransactionRead}Service.cs`
- **Tek Yazma & Okuma Yolu:** Sayım → `IStockCountCommandService.ApplyAsync`; satın alma → `IPurchasingCommandService` (`Create/Receive/CancelPurchaseAsync`); perakende → `IRetailTransactionService` (`CompleteSaleAsync`, `ReturnSaleAsync`); domain → `IInventoryDomainService`. Okuma `ITransactionReadService`.
- **Olay & Yan Modül Etkisi:** `StockUpdatedEvent` → `ProductViewModel.OnStockUpdated`; `StockReceivedEvent` → `NotifyStockReceivedAndPromoteAsync` + `PromoteReadyInstallationsOnStockReceivedAsync`.
- **Kritik Tuzaklar:** `FinanceViewModel`/`ProductViewModel` doğrudan `IDbContextFactory` kullanır — detached `Update` (G15) yerine servis. `Inventory.Quantity` elle set edilmez; hareket zorunlu; tutar `decimal`.
- **Sık Komutlar:** `find ApplyAsync --module inventory-finance` · `find CompleteSaleAsync`
