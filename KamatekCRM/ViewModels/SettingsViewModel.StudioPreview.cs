using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Helpers;
using KamatekCrm.Services;

namespace KamatekCrm.ViewModels
{
    public sealed partial class ThemeCardItem : ObservableObject
    {
        [ObservableProperty]
        private bool _isSelected;

        public ThemeCardItem(string themeKey, string displayName, string subtitle, string symbolKey, bool isSelected)
        {
            ThemeKey = themeKey;
            DisplayName = displayName;
            Subtitle = subtitle;
            SymbolKey = symbolKey;
            _isSelected = isSelected;
        }

        public string ThemeKey { get; }
        public string DisplayName { get; }
        public string Subtitle { get; }
        public string SymbolKey { get; }
    }

    /// <summary>
    /// Ayarlar Stüdyosu (AY2A) — kategorize sol menü durumu, canlı 80mm fiş &amp; A4 başlık
    /// önizlemesi, 3-tema görsel kartları ve yedekleme/sağlık UI rozetleri.
    /// </summary>
    // @anchor: settings-vm-studio-preview-ay2a
    public partial class SettingsViewModel
    {
        private bool _studioPreviewInitialized;
        private string _selectedSettingsSection = "Company";
        private bool _isReceiptPreviewMode = true;
        private bool _isRestoreConfirmOpen;

        public ObservableCollection<ThemeCardItem> ThemeCards { get; } = new();

        public string SelectedSettingsSection
        {
            get => _selectedSettingsSection;
            set
            {
                if (SetProperty(ref _selectedSettingsSection, value))
                {
                    OnPropertyChanged(nameof(IsCompanySection));
                    OnPropertyChanged(nameof(IsBackupHealthSection));
                    OnPropertyChanged(nameof(IsThemeSection));
                    OnPropertyChanged(nameof(IsDocumentsSection));
                    OnPropertyChanged(nameof(IsNetworkDbSection));
                    OnPropertyChanged(nameof(IsAutomationSection));

                    if (value == "BackupHealth" && HealthSnapshot is null && IsNotBusy())
                        RefreshHealthAndBackupHistoryCommand.Execute(null);
                    else if (value == "Automation" && IsNotBusy())
                        LoadAutomationRulesCommand.Execute(null);
                }
            }
        }

        public bool IsCompanySection => SelectedSettingsSection == "Company";
        public bool IsBackupHealthSection => SelectedSettingsSection == "BackupHealth";
        public bool IsThemeSection => SelectedSettingsSection == "Theme";
        public bool IsDocumentsSection => SelectedSettingsSection == "Documents";
        public bool IsNetworkDbSection => SelectedSettingsSection == "NetworkDb";

        public bool IsReceiptPreviewMode
        {
            get => _isReceiptPreviewMode;
            set
            {
                if (SetProperty(ref _isReceiptPreviewMode, value))
                    OnPropertyChanged(nameof(IsA4PreviewMode));
            }
        }

        public bool IsA4PreviewMode => !IsReceiptPreviewMode;

        // ═══ Canlı 80mm Fiş & A4 Başlık Önizleme (CompanyBrandProfile / PdfService Tek Kaynak) ═══
        public string PreviewCompanyTitle =>
            string.IsNullOrWhiteSpace(CompanyName) ? "KAMATEK" : CompanyName.Trim();

        public string PreviewCompanySubtitle =>
            string.IsNullOrWhiteSpace(CompanySubtitle) ? "ELEKTRİK VE GÜVENLİK SİSTEMLERİ" : CompanySubtitle.Trim();

        public string PreviewTaxLine
        {
            get
            {
                var office = string.IsNullOrWhiteSpace(TaxOffice) ? "Vergi Dairesi" : TaxOffice.Trim();
                var no = string.IsNullOrWhiteSpace(TaxNumber) ? "-----------" : TaxNumber.Trim();
                return $"V.D.: {office} · V.No: {no}";
            }
        }

