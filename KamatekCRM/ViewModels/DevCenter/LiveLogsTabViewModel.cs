using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Diagnostics.Core;
using KamatekCrm.Shared.Diagnostics;
using LiveDiagnosticEvent = KamatekCrm.Shared.Diagnostics.DiagnosticEvent;

namespace KamatekCrm.ViewModels.DevCenter
{
    /// <summary>
    /// Canlı tanılama kokpiti satır görünüm modeli (Tabular saat, seviye, kategori, ekran, süre, özet).
    /// </summary>
    public sealed class LiveDiagnosticRow
    {
        public LiveDiagnosticRow(LiveDiagnosticEvent ev)
        {
            Event = ev;
            LocalTimeText = ev.TimestampUtc.ToLocalTime().ToString("HH:mm:ss.fff");
            SeverityText = ev.Severity switch
            {
                DiagnosticSeverity.Critical => "KRİTİK",
                DiagnosticSeverity.Error => "HATA",
                DiagnosticSeverity.Warn => "UYARI",
                _ => "BİLGİ"
            };
            CategoryText = ev.Category switch
            {
                DiagnosticCategory.Exception => "İstisna",
                DiagnosticCategory.Binding => "Binding",
                DiagnosticCategory.Sql => "SQL Hata",
                DiagnosticCategory.SlowSql => "Yavaş SQL",
                DiagnosticCategory.NPlusOne => "N+1 SQL",
                DiagnosticCategory.UiFreeze => "UI Donma",
                DiagnosticCategory.EventStorm => "Olay Fırtınası",
                DiagnosticCategory.Breadcrumb => "Gezinme",
                _ => "Sistem"
            };
            IsCriticalOrError = ev.Severity >= DiagnosticSeverity.Error;
            IsWarning = ev.Severity == DiagnosticSeverity.Warn;
            IsInfo = ev.Severity == DiagnosticSeverity.Info;
        }

        public LiveDiagnosticEvent Event { get; }
        public long Id => Event.Id;
        public string LocalTimeText { get; }
        public string SeverityText { get; }
        public string CategoryText { get; }
        public string ActiveScreen => Event.ActiveScreen;
        public string SourceModule => Event.SourceModule;
        public string DurationText => Event.DurationDisplay;
        public string Title => Event.Title;
        public string Summary => Event.Summary;
        public bool IsCriticalOrError { get; }
        public bool IsWarning { get; }
        public bool IsInfo { get; }
    }

    // @anchor: live-diagnostics-cockpit-vm
    /// <summary>
    /// Akıllı Canlı Tanılama Kokpiti ViewModel'i.
    /// 250ms toplu UI güncellemesi, canlı sağlık sayaçları, akıllı filtre çipleri,
    /// %100 seçilebilir/kopyalanabilir Inspector ve sıfır ShowDialog ile dosya paketi dışa aktarımı sunar.
    /// </summary>
    public sealed partial class LiveLogsTabViewModel : DevCenterTabViewModel, IDisposable
    {
        public const string FilterAll = "Tümü";
        public const string FilterErrors = "Kritik+Hata";
        public const string FilterWarn = "Uyarı";
        public const string FilterBinding = "Binding";
        public const string FilterSql = "SQL & N+1";
        public const string FilterFreeze = "Donma";

        private const int MaxVisibleRows = 400;

        private readonly DiagnosticDataService _data;
        private readonly ILiveDiagnosticsHub _hub;
        private readonly DispatcherTimer _timer;

        private string _selectedFilter = FilterAll;
        private string _searchText = string.Empty;
        private bool _activeScreenOnly;
        private bool _isPaused;
        private string _statusText = "Canlı tanılama akışı aktif";
        private string _actionFeedbackText = string.Empty;
        private string _lastSavedFilePath = string.Empty;
        private bool _hasSavedPackage;

        private string _uiLagText = "0 ms";
        private string _memoryText = "0 MB";
        private string _activeScreenText = "Startup";
        private int _errorAndCriticalCount;
        private int _warnCount;
        private int _slowSqlCount;
        private int _bindingCount;
        private int _freezeCount;
        private bool _isUiLagWarning;
        private bool _isUiLagCritical;

        private LiveDiagnosticRow? _selectedItem;
        private string _inspectorText = "Ayrıntıları, kök nedeni, SQL/Binding yolunu ve son 5 breadcrumb kaydını görmek için bir olay seçin.";

        private int _dirty = 1;
        private int _healthTickCounter;
        private bool _disposed;

