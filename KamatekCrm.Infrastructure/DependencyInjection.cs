using System;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Diagnostics;
using KamatekCrm.Infrastructure.Repositories;
using KamatekCrm.Infrastructure.Services;
using KamatekCrm.Shared.Diagnostics;
using KamatekCrm.Shared.Repositories;
using KamatekCrm.Shared.Services;
using KamatekCrm.ApplicationCore.Interfaces;

namespace KamatekCrm.Infrastructure
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddInfrastructureServices(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddSingleton<IDatabaseConnectionProvider, DatabaseConnectionProvider>();
            services.AddSingleton<IDatabaseInitializationService, DatabaseInitializationService>();
            services.AddTransient<IServiceJobCommandService, ServiceJobCommandService>();
            services.AddTransient<IServiceJobReadService, ServiceJobReadService>();
            services.AddTransient<IRepairTaxonomyService, RepairTaxonomyService>();
            services.AddTransient<IWorkOrderIntelligenceService, WorkOrderIntelligenceService>();
            services.AddTransient<ISavedViewService, SavedViewService>();
            services.AddSingleton<IDomainEventBus, DomainEventBus>();
            services.AddTransient<IActivityTimelineService, ActivityTimelineService>();
            services.AddTransient<ISmartAlertEngine, SmartAlertEngine>();
            services.AddTransient<IHandoverService, HandoverService>();
            services.AddTransient<IFieldChaosService, FieldChaosService>();
            services.AddTransient<ScaleBenchmarkSeeder>();
            services.AddTransient<IRetailTransactionService, RetailTransactionService>();
            services.AddTransient<IPosReadService, PosReadService>();
            services.AddTransient<IPosCartParkService, PosCartParkService>();
            services.AddTransient<IFinanceReadService, FinanceReadService>();
            services.AddTransient<IFinanceCommandService, FinanceCommandService>();
            services.AddTransient<IAnalyticsReadService, AnalyticsReadService>();
            services.AddTransient<IPurchasingCommandService, PurchasingCommandService>();
            services.AddTransient<ISupplier360Service, Supplier360Service>();
            services.AddTransient<IBrandService, BrandService>();
            services.AddTransient<IUserManagementReadService, UserManagementReadService>();
            services.AddTransient<IUserManagementCommandService, UserManagementCommandService>();
            services.AddTransient<IAuditTrailService, AuditTrailService>();
            services.AddTransient<ITransactionReadService, TransactionReadService>();
            services.AddTransient<IStockCountCommandService, StockCountCommandService>();
            services.AddTransient<IStockCountReadService, StockCountReadService>();
            services.AddTransient<IProjectQuoteCommandService, ProjectQuoteCommandService>();
            services.AddTransient<IProjectQuoteReadService, ProjectQuoteReadService>();
            services.AddTransient<IStandardQuoteCommandService, StandardQuoteCommandService>();
            services.AddTransient<IStandardQuoteReadService, StandardQuoteReadService>();
            services.AddTransient<ICustomerInteractionCommandService, CustomerInteractionCommandService>();
            services.AddTransient<ICustomerInteractionReadService, CustomerInteractionReadService>();
            services.AddTransient<IInteractionSlaMonitorService, InteractionSlaMonitorService>();
            services.AddSingleton<IInteractionDraftStore, LocalFileInteractionDraftStore>();
            services.AddTransient<ICustomerReadService, CustomerReadService>();
            services.AddTransient<ICustomerDocumentService, CustomerDocumentService>();
        services.AddTransient<ICustomerNoteService, CustomerNoteService>();
        services.AddTransient<ICustomerLedgerService, CustomerLedgerService>();
            services.AddTransient<ICustomerCodeGenerator, CustomerCodeGenerator>();
            services.AddSingleton<KamatekCrm.ApplicationCore.ErrorHandling.IExceptionClassifier, ErrorHandling.ExceptionMapper>();

            services.AddSingleton<ILiveDiagnosticsHub>(_ => LiveDiagnosticsHub.Instance);
            services.AddSingleton<EfCoreDiagnosticsInterceptor>();
            services.AddSingleton<IDbContextFactory<AppDbContext>, DynamicAppDbContextFactory>();

            services.AddTransient<IUnitOfWork, UnitOfWork>();
            services.AddTransient(typeof(IRepository<>), typeof(Repository<>));

            return services;
        }

        /// <summary>
        /// Her CreateDbContext çağrısında aktif IDatabaseConnectionProvider üzerinden canlı bağlantı dizesini okur.
        /// Böylece İlk Kurulum Sihirbazı veya Ağ Ayarları bağlantı dizesini güncellediğinde
        /// Singleton servisler dahi anında yeni veritabanına bağlanır.
        /// </summary>
        private sealed class DynamicAppDbContextFactory : IDbContextFactory<AppDbContext>
        {
            private readonly IDatabaseConnectionProvider _connectionProvider;
            private readonly EfCoreDiagnosticsInterceptor _diagnosticsInterceptor;

            public DynamicAppDbContextFactory(
                IDatabaseConnectionProvider connectionProvider,
                EfCoreDiagnosticsInterceptor diagnosticsInterceptor)
            {
                _connectionProvider = connectionProvider;
                _diagnosticsInterceptor = diagnosticsInterceptor;
            }

            public AppDbContext CreateDbContext()
            {
                var connString = _connectionProvider.GetConnectionString();
                var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
                optionsBuilder.UseNpgsql(connString, sqlOptions =>
                {
                    sqlOptions.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
                    sqlOptions.EnableRetryOnFailure(
                        maxRetryCount: 5,
                        maxRetryDelay: TimeSpan.FromSeconds(10),
                        errorCodesToAdd: null);
                });
                optionsBuilder.AddInterceptors(_diagnosticsInterceptor);
                optionsBuilder.ConfigureWarnings(warnings =>
                    warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));

                return new AppDbContext(optionsBuilder.Options);
            }
        }
    }
}
