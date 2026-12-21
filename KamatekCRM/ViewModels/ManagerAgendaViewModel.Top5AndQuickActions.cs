using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.Services;
using KamatekCrm.Services.Messaging;
using KamatekCrm.Shared.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public sealed record AgendaTopCriticalItem(
        string Kind,
        int EntityId,
        int? CustomerId,
        string Title,
        string Subtitle,
        string? Phone,
        decimal? Amount,
        int Score,
        string BadgeText);

    // @anchor: ia2-manager-agenda-top5-cockpit
    public partial class ManagerAgendaViewModel
    {
        public ObservableCollection<AgendaTopCriticalItem> Top5CriticalItems { get; } = new();

        public bool HasTop5CriticalItems => Top5CriticalItems.Count > 0;

        private readonly List<AgendaTopCriticalItem> _smartTop5Signals = new();

        private async Task RefreshSmartTop5SignalsAsync()
        {
            var signals = new List<AgendaTopCriticalItem>();
            if (_serviceProvider is not null)
            {
                try
                {
                    var driftSvc = _serviceProvider.GetService<KamatekCrm.ApplicationCore.Interfaces.IQuoteCostDriftService>();
                    if (driftSvc is not null)
                    {
                        var drift = await driftSvc.GetOpenQuoteCostDriftAsync();
                        if (drift.IsSuccess && drift.Value is { HasCostWarning: true } d)
                        {
                            signals.Add(new AgendaTopCriticalItem(
                                Kind: "QuoteCostDrift",
                                EntityId: d.Items.FirstOrDefault()?.QuoteId ?? 0,
                                CustomerId: null,
                                Title: $"Maliyet Sapmalı {d.AffectedQuotesCount} Açık Teklif",
                                Subtitle: d.CostMasked ? "Maliyet kontrolü gerekiyor" : $"Maks. artış: %{d.MaxCostIncreasePct ?? 0:N1}",
                                Phone: null,
                                Amount: null,
                                Score: d.ProjectedNegativeMarginCount > 0 ? 90 : 70,
                                BadgeText: "Maliyet"));
                        }
                    }
                }
                catch (Exception ex) { Serilog.Log.Debug(ex, "Top5 cost-drift sinyali atlandı."); }

                try
                {
                    var hygieneSvc = _serviceProvider.GetService<KamatekCrm.ApplicationCore.Interfaces.IDataHygieneService>();
                    if (hygieneSvc is not null)
                    {
                        var hygiene = await hygieneSvc.RunDiagnosticScanAsync();
                        if (hygiene.IsSuccess && hygiene.Value is { CriticalCount: > 0 } h)
                        {
                            signals.Add(new AgendaTopCriticalItem(
                                Kind: "DataHygiene",
                                EntityId: 0,
                                CustomerId: null,
                                Title: $"{h.CriticalCount} Kritik Veri Anomalisi",
                                Subtitle: $"Toplam {h.TotalIssueCount} kayıt kontrol bekliyor",
                                Phone: null,
                                Amount: null,
                                Score: 65,
                                BadgeText: "Hijyen"));
                        }
                    }
                }
                catch (Exception ex) { Serilog.Log.Debug(ex, "Top5 cost-drift sinyali atlandı."); }
            }

            _smartTop5Signals.Clear();
            _smartTop5Signals.AddRange(signals);
            RefreshTop5CriticalItems();
        }

        private void RefreshTop5CriticalItems()
        {
            var candidates = new List<AgendaTopCriticalItem>(_smartTop5Signals);
            var nowUtc = DateTime.UtcNow;

            foreach (var item in _allAgendaItems)
            {
                if (item.Status is InteractionStatus.Completed or InteractionStatus.Cancelled)
                    continue;

                var isOverdue = item.FollowUpDate.HasValue && item.FollowUpDate.Value < nowUtc;
                var score = (isOverdue ? 60 : 20)
                            + (item.RequiresManagerAttention ? 35 : 0)
                            + (item.Priority == InteractionPriority.Critical ? 30 : item.Priority == InteractionPriority.High ? 15 : 0);
                var badge = isOverdue ? "Geciken" : item.RequiresManagerAttention ? "Karar" : "Acil";
                candidates.Add(new AgendaTopCriticalItem(
                    Kind: "Interaction",
                    EntityId: item.Id,
                    CustomerId: item.CustomerId,
                    Title: item.Subject,
                    Subtitle: string.IsNullOrWhiteSpace(item.CustomerName) ? item.CallerName : item.CustomerName,
                    Phone: item.CallerPhone,
                    Amount: null,
                    Score: score,
                    BadgeText: badge));
            }

            foreach (var due in UpcomingSupplierDues)
            {
                var score = (due.IsOverdue ? 75 : 30) + (due.Amount >= 10000m ? 20 : 0);
                candidates.Add(new AgendaTopCriticalItem(
                    Kind: "SupplierDue",
                    EntityId: due.SupplierId,
                    CustomerId: null,
                    Title: $"Tedarikçi Vadesi: {due.SupplierName}",
                    Subtitle: due.ReferenceNo,
                    Phone: null,
                    Amount: CanViewCost ? due.Amount : null,
                    Score: score,
                    BadgeText: due.IsOverdue ? "Geciken Vade" : "Vade"));
            }

            Top5CriticalItems.Clear();
            foreach (var top in candidates.OrderByDescending(c => c.Score).Take(5))
                Top5CriticalItems.Add(top);

            OnPropertyChanged(nameof(HasTop5CriticalItems));
        }

        [RelayCommand]
        private async Task QuickSnoozeTop5OneDayAsync(AgendaTopCriticalItem? item)
            => await QuickSnoozeTop5CoreAsync(item, 1);

        [RelayCommand]
        private async Task QuickSnoozeTop5ThreeDaysAsync(AgendaTopCriticalItem? item)
            => await QuickSnoozeTop5CoreAsync(item, 3);

        private async Task QuickSnoozeTop5CoreAsync(AgendaTopCriticalItem? item, int days)
        {
            if (item is null || item.Kind != "Interaction") return;
            var untilUtc = DateTime.UtcNow.AddDays(days);
            var res = await _commandService.SnoozeInteractionAsync(item.EntityId, untilUtc, $"Yönetici kokpitinden +{days}g ertelendi.");
            if (res.IsFailure)
            {
                _toastService.ShowError(res.Error ?? "Erteleme başarısız.");
                return;
            }
            _toastService.ShowSuccess($"Talep +{days} gün ertelendi.");
            await LoadAgendaAsync();
        }

        [RelayCommand]
        private async Task QuickCompleteTop5Async(AgendaTopCriticalItem? item)
        {
            if (item is null || item.Kind != "Interaction") return;
            var res = await _commandService.UpdateStatusAsync(new UpdateCustomerInteractionStatusDto
            {
                InteractionId = item.EntityId,
                NewStatus = InteractionStatus.Completed,
                Reason = "Yönetici kokpitinden tek tık tamamlandı."
            });
            if (res.IsFailure)
            {
                _toastService.ShowError(res.Error ?? "Tamamlama başarısız.");
                return;
            }
            _toastService.ShowSuccess("Talep tamamlandı.");
            await LoadAgendaAsync();
        }

        [RelayCommand]
        private void QuickOpenTop5(AgendaTopCriticalItem? item)
        {
            if (item is null) return;
            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher is null) return;

            if (item.Kind == "SupplierDue")
                launcher.OpenSuppliersTab(item.EntityId, 1);
            else
                launcher.OpenInteractionById(item.EntityId);
        }

        [RelayCommand]
        private void QuickWhatsAppTop5(AgendaTopCriticalItem? item)
        {
            if (item is null) return;
            var msgSvc = _serviceProvider.GetService<IQuickMessageTemplateService>();
            if (msgSvc is null) return;

            var draft = msgSvc.BuildMessage(
                item.Amount.HasValue ? QuickMessageTemplateKey.PaymentDueReminder : QuickMessageTemplateKey.QuoteReady,
                new QuickMessageContext(CustomerName: item.Subtitle, Amount: item.Amount, QuoteNo: item.Title));
            var url = msgSvc.BuildWhatsAppUrl(item.Phone, draft.Body);
            if (string.IsNullOrWhiteSpace(url))
            {
                _toastService.ShowWarning("Geçerli WhatsApp telefon numarası bulunamadı.");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"WhatsApp açılamadı: {ex.Message}");
            }
        }
    }
}