        public LiveLogsTabViewModel(
            DiagnosticDataService data,
            ILiveDiagnosticsHub? liveHub = null)
            : base("Canlı Loglar", string.Empty)
        {
            _data = data;
            _hub = liveHub ?? LiveDiagnosticsHub.Instance;
            _isPaused = _hub.IsPaused;

            _hub.EventRecorded += OnHubEventRecorded;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += OnBatchTimerTick;
            _timer.Start();
        }

        public ObservableCollection<LiveDiagnosticRow> Items { get; } = new();

        public string SelectedFilter
        {
            get => _selectedFilter;
            set
            {
                if (string.IsNullOrWhiteSpace(value) || !SetProperty(ref _selectedFilter, value))
                {
                    return;
                }

                NotifyFilterFlags();
                RequestImmediateRefresh();
            }
        }

        public bool IsFilterAll => _selectedFilter == FilterAll;
        public bool IsFilterErrors => _selectedFilter == FilterErrors;
        public bool IsFilterWarn => _selectedFilter == FilterWarn;
        public bool IsFilterBinding => _selectedFilter == FilterBinding;
        public bool IsFilterSql => _selectedFilter == FilterSql;
        public bool IsFilterFreeze => _selectedFilter == FilterFreeze;

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    RequestImmediateRefresh();
                }
            }
        }

        public bool ActiveScreenOnly
        {
            get => _activeScreenOnly;
            set
            {
                if (SetProperty(ref _activeScreenOnly, value))
                {
                    RequestImmediateRefresh();
                }
            }
        }

        public bool IsPaused
        {
            get => _isPaused;
            private set
            {
                if (SetProperty(ref _isPaused, value))
                {
                    _hub.IsPaused = value;
                    OnPropertyChanged(nameof(PauseButtonText));
                    StatusText = value ? "Akış duraklatıldı" : "Canlı tanılama akışı aktif";
                }
            }
        }

        public string PauseButtonText => IsPaused ? "Devam Et" : "Duraklat";

        public string StatusText
        {
            get => _statusText;
            private set => SetProperty(ref _statusText, value);
        }

        public string ActionFeedbackText
        {
            get => _actionFeedbackText;
            private set => SetProperty(ref _actionFeedbackText, value);
        }

        public string LastSavedFilePath
        {
            get => _lastSavedFilePath;
            private set => SetProperty(ref _lastSavedFilePath, value);
        }

        public bool HasSavedPackage
        {
            get => _hasSavedPackage;
            private set => SetProperty(ref _hasSavedPackage, value);
        }

        public string UiLagText
        {
            get => _uiLagText;
            private set => SetProperty(ref _uiLagText, value);
        }

        public string MemoryText
        {
            get => _memoryText;
            private set => SetProperty(ref _memoryText, value);
        }

        public string ActiveScreenText
        {
            get => _activeScreenText;
            private set => SetProperty(ref _activeScreenText, value);
        }

        public int ErrorAndCriticalCount
        {
            get => _errorAndCriticalCount;
            private set => SetProperty(ref _errorAndCriticalCount, value);
        }

        public int WarnCount
        {
            get => _warnCount;
            private set => SetProperty(ref _warnCount, value);
        }

        public int SlowSqlCount
        {
            get => _slowSqlCount;
            private set => SetProperty(ref _slowSqlCount, value);
        }

        public int BindingCount
        {
            get => _bindingCount;
            private set => SetProperty(ref _bindingCount, value);
        }

        public int FreezeCount
        {
            get => _freezeCount;
            private set => SetProperty(ref _freezeCount, value);
        }

        public bool IsUiLagWarning
        {
            get => _isUiLagWarning;
            private set => SetProperty(ref _isUiLagWarning, value);
        }

        public bool IsUiLagCritical
        {
            get => _isUiLagCritical;
            private set => SetProperty(ref _isUiLagCritical, value);
        }

        public LiveDiagnosticRow? SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (SetProperty(ref _selectedItem, value))
                {
                    UpdateInspectorText(value);
                }
            }
        }

        public string InspectorText
        {
            get => _inspectorText;
            private set => SetProperty(ref _inspectorText, value);
        }

        public override Task RefreshAsync()
        {
            RequestImmediateRefresh();
            return Task.CompletedTask;
        }

        [RelayCommand]
        private void ApplyFilter(string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter)) return;
            SelectedFilter = filter;
        }

        [RelayCommand]
        private void TogglePause()
        {
            IsPaused = !IsPaused;
            if (!IsPaused)
            {
                RequestImmediateRefresh();
            }
        }

        [RelayCommand]
        private void Clear()
        {
            using (_hub.SuppressScope())
            {
                _hub.Clear();
                Items.Clear();
                SelectedItem = null;
                UpdateHealthMetrics();
                StatusText = "Canlı tampon temizlendi";
                ActionFeedbackText = "Tampon temizlendi.";
            }
        }

        [RelayCommand]
        private void CopyRow(LiveDiagnosticRow? row)
        {
            var target = row ?? SelectedItem;
            if (target == null)
            {
                ActionFeedbackText = "Kopyalamak için bir kayıt seçin.";
                return;
            }

            CopyToClipboard(_hub.FormatForAiBugReport(target.Event), "AI teşhis raporu panoya kopyalandı.");
        }

        [RelayCommand]
        private void CopyAiReport()
        {
            if (SelectedItem == null)
            {
                ActionFeedbackText = "Önce listeden bir olay seçin.";
                return;
            }

            CopyToClipboard(_hub.FormatForAiBugReport(SelectedItem.Event), "Seçili olayın AI Teşhis Raporu panoya kopyalandı.");
        }

        [RelayCommand]
        private void CopySelectedLog()
        {
            if (SelectedItem == null)
            {
                ActionFeedbackText = "Önce listeden bir olay seçin.";
                return;
            }

            CopyToClipboard(InspectorText, "Seçili log ayrıntısı panoya kopyalandı.");
        }

        [RelayCommand]
        private void CopyAllErrors()
        {
            var errors = _hub.GetEventsSnapshot()
                .Where(e => e.Severity >= DiagnosticSeverity.Error)
                .ToList();

            if (errors.Count == 0)
            {
                ActionFeedbackText = "Kopyalanacak hata veya kritik kayıt bulunamadı.";
                return;
            }

            var markdown = _hub.FormatBatchForClipboard(errors, "Tüm Kritik ve Hata Kayıtları");
            CopyToClipboard(markdown, $"{errors.Count} hata kaydı panoya kopyalandı.");
        }

        [RelayCommand]
        private void CopyFiltered()
        {
            if (Items.Count == 0)
            {
                ActionFeedbackText = "Filtrelenmiş listede kopyalanacak kayıt yok.";
                return;
            }

            var filterDesc = ActiveScreenOnly
                ? $"{SelectedFilter} | Ekran: {ActiveScreenText}"
                : SelectedFilter;
            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                filterDesc += $" | Arama: \"{SearchText}\"";
            }

            var markdown = _hub.FormatBatchForClipboard(Items.Select(r => r.Event), filterDesc);
            CopyToClipboard(markdown, $"{Items.Count} filtrelenmiş kayıt panoya kopyalandı.");
        }

        [RelayCommand]
        private void SavePackageMarkdown()
        {
            SavePackageCore(asJson: false);
        }

        [RelayCommand]
        private void SavePackageJson()
        {
            SavePackageCore(asJson: true);
        }

        [RelayCommand]
        private void OpenExportFolder()
        {
            if (string.IsNullOrWhiteSpace(LastSavedFilePath)) return;

            try
            {
                if (File.Exists(LastSavedFilePath))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"/select,\"{LastSavedFilePath}\"",
                        UseShellExecute = true
                    });
                }
                else
                {
                    var dir = Path.GetDirectoryName(LastSavedFilePath) ?? DiagnosticPaths.Exports;
                    DiagnosticPaths.EnsureDirectory(dir);
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "explorer.exe",
                        Arguments = $"\"{dir}\"",
                        UseShellExecute = true
                    });
                }
            }
            catch (Exception ex)
            {
                ActionFeedbackText = $"Klasör açılamadı: {ex.Message}";
            }
        }

        private void SavePackageCore(bool asJson)
        {
            using (_hub.SuppressScope())
            {
                try
                {
                    var exportDir = DiagnosticPaths.EnsureDirectory(DiagnosticPaths.Exports);
                    var stamp = DateTime.UtcNow.ToLocalTime().ToString("yyyyMMdd-HHmmss");
                    var ext = asJson ? "json" : "md";
                    var path = Path.Combine(exportDir, $"live-diagnostics-{stamp}.{ext}");

                    var events = Items.Count > 0
                        ? Items.Select(r => r.Event).ToList()
                        : _hub.GetEventsSnapshot().ToList();

                    if (asJson)
                    {
                        var payload = new
                        {
                            ExportedAtLocal = DateTime.UtcNow.ToLocalTime().ToString("O"),
                            Filter = SelectedFilter,
                            Search = SearchText,
                            ActiveScreenOnly,
                            Health = _hub.GetHealthSnapshot(),
                            Breadcrumbs = _hub.GetBreadcrumbsSnapshot(),
                            Events = events
                        };

                        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                        File.WriteAllText(path, LiveDiagnosticsHub.ScrubSecrets(json) ?? json, Encoding.UTF8);
                    }
                    else
                    {
                        var markdown = _hub.FormatBatchForClipboard(events, SelectedFilter);
                        File.WriteAllText(path, markdown, Encoding.UTF8);
                    }

                    LastSavedFilePath = path;
                    HasSavedPackage = true;
                    ActionFeedbackText = $"Log paketi kaydedildi: {Path.GetFileName(path)}";
                }
                catch (Exception ex)
                {
                    ActionFeedbackText = $"Paket kaydedilemedi: {ex.Message}";
                }
            }
        }

        private void CopyToClipboard(string content, string successMessage)
        {
            using (_hub.SuppressScope())
            {
                try
                {
                    Clipboard.SetText(content ?? string.Empty);
                    ActionFeedbackText = successMessage;
                }
                catch (Exception ex)
                {
                    ActionFeedbackText = $"Pano kopyalama hatası: {ex.Message}";
                }
            }
        }

        private void OnHubEventRecorded(LiveDiagnosticEvent _)
        {
            if (!_disposed && !IsPaused)
            {
                Interlocked.Exchange(ref _dirty, 1);
            }
        }

        private void OnBatchTimerTick(object? sender, EventArgs e)
        {
            if (_disposed) return;

            _healthTickCounter++;
            bool refreshHealth = _healthTickCounter >= 4; // 4 x 250ms = 1 sn
            if (refreshHealth)
            {
                _healthTickCounter = 0;
            }

            bool isDirty = Interlocked.Exchange(ref _dirty, 0) == 1;
            if (!isDirty && !refreshHealth)
            {
                return;
            }

            using (_hub.SuppressScope())
            {
                UpdateHealthMetrics();
                if (isDirty && !IsPaused)
                {
                    RebuildFilteredRows();
                }
            }
        }

        private void RequestImmediateRefresh()
        {
            if (_disposed) return;

            using (_hub.SuppressScope())
            {
                Interlocked.Exchange(ref _dirty, 0);
                UpdateHealthMetrics();
                RebuildFilteredRows();
            }
        }

        private void UpdateHealthMetrics()
        {
            var health = _hub.GetHealthSnapshot();
            UiLagText = $"{health.LastUiLagMs:0} ms";
            MemoryText = $"{health.MemoryMb:0.0} MB";
            ActiveScreenText = health.ActiveScreen;
            ErrorAndCriticalCount = health.CriticalCount + health.ErrorCount;
            WarnCount = health.WarnCount;
            SlowSqlCount = health.SlowSqlCount;
            BindingCount = health.BindingCount;
            FreezeCount = health.FreezeCount;
            IsUiLagCritical = health.LastUiLagMs >= 2000;
            IsUiLagWarning = !IsUiLagCritical && health.LastUiLagMs >= 500;
        }

        private void RebuildFilteredRows()
        {
            // Yetki kapısı koruması (DiagnosticDataService üzerinden mevcut güvenlik standardı)
            try
            {
                _ = _data.GetStatistics();
            }
            catch (UnauthorizedAccessException ex)
            {
                _timer.Stop();
                StatusText = ex.Message;
                return;
            }

            var selectedId = SelectedItem?.Id;
            var snapshot = _hub.GetEventsSnapshot();
            var currentScreen = _hub.ActiveScreen;
            var search = SearchText?.Trim();

            var filtered = new List<LiveDiagnosticRow>(Math.Min(snapshot.Count, MaxVisibleRows));
            for (int i = snapshot.Count - 1; i >= 0 && filtered.Count < MaxVisibleRows; i--)
            {
                var ev = snapshot[i];
                if (!MatchesFilter(ev, SelectedFilter)) continue;
                if (ActiveScreenOnly && !string.Equals(ev.ActiveScreen, currentScreen, StringComparison.OrdinalIgnoreCase)) continue;
                if (!MatchesSearch(ev, search)) continue;

                filtered.Add(new LiveDiagnosticRow(ev));
            }

            Items.Clear();
            LiveDiagnosticRow? restoredSelection = null;
            foreach (var row in filtered)
            {
                Items.Add(row);
                if (selectedId.HasValue && row.Id == selectedId.Value)
                {
                    restoredSelection = row;
                }
            }

            if (restoredSelection != null)
            {
                _selectedItem = restoredSelection;
                OnPropertyChanged(nameof(SelectedItem));
            }
            else if (Items.Count > 0 && SelectedItem == null)
            {
                SelectedItem = Items[0];
            }

            StatusText = $"{Items.Count} / {snapshot.Count} olay · {DateTime.UtcNow.ToLocalTime():HH:mm:ss}";
        }

        private static bool MatchesFilter(LiveDiagnosticEvent ev, string filter) => filter switch
        {
            FilterErrors => ev.Severity >= DiagnosticSeverity.Error,
            FilterWarn => ev.Severity == DiagnosticSeverity.Warn,
            FilterBinding => ev.Category == DiagnosticCategory.Binding,
            FilterSql => ev.Category is DiagnosticCategory.Sql or DiagnosticCategory.SlowSql or DiagnosticCategory.NPlusOne,
            FilterFreeze => ev.Category is DiagnosticCategory.UiFreeze or DiagnosticCategory.EventStorm,
            _ => true
        };

        private static bool MatchesSearch(LiveDiagnosticEvent ev, string? search)
        {
            if (string.IsNullOrEmpty(search)) return true;

            return ev.Title.Contains(search, StringComparison.OrdinalIgnoreCase)
                || ev.Summary.Contains(search, StringComparison.OrdinalIgnoreCase)
                || ev.SourceModule.Contains(search, StringComparison.OrdinalIgnoreCase)
                || ev.ActiveScreen.Contains(search, StringComparison.OrdinalIgnoreCase)
                || ev.SqlOrBindingPath.Contains(search, StringComparison.OrdinalIgnoreCase)
                || ev.DetailText.Contains(search, StringComparison.OrdinalIgnoreCase);
        }

        private void UpdateInspectorText(LiveDiagnosticRow? row)
        {
            if (row == null)
            {
                InspectorText = "Ayrıntıları, kök nedeni, SQL/Binding yolunu ve son 5 breadcrumb kaydını görmek için bir olay seçin.";
                return;
            }

            var ev = row.Event;
            var breadcrumbs = _hub.GetBreadcrumbsSnapshot();
            var last5 = breadcrumbs.Skip(Math.Max(0, breadcrumbs.Count - 5)).ToList();

            var sb = new StringBuilder(1536);
            sb.AppendLine($"[{row.LocalTimeText}] {row.SeverityText} / {row.CategoryText} — {ev.Title}");
            sb.AppendLine($"Modül: {ev.SourceModule} | Aktif Ekran: {ev.ActiveScreen} | Süre: {ev.DurationDisplay} | ID: #{ev.Id} ({ev.CorrelationId})");
            sb.AppendLine();
            sb.AppendLine("ÖZET / KÖK NEDEN:");
            sb.AppendLine(ev.Summary);

            if (!string.IsNullOrWhiteSpace(ev.SqlOrBindingPath))
            {
                sb.AppendLine();
                sb.AppendLine("SQL / BINDING YOLU:");
                sb.AppendLine(ev.SqlOrBindingPath);
            }

            if (!string.IsNullOrWhiteSpace(ev.DetailText))
            {
                sb.AppendLine();
                sb.AppendLine("DETAY / STACK TRACE:");
                sb.AppendLine(ev.DetailText);
            }

            sb.AppendLine();
            sb.AppendLine("SON 5 BREADCRUMB:");
            if (last5.Count == 0)
            {
                sb.AppendLine("  (Kayıt yok)");
            }
            else
            {
                foreach (var b in last5)
                {
                    sb.AppendLine($"  [{b.TimestampUtc.ToLocalTime():HH:mm:ss.fff}] ({b.Screen}) {b.Action} — {b.Detail}");
                }
            }

            InspectorText = sb.ToString();
        }

        private void NotifyFilterFlags()
        {
            OnPropertyChanged(nameof(IsFilterAll));
            OnPropertyChanged(nameof(IsFilterErrors));
            OnPropertyChanged(nameof(IsFilterWarn));
            OnPropertyChanged(nameof(IsFilterBinding));
            OnPropertyChanged(nameof(IsFilterSql));
            OnPropertyChanged(nameof(IsFilterFreeze));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _hub.EventRecorded -= OnHubEventRecorded;
            _timer.Tick -= OnBatchTimerTick;
            _timer.Stop();
        }
    }
}
