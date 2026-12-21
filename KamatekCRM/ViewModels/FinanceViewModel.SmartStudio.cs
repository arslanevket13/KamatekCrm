using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services.Finance;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    public enum FinanceStudioMode
    {
        Expense,
        Income,
        Transfer
    }

    public sealed partial class BanknoteDenominationRow : ObservableObject
    {
        private readonly Action _onChanged;

        [ObservableProperty]
        [NotifyPropertyChangedFor(nameof(LineTotal))]
        private int _count;

        public BanknoteDenominationRow(decimal denomination, Action onChanged)
        {
            Denomination = denomination;
            Label = $"{denomination:N0} ₺";
            _onChanged = onChanged;
        }

        public decimal Denomination { get; }
        public string Label { get; }
        public decimal LineTotal => FinancialCalculator.RoundMoney(Denomination * Count);

        partial void OnCountChanged(int value)
        {
            if (value < 0)
            {
                _count = 0;
                OnPropertyChanged(nameof(Count));
                OnPropertyChanged(nameof(LineTotal));
            }

            _onChanged();
        }

        [RelayCommand]
        private void Increment() => Count++;

        [RelayCommand]
        private void Decrement()
        {
            if (Count > 0) Count--;
        }
    }

    /// <summary>
    /// FinanceView Smart Input Studio (FU2A) — birleşik Gider/Gelir/Virman stüdyosu,
    /// satır içi tutar hesaplayıcı, canlı bakiye önizleme ve Z-Raporu banknot sayacı.
    /// </summary>
    // @anchor: finance-vm-smart-studio
    public partial class FinanceViewModel
    {
        private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");

        private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> CategoryDescriptionPresets =
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["Kira"] = new[] { "Aylık işyeri kirası", "Depo kirası", "Aidat ödemesi" },
                ["Elektrik / Fatura"] = new[] { "Elektrik faturası", "Su faturası", "İnternet / Telefon", "Doğalgaz faturası" },
                ["Yakıt / Araç"] = new[] { "Servis aracı yakıt", "Araç bakım / lastik", "Otopark / HGS" },
                ["Personel"] = new[] { "Maaş ödemesi", "Personel avans", "Yemek / Yol desteği" },
                ["Kargo / Nakliye"] = new[] { "Yurtiçi kargo ödemesi", "Malzeme nakliye", "Kurye bedeli" },
                ["Vergi / Resmi"] = new[] { "KDV / Stopaj ödemesi", "SGK primi", "Belediye harcı" },
                ["Bakım / Onarım"] = new[] { "Ofis / dükkan bakım", "Ekipman tamiri", "Temizlik hizmeti" },
                ["Malzeme / Sarf"] = new[] { "Sarf malzeme alımı", "Ambalaj / Poşet", "Kırtasiye" },
                ["Genel"] = new[] { "Genel işletme gideri", "Tahsilat", "Düzeltme kaydı" },
                ["Diğer"] = new[] { "Muhtelif gider", "Muhtelif gelir" }
            };

        private bool _smartStudioInitialized;
        private FinanceStudioMode _studioMode = FinanceStudioMode.Expense;
        private string _amountExpressionText = string.Empty;
        private string _amountExpressionError = string.Empty;
        private bool _useBanknoteCounter;
        private decimal _coinsAmount;

        public IReadOnlyList<string> QuickCategories { get; } = new[]
        {
            "Kira",
            "Elektrik / Fatura",
            "Yakıt / Araç",
            "Personel",
            "Kargo / Nakliye",
            "Vergi / Resmi",
            "Bakım / Onarım",
            "Malzeme / Sarf",
            "Diğer"
        };

        public IReadOnlyList<string> VarianceReasonChips { get; } = new[]
        {
            "Küsürat Yuvarlama",
            "Eksik Fiş/Makbuz",
            "Kasa Avansı",
            "Sayım Hatası"
        };

        public ObservableCollection<string> SuggestedDescriptions { get; } = new();
        public ObservableCollection<BanknoteDenominationRow> BanknoteRows { get; } = new();

        public FinanceStudioMode StudioMode
        {
            get => _studioMode;
            set
            {
                if (SetProperty(ref _studioMode, value))
                {
                    OnPropertyChanged(nameof(IsStudioExpenseMode));
                    OnPropertyChanged(nameof(IsStudioIncomeMode));
                    OnPropertyChanged(nameof(IsStudioTransferMode));
                    OnPropertyChanged(nameof(StudioHeaderTitle));
                    NotifySmartStudioBalancePreviews();
                }
            }
        }

        public bool IsStudioExpenseMode => StudioMode == FinanceStudioMode.Expense;
        public bool IsStudioIncomeMode => StudioMode == FinanceStudioMode.Income;
        public bool IsStudioTransferMode => StudioMode == FinanceStudioMode.Transfer;

        public string StudioHeaderTitle => StudioMode switch
        {
            FinanceStudioMode.Income => "Hızlı Gelir Kaydı",
            FinanceStudioMode.Transfer => "Hesaplar Arası Virman",
            _ => "Hızlı Gider Kaydı"
        };

        public string AmountExpressionText
        {
            get => _amountExpressionText;
            set
            {
                if (SetProperty(ref _amountExpressionText, value))
                    AmountExpressionError = string.Empty;
            }
        }

        public string AmountExpressionError
        {
            get => _amountExpressionError;
            private set
            {
                if (SetProperty(ref _amountExpressionError, value))
                    OnPropertyChanged(nameof(HasAmountExpressionError));
            }
        }

        public bool HasAmountExpressionError => !string.IsNullOrWhiteSpace(AmountExpressionError);

        // ═══ Canlı Bakiye Önizleme (Gider / Gelir) ═══
        public decimal SelectedAccountCurrentBalance => EntryAccount?.CurrentBalance ?? 0m;

        public decimal SelectedAccountProjectedBalance
        {
            get
            {
                if (EntryAccount is null) return 0m;
                var delta = EntryIsIncome ? EntryAmount : -EntryAmount;
                return FinancialCalculator.RoundMoney(EntryAccount.CurrentBalance + delta);
            }
        }

        public bool IsProjectedBalanceNegative => SelectedAccountProjectedBalance < 0m;

        // ═══ Canlı Bakiye Önizleme (Virman) ═══
        public decimal TransferSourceCurrentBalance => TransferSourceAccount?.CurrentBalance ?? 0m;

        public decimal TransferSourceProjectedBalance =>
            TransferSourceAccount is null
                ? 0m
                : FinancialCalculator.RoundMoney(TransferSourceAccount.CurrentBalance - TransferAmount);

        public bool IsTransferSourceProjectedNegative => TransferSourceProjectedBalance < 0m;

        public decimal TransferTargetCurrentBalance => TransferTargetAccount?.CurrentBalance ?? 0m;

        public decimal TransferTargetProjectedBalance =>
            TransferTargetAccount is null
                ? 0m
                : FinancialCalculator.RoundMoney(TransferTargetAccount.CurrentBalance + TransferAmount);

        // ═══ Z-Raporu Banknot Sayacı ═══
        public bool UseBanknoteCounter
        {
            get => _useBanknoteCounter;
            set
            {
                if (SetProperty(ref _useBanknoteCounter, value) && value)
                    RecalculateBanknoteTotal();
            }
        }

        public decimal CoinsAmount
        {
            get => _coinsAmount;
            set
            {
                var safe = Math.Max(0m, FinancialCalculator.RoundMoney(value));
                if (SetProperty(ref _coinsAmount, safe))
                    RecalculateBanknoteTotal();
            }
        }

        public decimal BanknoteTotalAmount =>
            FinancialCalculator.RoundMoney(BanknoteRows.Sum(r => r.LineTotal) + CoinsAmount);

        public void InitializeSmartStudio()
        {
            if (_smartStudioInitialized) return;
            _smartStudioInitialized = true;

            foreach (var denom in new[] { 200m, 100m, 50m, 20m, 10m, 5m })
            {
                BanknoteRows.Add(new BanknoteDenominationRow(denom, RecalculateBanknoteTotal));
            }

            PropertyChanged += OnSmartStudioBasePropertyChanged;
            RefreshSuggestedDescriptions(EntryCategory);
            SyncAmountExpressionFromActiveMode();
        }

        private void OnSmartStudioBasePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(EntryAccount):
                case nameof(EntryAmount):
                case nameof(EntryIsIncome):
                case nameof(TransferSourceAccount):
                case nameof(TransferTargetAccount):
                case nameof(TransferAmount):
                    NotifySmartStudioBalancePreviews();
                    break;
                case nameof(EntryCategory):
                    RefreshSuggestedDescriptions(EntryCategory);
                    break;
            }
        }

        private void NotifySmartStudioBalancePreviews()
        {
            OnPropertyChanged(nameof(SelectedAccountCurrentBalance));
            OnPropertyChanged(nameof(SelectedAccountProjectedBalance));
            OnPropertyChanged(nameof(IsProjectedBalanceNegative));
            OnPropertyChanged(nameof(TransferSourceCurrentBalance));
            OnPropertyChanged(nameof(TransferSourceProjectedBalance));
            OnPropertyChanged(nameof(IsTransferSourceProjectedNegative));
            OnPropertyChanged(nameof(TransferTargetCurrentBalance));
            OnPropertyChanged(nameof(TransferTargetProjectedBalance));
        }

        private void RefreshSuggestedDescriptions(string? category)
        {
            SuggestedDescriptions.Clear();
            var key = string.IsNullOrWhiteSpace(category) ? "Genel" : category;
            if (!CategoryDescriptionPresets.TryGetValue(key, out var presets))
                presets = CategoryDescriptionPresets["Genel"];

            foreach (var item in presets)
                SuggestedDescriptions.Add(item);
        }

        private void RecalculateBanknoteTotal()
        {
            var total = BanknoteTotalAmount;
            OnPropertyChanged(nameof(BanknoteTotalAmount));
            if (UseBanknoteCounter)
                CountedCashInput = total;
        }

        private void SyncAmountExpressionFromActiveMode()
        {
            var current = StudioMode == FinanceStudioMode.Transfer ? TransferAmount : EntryAmount;
            AmountExpressionText = current > 0m ? current.ToString("N2", TrCulture) : string.Empty;
            AmountExpressionError = string.Empty;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void SetStudioMode(string? mode)
        {
            var target = mode?.Trim() switch
            {
                "Income" => FinanceStudioMode.Income,
                "Transfer" => FinanceStudioMode.Transfer,
                _ => FinanceStudioMode.Expense
            };

            StudioMode = target;
            if (target == FinanceStudioMode.Transfer)
            {
                IsEntryDrawerOpen = false;
                IsTransferDrawerOpen = true;
            }
            else
            {
                EntryIsIncome = target == FinanceStudioMode.Income;
                IsTransferDrawerOpen = false;
                IsEntryDrawerOpen = true;
            }

            SyncAmountExpressionFromActiveMode();
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void EvaluateAmountExpression()
        {
            if (string.IsNullOrWhiteSpace(AmountExpressionText))
            {
                if (StudioMode == FinanceStudioMode.Transfer) TransferAmount = 0m;
                else EntryAmount = 0m;
                AmountExpressionError = string.Empty;
                return;
            }

            if (InlineMoneyExpressionEvaluator.TryEvaluate(AmountExpressionText, out var evaluated))
            {
                if (StudioMode == FinanceStudioMode.Transfer) TransferAmount = evaluated;
                else EntryAmount = evaluated;
                AmountExpressionText = evaluated.ToString("N2", TrCulture);
                AmountExpressionError = string.Empty;
            }
            else
            {
                AmountExpressionError = "Geçersiz tutar veya işlem ifadesi.";
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void AddQuickAmount(object? deltaObj)
        {
            decimal delta = deltaObj switch
            {
                decimal d => d,
                int i => i,
                double db => (decimal)db,
                string s when decimal.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => 0m
            };
            if (delta <= 0m) return;
            var current = StudioMode == FinanceStudioMode.Transfer ? TransferAmount : EntryAmount;
            var updated = FinancialCalculator.RoundMoney(current + delta);
            if (StudioMode == FinanceStudioMode.Transfer) TransferAmount = updated;
            else EntryAmount = updated;
            AmountExpressionText = updated.ToString("N2", TrCulture);
            AmountExpressionError = string.Empty;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void ClearAmount()
        {
            if (StudioMode == FinanceStudioMode.Transfer) TransferAmount = 0m;
            else EntryAmount = 0m;
            AmountExpressionText = string.Empty;
            AmountExpressionError = string.Empty;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void SwapTransferAccounts()
        {
            var prevSource = TransferSourceAccount;
            TransferSourceAccount = TransferTargetAccount;
            TransferTargetAccount = prevSource;
            NotifySmartStudioBalancePreviews();
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void ApplyTransferRatio(object? ratioObj)
        {
            decimal ratio = ratioObj switch
            {
                decimal d => d,
                double db => (decimal)db,
                string s when decimal.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => 0m
            };
            var safeRatio = Math.Clamp(ratio, 0m, 1m);
            var available = Math.Max(0m, TransferSourceAccount?.CurrentBalance ?? 0m);
            var amount = FinancialCalculator.RoundMoney(available * safeRatio);
            TransferAmount = amount;
            AmountExpressionText = amount > 0m ? amount.ToString("N2", TrCulture) : string.Empty;
            AmountExpressionError = string.Empty;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void SelectCategoryChip(string? category)
        {
            if (string.IsNullOrWhiteSpace(category)) return;
            EntryCategory = category;
            RefreshSuggestedDescriptions(category);
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void ApplyDescriptionChip(string? description)
        {
            if (string.IsNullOrWhiteSpace(description)) return;
            if (StudioMode == FinanceStudioMode.Transfer)
                TransferDescription = description;
            else
                EntryDescription = description;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void ResetBanknoteCounter()
        {
            foreach (var row in BanknoteRows)
                row.Count = 0;

            CoinsAmount = 0m;
            OnPropertyChanged(nameof(BanknoteTotalAmount));
            if (UseBanknoteCounter)
                CountedCashInput = 0m;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void ApplyVarianceReasonChip(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return;
            ClosingNotes = string.IsNullOrWhiteSpace(ClosingNotes)
                ? reason
                : $"{ClosingNotes} · {reason}";
        }

        [RelayCommand(CanExecute = nameof(CanRunAccountCreate))]
        private void SelectAccountTypeCard(string? accountType)
        {
            if (accountType is "Cash" or "Bank" or "Pos")
                NewAccountType = accountType;
        }

        [RelayCommand(CanExecute = nameof(CanRunAccountCreate))]
        private void SelectCurrencyChip(string? currency)
        {
            if (currency is "TRY" or "USD" or "EUR")
                NewAccountCurrency = currency;
        }
    }
}
