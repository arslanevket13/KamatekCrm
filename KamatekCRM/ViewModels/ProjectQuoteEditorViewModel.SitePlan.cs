using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services.SitePlan;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ViewModels
{
    // @anchor: sp1b-project-quote-siteplan-bridge
    public partial class ProjectQuoteEditorViewModel
    {
        [ObservableProperty]
        private string _sitePlanBannerMessage = string.Empty;

        [ObservableProperty]
        private bool _hasSitePlanBanner;

        [ObservableProperty]
        private string? _sitePlanExportedFilePath;

        [ObservableProperty]
        private bool _hasSitePlanExportedFilePath;

        [RelayCommand]
        private void OpenSitePlanStudio()
        {
            var launcher = _tabLauncher;
            if (launcher is null)
            {
                _toastService.ShowWarning("Sekme başlatıcı kullanılamıyor.");
                return;
            }

            var selectedNode = SelectedNode;
            var nodeSuffix = selectedNode is not null ? $"-node-{Math.Abs(selectedNode.Name?.GetHashCode(StringComparison.OrdinalIgnoreCase) ?? 0)}" : string.Empty;
            var planKey = CurrentProject.Id > 0
                ? $"project-quote-{CurrentProject.Id}{nodeSuffix}"
                : $"project-quote-draft-{GetDraftKey()}{nodeSuffix}";

            var scopeTitle = selectedNode is not null
                ? $"{selectedNode.Name} (×{Math.Max(1, selectedNode.Multiplier)}) — Kat Planı"
                : (string.IsNullOrWhiteSpace(ProjectName) ? "Kat Planı Ön Keşif" : $"{ProjectName} — Kat Planı");

            var ctx = new SitePlanLaunchContext
            {
                PlanKey = planKey,
                Title = scopeTitle,
                CustomerName = SelectedCustomer?.FullName,
                ProjectLabel = CurrentProject.Id > 0 ? $"#{CurrentProject.Id}" : "Yeni Teklif",
                QuoteContextKey = planKey,
                TargetNodeLabel = selectedNode?.Name,
                OnTransferToQuote = payload =>
                {
                    payload.TargetNodeLabel ??= selectedNode?.Name;
                    ImportSitePlanBom(payload, selectedNode);
                }
            };

            launcher.OpenSitePlanStudioTab(ctx);
        }

        public void ImportSitePlanBom(SitePlanTransferPayload payload) =>
            ImportSitePlanBom(payload, null);

        public void ImportSitePlanBom(SitePlanTransferPayload payload, ScopeNode? explicitTargetNode)
        {
            if (payload?.Calculation?.BomLines is null || payload.Calculation.BomLines.Count == 0)
            {
                _toastService.ShowWarning("Aktarılacak BOM kalemi bulunamadı.");
                return;
            }

            // SP2B: Önce seçili ScopeNode'a (örn. Tip Daire ×40) aktar; yoksa "Kat Planı Ön Keşif" düğümü oluştur/yeniden kullan
            var targetNode = explicitTargetNode
                ?? (!string.IsNullOrWhiteSpace(payload.TargetNodeLabel)
                    ? RootNodes.SelectMany(r => r.GetAllDescendantsOrSelf())
                        .FirstOrDefault(n => string.Equals(n.Name, payload.TargetNodeLabel, StringComparison.OrdinalIgnoreCase))
                    : null)
                ?? RootNodes.FirstOrDefault(n => string.Equals(n.Name, "Kat Planı Ön Keşif", StringComparison.OrdinalIgnoreCase));
            if (targetNode is null)
            {
                targetNode = new ScopeNode
                {
                    Name = "Kat Planı Ön Keşif",
                    Type = NodeType.Zone,
                    IsExpanded = true
                };
                RootNodes.Add(targetNode);
            }

            foreach (var line in payload.Calculation.BomLines)
            {
                var qty = Math.Max(1, (int)Math.Ceiling(line.Quantity));
                ScopeNodeItem item;

                var catalogMatch = line.ProductId.HasValue
                    ? ProductCatalog.FirstOrDefault(p => p.Id == line.ProductId.Value)
                    : null;

                if (catalogMatch is not null)
                {
                    item = ScopeNodeItem.FromProduct(catalogMatch);
                    if (!string.IsNullOrWhiteSpace(line.Title) && line.LineType != "Camera")
                        item.Name = line.Title;
                }
                else
                {
                    item = new ScopeNodeItem
                    {
                        Name = string.IsNullOrWhiteSpace(line.Notes)
                            ? line.Title
                            : $"{line.Title} ({line.Notes})",
                        ProductId = line.ProductId,
                        Quantity = qty,
                        UnitPrice = line.SuggestedUnitPrice,
                        UnitCost = 0,
                        LaborCost = 0
                    };
                }

                targetNode.AddChild(item, qty);
            }

            targetNode.IsExpanded = true;
            SelectedNode = targetNode;
            targetNode.NotifyTotalsChanged();

            // TEK atomik Undo snapshot'ı: tek Ctrl+Z ile tüm SitePlan aktarımı geri alınır!
            SaveSnapshot();
            IsDirty = true;

            var exportedPath = !string.IsNullOrWhiteSpace(payload.ExportedPdfPath)
                ? payload.ExportedPdfPath
                : payload.ExportedPngPath;

            SitePlanExportedFilePath = exportedPath;
            HasSitePlanExportedFilePath = !string.IsNullOrWhiteSpace(exportedPath) && File.Exists(exportedPath);
            SitePlanBannerMessage = $"{payload.Calculation.BomLines.Count} BOM satırı 'Kat Planı Ön Keşif' bölümüne eklendi (tek Ctrl+Z ile geri alınabilir).";
            HasSitePlanBanner = true;

            _toastService.ShowSuccess("Kat planı BOM kalemleri teklife aktarıldı.");
        }

        [RelayCommand]
        private void OpenSitePlanExport()
        {
            if (string.IsNullOrWhiteSpace(SitePlanExportedFilePath) || !File.Exists(SitePlanExportedFilePath))
                return;

            try
            {
                Process.Start(new ProcessStartInfo(SitePlanExportedFilePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowWarning($"Dosya açılamadı: {ex.Message}");
            }
        }
    }
}