        public string PreviewContactLine
        {
            get
            {
                var phone = string.IsNullOrWhiteSpace(CompanyPhone) ? "-" : CompanyPhone.Trim();
                var mail = string.IsNullOrWhiteSpace(CompanyEmail) ? "-" : CompanyEmail.Trim();
                return $"{phone} · {mail}";
            }
        }

        public string PreviewIbanLine =>
            string.IsNullOrWhiteSpace(IbanTry) ? (string.IsNullOrWhiteSpace(CompanyIban) ? "IBAN tanımlanmadı" : CompanyIban.Trim()) : IbanTry.Trim();

        public string PreviewSampleDocNo =>
            $"TEK-{DateTime.UtcNow.ToLocalTime():yyyyMMdd}-001";

        public string PreviewFooterText =>
            string.IsNullOrWhiteSpace(CompanyAddress)
                ? "Bizi tercih ettiğiniz için teşekkür ederiz."
                : $"{CompanyAddress.Trim()} · Teşekkür ederiz.";

        public ImageSource? PreviewLogoImage => LogoPreviewSource;

        // ═══ Yedekleme & Sağlık Biçimlendirilmiş Rozetler ═══
        public string PingText =>
            HealthSnapshot is null ? "-" : (HealthSnapshot.DatabaseReachable ? $"{HealthSnapshot.DatabasePingMs} ms" : "Kapalı");

        public string DbSizeText =>
            HealthSnapshot is null || HealthSnapshot.DatabaseSizeBytes <= 0
                ? "-"
                : $"{HealthSnapshot.DatabaseSizeBytes / (1024.0 * 1024.0):N1} MB";

        public string FreeDiskText =>
            HealthSnapshot is null ? "-" : $"{HealthSnapshot.FreeDiskSpaceGb:N1} GB";

        public string PgToolsStatusText
        {
            get
            {
                if (HealthSnapshot is null) return "Kontrol edilmedi";
                var dump = !string.IsNullOrWhiteSpace(HealthSnapshot.PgDumpPath) ? $"pg_dump v{HealthSnapshot.PgDumpMajorVersion}" : "pg_dump yok";
                var restore = !string.IsNullOrWhiteSpace(HealthSnapshot.PgRestorePath) ? "pg_restore hazır" : "pg_restore yok";
                return $"{dump} · {restore}";
            }
        }

        public string BackupFreshnessLabel
        {
            get
            {
                if (HealthSnapshot is null) return "-";
                if (!HealthSnapshot.HoursSinceLastVerifiedBackup.HasValue) return "Doğrulanmış yedek yok";
                return $"{HealthSnapshot.HoursSinceLastVerifiedBackup:N1} saat önce";
            }
        }

        public bool IsRestoreConfirmOpen
        {
            get => _isRestoreConfirmOpen;
            set => SetProperty(ref _isRestoreConfirmOpen, value);
        }

        public string SelectedRestoreFilePath => PendingRestoreFilePath ?? string.Empty;
        public bool CanConfirmRestore => CanExecuteTypedRestore();

        private void InitializeStudioPreview()
        {
            if (_studioPreviewInitialized) return;
            _studioPreviewInitialized = true;

            var activeTheme = string.IsNullOrWhiteSpace(ThemeService.CurrentThemeName)
                ? "PremiumLight"
                : ThemeService.CurrentThemeName;

            ThemeCards.Clear();
            ThemeCards.Add(new ThemeCardItem("PremiumLight", "Premium Light", "Aydınlık yüksek kontrast", "WeatherSunny24", activeTheme == "PremiumLight"));
            ThemeCards.Add(new ThemeCardItem("MidnightDark", "Midnight Dark", "Koyu göz dostu yüzey", "WeatherMoon24", activeTheme == "MidnightDark"));
            ThemeCards.Add(new ThemeCardItem("Glassmorphism", "Glassmorphism", "Modern cam akrilik", "Sparkle24", activeTheme == "Glassmorphism"));

            PropertyChanged += OnStudioPreviewSourceChanged;
        }

        private void OnStudioPreviewSourceChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(CompanyName):
                    OnPropertyChanged(nameof(PreviewCompanyTitle));
                    break;
                case nameof(CompanySubtitle):
                    OnPropertyChanged(nameof(PreviewCompanySubtitle));
                    break;
                case nameof(TaxOffice):
                case nameof(TaxNumber):
                    OnPropertyChanged(nameof(PreviewTaxLine));
                    break;
                case nameof(CompanyPhone):
                case nameof(CompanyEmail):
                    OnPropertyChanged(nameof(PreviewContactLine));
                    break;
                case nameof(IbanTry):
                case nameof(CompanyIban):
                    OnPropertyChanged(nameof(PreviewIbanLine));
                    break;
                case nameof(CompanyAddress):
                    OnPropertyChanged(nameof(PreviewFooterText));
                    break;
                case nameof(LogoPreviewSource):
                    OnPropertyChanged(nameof(PreviewLogoImage));
                    break;
                case nameof(HealthSnapshot):
                    OnPropertyChanged(nameof(PingText));
                    OnPropertyChanged(nameof(DbSizeText));
                    OnPropertyChanged(nameof(FreeDiskText));
                    OnPropertyChanged(nameof(PgToolsStatusText));
                    OnPropertyChanged(nameof(BackupFreshnessLabel));
                    break;
                case nameof(PendingRestoreFilePath):
                    OnPropertyChanged(nameof(SelectedRestoreFilePath));
                    OnPropertyChanged(nameof(CanConfirmRestore));
                    break;
                case nameof(RestoreConfirmationInput):
                    OnPropertyChanged(nameof(CanConfirmRestore));
                    break;
            }
        }

        [RelayCommand]
        private void SetSettingsSection(string? section)
        {
            SelectedSettingsSection = section?.Trim() switch
            {
                "BackupHealth" => "BackupHealth",
                "Theme" => "Theme",
                "Documents" => "Documents",
                "NetworkDb" => "NetworkDb",
                "Automation" => "Automation",
                _ => "Company"
            };
        }

        [RelayCommand]
        private void SetPreviewMode(string? mode)
        {
            IsReceiptPreviewMode = !string.Equals(mode, "A4", StringComparison.OrdinalIgnoreCase);
        }

        [RelayCommand]
        private void SelectThemeCard(string? themeKey)
        {
            if (string.IsNullOrWhiteSpace(themeKey) || !ThemeService.AvailableThemes.Contains(themeKey))
                return;

            ThemeService.ChangeTheme(themeKey);
            foreach (var card in ThemeCards)
                card.IsSelected = card.ThemeKey == themeKey;

            var match = AvailableThemes.FirstOrDefault(t => t.Id == themeKey);
            if (match is not null)
                SelectedTheme = match;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async System.Threading.Tasks.Task PickRestoreFileInlineAsync()
        {
            if (!EnsureSettingsAuthorized()) return;
            if (_dialogService is null)
            {
                _toastService?.ShowError("Dosya Seçilemedi", "Diyalog servisi kullanılamıyor.");
                return;
            }

            var path = await _dialogService.ShowOpenFileDialogAsync(
                "Geri Yüklenecek Yedek Dosyasını Seçin",
                "Kamatek PostgreSQL Yedeği (*.backup)|*.backup");

            if (string.IsNullOrWhiteSpace(path)) return;

            PendingRestoreFilePath = path;
            RestoreConfirmationInput = string.Empty;
            IsRestoreConfirmOpen = true;
        }

        [RelayCommand]
        private void ToggleRestoreConfirm()
        {
            IsRestoreConfirmOpen = !IsRestoreConfirmOpen;
            if (!IsRestoreConfirmOpen)
                RestoreConfirmationInput = string.Empty;
        }
    }
}
