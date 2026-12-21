using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public sealed partial class QuarantineReturnActionItem : ObservableObject
    {
        public int SalesReturnItemId { get; }
        public int ProductId { get; }
        public string ProductName { get; }
        public int Quantity { get; }
        public int? DefaultSupplierId { get; }

        [ObservableProperty]
        private bool _isRouted;

        [ObservableProperty]
        private string? _routedLabel;

        public bool CanRoute => !IsRouted;

        partial void OnIsRoutedChanged(bool value) => OnPropertyChanged(nameof(CanRoute));

        public QuarantineReturnActionItem(int salesReturnItemId, int productId, string productName, int quantity, int? defaultSupplierId)
        {
            SalesReturnItemId = salesReturnItemId;
            ProductId = productId;
            ProductName = productName;
            Quantity = quantity;
            DefaultSupplierId = defaultSupplierId;
        }
    }

    // @anchor: wf2b-w08-sales-return-quarantine-bridge
    public partial class SalesReturnViewModel
    {
        public ObservableCollection<QuarantineReturnActionItem> QuarantineActions { get; } = new();

        public bool HasQuarantineActions => QuarantineActions.Count > 0;

        private async Task LoadQuarantineActionsForReturnAsync(int salesReturnId)
        {
            QuarantineActions.Clear();
            try
            {
                var factory = App.ServiceProvider?.GetService<IDbContextFactory<AppDbContext>>();
                if (factory is null) return;

                await using var ctx = await factory.CreateDbContextAsync();
                var items = await ctx.SalesReturnItems.AsNoTracking()
                    .Where(i => i.SalesReturnId == salesReturnId && i.Disposition == ReturnDisposition.Quarantine)
                    .Select(i => new { i.Id, i.ProductId, i.Quantity })
                    .ToListAsync();

                if (items.Count == 0) return;

                var productIds = items.Select(i => i.ProductId).Distinct().ToList();
                var products = await ctx.Products.AsNoTracking()
                    .Where(p => productIds.Contains(p.Id))
                    .Select(p => new { p.Id, p.ProductName, p.SupplierId })
                    .ToDictionaryAsync(p => p.Id);

                foreach (var it in items)
                {
                    products.TryGetValue(it.ProductId, out var prod);
                    QuarantineActions.Add(new QuarantineReturnActionItem(
                        it.Id,
                        it.ProductId,
                        prod?.ProductName ?? $"Ürün #{it.ProductId}",
                        it.Quantity,
                        prod?.SupplierId));
                }
            }
            catch (Exception ex)
            {
                _toast.ShowWarning($"Karantina aksiyonları yüklenemedi: {ex.Message}");
            }
            finally
            {
                OnPropertyChanged(nameof(HasQuarantineActions));
            }
        }

        [RelayCommand]
        private async Task RouteQuarantineToSupplierRmaAsync(QuarantineReturnActionItem? item)
        {
            if (item is null || item.IsRouted) return;
            if (!item.DefaultSupplierId.HasValue || item.DefaultSupplierId.Value <= 0)
            {
                _toast.ShowWarning($"{item.ProductName} için tanımlı tedarikçi yok; ürün kartında tedarikçi belirleyin.");
                return;
            }

            var svc = App.ServiceProvider?.GetService<ISupplier360Service>();
            if (svc is null) return;

            var actor = App.CurrentUser?.Username ?? "Sistem";
            var res = await svc.CreateSupplierRmaFromQuarantineReturnAsync(
                item.SalesReturnItemId,
                item.DefaultSupplierId.Value,
                "POS karantina iadesi - arızalı ürün",
                actor);

            if (res.IsFailure || res.Value is null)
            {
                _toast.ShowError(res.Error ?? "Karantina iadesi RMA'ya yönlendirilemedi.");
                return;
            }

            item.IsRouted = true;
            item.RoutedLabel = $"RMA Bağlandı: {res.Value.CreatedEntityCode}";
            EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Suppliers", item.DefaultSupplierId.Value));
            _toast.ShowSuccess($"{item.ProductName} için {res.Value.CreatedEntityCode} açıldı.");
        }

        [RelayCommand]
        private async Task RouteQuarantineToInternalRepairAsync(QuarantineReturnActionItem? item)
        {
            if (item is null || item.IsRouted) return;
            var svc = App.ServiceProvider?.GetService<ISupplier360Service>();
            if (svc is null) return;

            var actor = App.CurrentUser?.Username ?? "Sistem";
            var res = await svc.CreateInternalRepairFromQuarantineReturnAsync(
                item.SalesReturnItemId,
                "POS karantina iadesi - dahili tamir",
                actor);

            if (res.IsFailure || res.Value is null)
            {
                _toast.ShowError(res.Error ?? "Karantina iadesi tamire yönlendirilemedi.");
                return;
            }

            item.IsRouted = true;
            item.RoutedLabel = $"Tamir Açıldı: {res.Value.CreatedEntityCode}";
            EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", res.Value.CreatedEntityId));
            _toast.ShowSuccess($"{item.ProductName} için {res.Value.CreatedEntityCode} tamir kaydı açıldı.");
        }
    }
}
