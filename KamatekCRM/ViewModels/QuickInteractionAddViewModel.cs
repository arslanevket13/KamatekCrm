using KamatekCrm.Helpers;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Events;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ViewModels
{
    public partial class QuickInteractionAddViewModel : ViewModelBase
    {
        /// <summary>
        /// Inline kullanımda kayıt başarılı olduğunda tetiklenir.
        /// Parent ViewModel listeyi yenilemek için dinler.
        /// </summary>
        public event Action? OnSaved;
        public event Action<CustomerInteractionDto>? OnSavedAndRequestTask;
        private readonly ICustomerInteractionCommandService _commandService;
        private readonly ICustomerInteractionReadService _readService;
        private readonly IToastService _toastService;
        private readonly ILoadingService _loadingService;
        private readonly IUserAppService _userAppService;

        private string _callerPhone = string.Empty;
        private string _callerName = string.Empty;
        private string _subject = string.Empty;
        private string _summary = string.Empty;
        private string _detailedNotes = string.Empty;
        private InteractionChannel _selectedChannel = InteractionChannel.Phone;
        private InteractionRequestType _selectedRequestType = InteractionRequestType.PriceQuote;
        private InteractionPriority _selectedPriority = InteractionPriority.Normal;
        private bool _requiresFollowUp;
        private DateTime? _followUpDate;
        private bool _requiresManagerAttention;
        private string _managerNotes = string.Empty;

        private int? _selectedCustomerId;
        private string _selectedCustomerName = string.Empty;
        private CustomerPhoneMatchResultDto? _selectedCustomerMatch;

        public ObservableCollection<CustomerPhoneMatchResultDto> PhoneMatches { get; } = new ObservableCollection<CustomerPhoneMatchResultDto>();
        public ObservableCollection<UserListItemDto> Users { get; } = new ObservableCollection<UserListItemDto>();

        private UserListItemDto? _selectedUser;
        public UserListItemDto? SelectedUser
        {
            get => _selectedUser;
            set => SetProperty(ref _selectedUser, value);
        }

        public string CallerPhone
        {
            get => _callerPhone;
            set
            {
                if (SetProperty(ref _callerPhone, value))
                {
                    SearchPhoneDebouncedAsync(value).SafeFireAndForget("QuickInteractionAddViewModel.SearchPhoneDebouncedAsync");
                    NotifySaveCommandsCanExecute();
                }
            }
        }

        public string CallerName
        {
            get => _callerName;
            set
            {
                if (SetProperty(ref _callerName, value))
                    NotifySaveCommandsCanExecute();
            }
        }

        public string Subject
        {
            get => _subject;
            set
            {
                if (SetProperty(ref _subject, value))
                    NotifySaveCommandsCanExecute();
            }
        }

        public string Summary
        {
            get => _summary;
            set
            {
                if (SetProperty(ref _summary, value))
                    NotifySaveCommandsCanExecute();
            }
        }

        public string DetailedNotes
        {
            get => _detailedNotes;
            set => SetProperty(ref _detailedNotes, value);
        }

        public InteractionChannel SelectedChannel
        {
            get => _selectedChannel;
            set => SetProperty(ref _selectedChannel, value);
        }

        public InteractionRequestType SelectedRequestType
        {
            get => _selectedRequestType;
            set => SetProperty(ref _selectedRequestType, value);
        }

        public InteractionPriority SelectedPriority
        {
            get => _selectedPriority;
            set => SetProperty(ref _selectedPriority, value);
        }

        public bool RequiresFollowUp
        {
            get => _requiresFollowUp;
            set
            {
                if (SetProperty(ref _requiresFollowUp, value))
                {
                    if (value && !FollowUpDate.HasValue)
                    {
                        FollowUpDate = DateTime.UtcNow.AddDays(1).ToLocalTime();
                    }
                    else if (!value)
                    {
                        FollowUpDate = null;
                    }
                }
            }
        }

        public DateTime? FollowUpDate
        {
            get => _followUpDate;
            set
            {
                if (SetProperty(ref _followUpDate, value) && value.HasValue && !_requiresFollowUp)
                {
                    RequiresFollowUp = true;
                }
            }
        }

        private void NotifySaveCommandsCanExecute()
        {
            SaveCommand.NotifyCanExecuteChanged();
            SaveAndCreateTaskCommand.NotifyCanExecuteChanged();
        }

        public bool RequiresManagerAttention
        {
            get => _requiresManagerAttention;
            set => SetProperty(ref _requiresManagerAttention, value);
        }

        public string ManagerNotes
        {
            get => _managerNotes;
            set => SetProperty(ref _managerNotes, value);
        }

        public CustomerPhoneMatchResultDto? SelectedCustomerMatch
        {
            get => _selectedCustomerMatch;
            set
            {
                if (SetProperty(ref _selectedCustomerMatch, value) && value != null)
                {
                    _selectedCustomerId = value.CustomerId;
                    _selectedCustomerName = value.FullName;
                    if (string.IsNullOrWhiteSpace(CallerName))
                        CallerName = value.FullName;
                }
            }
        }

        public QuickInteractionAddViewModel(
            ICustomerInteractionCommandService commandService,
            ICustomerInteractionReadService readService,
            IUserAppService userAppService,
            IToastService toastService,
            ILoadingService loadingService)
        {
            _commandService = commandService;
            _readService = readService;
            _userAppService = userAppService;
            _toastService = toastService;
            _loadingService = loadingService;

            LoadUsersAsync().SafeFireAndForget("QuickInteractionAddViewModel.LoadUsersAsync");
            CheckDraftAsync().SafeFireAndForget("QuickInteractionAddViewModel.CheckDraftAsync");
        }

        private async Task LoadUsersAsync()
        {
            try
            {
                var result = await _userAppService.GetAllAsync();
                if (result.IsSuccess && result.Value != null)
                {
                    Users.Clear();
                    foreach (var user in result.Value.Where(u => u.IsActive))
                    {
                        Users.Add(user);
                    }
                }
            }
            catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "QuickInteractionAddViewModel.cs"); }
        }

        private async Task SearchPhoneDebouncedAsync(string phone)
        {
            if (string.IsNullOrWhiteSpace(phone) || phone.Length < 3)
            {
                PhoneMatches.Clear();
                return;
            }

            try
            {
                var result = await _readService.SearchByPhoneAsync(phone);
                if (result.IsSuccess && result.Value != null)
                {
                    PhoneMatches.Clear();
                    foreach (var match in result.Value)
                    {
                        PhoneMatches.Add(match);
                    }
                    if (PhoneMatches.Count == 1)
                    {
                        SelectedCustomerMatch = PhoneMatches.First();
                    }
                }
            }
            catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "QuickInteractionAddViewModel.cs"); }
        }

        [RelayCommand]
        private void SelectQuickType(string typeName)
        {
            switch (typeName)
            {
                case "PriceQuote":
                    SelectedRequestType = InteractionRequestType.PriceQuote;
                    Subject = "Fiyat ve Teklif Talebi";
                    break;
                case "Discovery":
                    SelectedRequestType = InteractionRequestType.Discovery;
                    Subject = "Ücretsiz Keşif Talebi";
                    RequiresFollowUp = true;
                    break;
                case "ServiceStatus":
                    SelectedRequestType = InteractionRequestType.ServiceStatus;
                    Subject = "Cihaz / Servis Durumu Sorgulama";
                    break;
                case "ManagerAgenda":
                    SelectedRequestType = InteractionRequestType.ManagerAgenda;
                    Subject = "Yönetici ile Görüşme Talebi";
                    RequiresManagerAttention = true;
                    SelectedPriority = InteractionPriority.High;
                    break;
                case "Complaint":
                    SelectedRequestType = InteractionRequestType.Complaint;
                    Subject = "Müşteri Şikâyet Bildirimi";
                    RequiresManagerAttention = true;
                    SelectedPriority = InteractionPriority.Critical;
                    break;
                case "CallBack":
                    SelectedRequestType = InteractionRequestType.CallBack;
                    Subject = "Müşteri Geri Aranmak İstiyor";
                    RequiresFollowUp = true;
                    break;
            }
        }

        private bool CanSave()
        {
            return !string.IsNullOrWhiteSpace(CallerName) &&
                   !string.IsNullOrWhiteSpace(CallerPhone) &&
                   !string.IsNullOrWhiteSpace(Subject) &&
                   !string.IsNullOrWhiteSpace(Summary);
        }

        // @anchor: ia1-quick-interaction-prefill
        public async Task PrefillForCustomerAsync(int customerId, string presetSubject)
        {
            if (!string.IsNullOrWhiteSpace(presetSubject))
                Subject = presetSubject.Trim();
            if (customerId <= 0) return;

            try
            {
                var factory = App.ServiceProvider?.GetService(typeof(Microsoft.EntityFrameworkCore.IDbContextFactory<KamatekCrm.Infrastructure.Data.AppDbContext>))
                    as Microsoft.EntityFrameworkCore.IDbContextFactory<KamatekCrm.Infrastructure.Data.AppDbContext>;
                if (factory is null) return;

                await using var ctx = await factory.CreateDbContextAsync();
                var customer = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleOrDefaultAsync(
                    Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AsNoTracking(ctx.Customers),
                    c => c.Id == customerId);
                if (customer is null) return;

                _selectedCustomerId = customer.Id;
                _selectedCustomerName = !string.IsNullOrWhiteSpace(customer.FullName) ? customer.FullName : (customer.CompanyName ?? string.Empty);
                CallerName = _selectedCustomerName ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(customer.PhoneNumber))
                    CallerPhone = customer.PhoneNumber;
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Hızlı talep müşteri ön dolumu başarısız: {CustomerId}", customerId);
            }
        }

        [RelayCommand(CanExecute = nameof(CanSave))]
        private async Task SaveAsync(Window? window)
        {
            await SaveCoreAsync(window, createTaskAfterSave: false);
        }

        [RelayCommand(CanExecute = nameof(CanSave))]
        private async Task SaveAndCreateTaskAsync(Window? window)
        {
            if (!RequiresFollowUp)
            {
                RequiresFollowUp = true;
            }
            await SaveCoreAsync(window, createTaskAfterSave: true);
        }

        private async Task SaveCoreAsync(Window? window, bool createTaskAfterSave)
        {
            _loadingService.Show();
            try
            {
                DateTime? followUpUtc = null;
                if (RequiresFollowUp)
                {
                    var d = FollowUpDate ?? DateTime.UtcNow.AddDays(1).ToLocalTime();
                    followUpUtc = d.Kind switch
                    {
                        DateTimeKind.Utc => d,
                        DateTimeKind.Local => d.ToUniversalTime(),
                        _ => DateTime.SpecifyKind(d, DateTimeKind.Local).ToUniversalTime()
                    };
                }

                var dto = new CreateCustomerInteractionDto
                {
                    IdempotencyKey = Guid.NewGuid(),
                    CustomerId = _selectedCustomerId,
                    CustomerName = _selectedCustomerName,
                    CallerName = CallerName.Trim(),
                    CallerPhone = CallerPhone.Trim(),
                    Channel = SelectedChannel,
                    RequestType = SelectedRequestType,
                    Subject = Subject.Trim(),
                    Summary = Summary.Trim(),
                    DetailedNotes = DetailedNotes?.Trim(),
                    Priority = SelectedPriority,
                    AssignedToUserId = SelectedUser?.Id,
                    AssignedToUsername = SelectedUser?.AdSoyad,
                    RequiresFollowUp = RequiresFollowUp,
                    FollowUpDate = followUpUtc,
                    RequiresManagerAttention = RequiresManagerAttention,
                    ManagerNotes = ManagerNotes?.Trim()
                };

                var res = await _commandService.CreateAsync(dto);
                if (res.IsSuccess && res.Value != null)
                {
                    var created = res.Value;
                    _toastService.ShowSuccess(
                        "Başarılı",
                        createTaskAfterSave
                            ? $"{created.InteractionNumber} kaydedildi; görev oluşturma penceresi açılıyor."
                            : $"{created.InteractionNumber} numaralı görüşme kaydı oluşturuldu.");
                    await _commandService.ClearDraftAsync();

                    // Diğer açık ViewModel'leri senkronize et
                    EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                        created.Id,
                        created.InteractionNumber,
                        created.CustomerId,
                        InteractionChangeType.Created));

                    if (window != null)
                    {
                        window.Close();
                    }
                    else
                    {
                        // Inline kullanım: formu sıfırla ve parent'ı bilgilendir
                        ResetForm();
                        if (createTaskAfterSave)
                        {
                            OnSavedAndRequestTask?.Invoke(created);
                        }
                        else
                        {
                            OnSaved?.Invoke();
                        }
                    }
                }
                else
                {
                    var err = res.Error;
                    if (string.IsNullOrWhiteSpace(err) || ToastService.ContainsRawDatabaseError(err))
                    {
                        var correlationId = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
                        Serilog.Log.Error("Hızlı görüşme kaydı oluşturulamadı [CorrelationId: {CorrelationId}] Detay: {Error}", correlationId, err);
                        _toastService.ShowError($"Kayıt oluşturulamadı. (Ref: {correlationId})", "Hata");
                    }
                    else
                    {
                        _toastService.ShowError(err, "Hata");
                    }
                }
            }
            catch (Exception ex)
            {
                var correlationId = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
                Serilog.Log.Error(ex, "Hızlı görüşme kaydı sırasında hata oluştu [CorrelationId: {CorrelationId}]", correlationId);
                _toastService.ShowError($"Görüşme kaydı oluşturulamadı. Lütfen tekrar deneyin. (Ref: {correlationId})", "Hata");
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        private async Task CheckDraftAsync()
        {
            try
            {
                var res = await _commandService.GetDraftAsync();
                if (res.IsSuccess && !string.IsNullOrWhiteSpace(res.Value))
                {
                    var draft = System.Text.Json.JsonSerializer.Deserialize<CreateCustomerInteractionDto>(res.Value);
                    if (draft != null)
                    {
                        CallerName = draft.CallerName ?? string.Empty;
                        CallerPhone = draft.CallerPhone ?? string.Empty;
                        Subject = draft.Subject ?? string.Empty;
                        Summary = draft.Summary ?? string.Empty;
                        DetailedNotes = draft.DetailedNotes ?? string.Empty;
                    }
                }
            }
            catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "QuickInteractionAddViewModel.cs"); }
        }

        /// <summary>
        /// Tüm form alanlarını varsayılan değerlerine sıfırlar.
        /// Inline kullanımda kayıt sonrası çağrılır.
        /// </summary>
        public void ResetForm()
        {
            CallerPhone = string.Empty;
            CallerName = string.Empty;
            Subject = string.Empty;
            Summary = string.Empty;
            DetailedNotes = string.Empty;
            SelectedChannel = InteractionChannel.Phone;
            SelectedRequestType = InteractionRequestType.PriceQuote;
            SelectedPriority = InteractionPriority.Normal;
            RequiresFollowUp = false;
            FollowUpDate = null;
            RequiresManagerAttention = false;
            ManagerNotes = string.Empty;
            SelectedUser = null;
            SelectedCustomerMatch = null;
            _selectedCustomerId = null;
            _selectedCustomerName = string.Empty;
            PhoneMatches.Clear();
            NotifySaveCommandsCanExecute();
        }
    }
}
