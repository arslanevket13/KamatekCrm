# KamatekCRM CodeMap — Modül Yönlendirme

## Asıl Ajan Hızlı Kullanım
1. `python scripts/codemap.py find <kelime> [--module <slug>] [--kind cmd]` → `[kind] yol:bas-son | Parent.Sembol`
2. `python scripts/codemap.py module <slug>` → manuel + canlı satır tablosu
3. `python scripts/codemap.py peek <Yol:Bas-Son | Sembol> --max-lines 40` → yalnız istenen dilim
4. Kod içi işaret: `// @anchor: <etiket> not` → `find <etiket> --kind anchor`

## Yönlendirme Tablosu

| Modül | Slug | Ana View/VM | Tek Yazma Servisi | Okuma Servisi | Olay Kapsamı |
|---|---|---|---|---|---|
| Kabuk & Navigasyon | `shell-nav` | `MainWindow` + `MainViewModel` | `WorkspaceTabLauncher` / `WorkspaceTabEngine` | `NavigationService` | `WorkstationDataChanged` + `ThemeService` |
| Müşteri & DMS | `customers-dms` | `CustomersView` + `CustomersViewModel` | `ICustomerAppService` | `ICustomerReadService` | `Customer` + `CustomerInteractionChanged` |
| Onarım Listesi | `repair-list` | `RepairListView` + `RepairListViewModel` | `IServiceJobCommandService` | `IServiceJobReadService` | `ServiceJob` + `StockReceived` |
| Arıza Fişi | `fault-ticket` | `FaultTicketWindow` + `FaultTicketViewModel` | `IServiceJobCommandService` | `IServiceJobReadService` | `WorkstationDataChanged("ServiceJob")` |
| İş Emirleri | `service-jobs` | `WorkOrderWorkspaceWindow` + `WorkOrderWorkspaceViewModel` | `IServiceJobCommandService` | `IServiceJobReadService` | `ServiceJob` + `AppointmentRescheduled` |
| Teklifler | `quotes` | `ProjectQuoteEditorWindow` + `ProjectQuoteEditorViewModel` | `IProjectQuoteCommandService` | `IProjectQuoteReadService` | `QuoteRevised` + `ServiceJob` |
| Etkileşim & Ajanda | `interactions-agenda` | `CustomerInteractionsView` / `ManagerAgendaView` | `ICustomerInteractionCommandService` | `ICustomerInteractionReadService` | `CustomerInteractionChanged` |
| Stok & Finans | `inventory-finance` | `ProductsView` / `StockCountView` / `FinanceView` | `IStockCount` / `IPurchasing` / `IRetailTransaction` | `ITransactionReadService` | `StockUpdated` + `StockReceived` |

Detaylar: `docs/codemap/modules/<slug>.md`. Satır numaraları asla manuel dosyada tutulmaz; `module <slug>` canlı basar.
