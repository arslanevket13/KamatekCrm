using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Settings;
using Serilog;

namespace KamatekCrm.Services;

public sealed record InstallProgress(
    string Stage,
    string Message,
    double? PercentComplete = null);

public sealed record AutoInstallResult(
    ProvisioningSummary Provisioning,
    string OneTimeSuperuserPassword,
    string InstalledVersion,
    string ServiceName,
    int Port,
    string InstallerSource);

public interface IPostgresAutoInstallerService
{
    Task<Result<AutoInstallResult>> InstallAndProvisionAsync(
        int targetPort = 5432,
        bool allowLanAccess = false,
        IProgress<InstallProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// PostgreSQL kurulu olmayan Windows makinelerinde bağımsız PostgreSQL 17 x64 kurulumunu
/// sessiz (unattended) olarak gerçekleştirir, servisin açılmasını bekler ve
/// PostgresProvisioningService ile veritabanını otomatik hazırlar.
/// Üretilen postgres superuser parolası ASLA diske veya loglara yazılmaz; yalnızca bellek içinde tek seferlik döner.
/// </summary>
public sealed class PostgresAutoInstallerService : IPostgresAutoInstallerService
{
    // Resmi EDB PostgreSQL 17 Windows x64 kurulum adresi (appsettings.json -> DatabaseSettings:PostgresInstallerUrl ile ezilebilir)
    private const string DefaultEdbInstallerUrl =
        "https://get.enterprisedb.com/postgresql/postgresql-17.4-1-windows-x64.exe";

    private const int SuperuserPasswordLength = 20;
    // Windows komut satırı tırnak/kaçış sorunlarını sıfırlamak için yalnızca alfanümerik güçlü havuz
    private const string SafeCliPasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    private static readonly TimeSpan ServiceReadyTimeout = TimeSpan.FromSeconds(180);

    private readonly ISystemPostgresDetector _detector;
    private readonly IPostgresProvisioningService _provisioningService;

    public PostgresAutoInstallerService(
        ISystemPostgresDetector detector,
        IPostgresProvisioningService provisioningService)
    {
        _detector = detector;
        _provisioningService = provisioningService;
    }

    public async Task<Result<AutoInstallResult>> InstallAndProvisionAsync(
        int targetPort = 5432,
        bool allowLanAccess = false,
        IProgress<InstallProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var port = targetPort is > 0 and <= 65535 ? targetPort : 5432;
        string? tempInstallerPath = null;

        // @anchor: system-postgres-auto-install
        try
        {
            // 1) Tek seferlik kriptografik postgres superuser parolası üret (ASLA loglama / diske yazma)
            var superPassword = GenerateCliSafePassword(SuperuserPasswordLength);

            // 2) Kurulum kaynağını sırayla çözümle:
            //    (a) SetupAssets\postgresql-*-windows-x64.exe (çevrimdışı yerel paket)
            //    (b) Yapılandırılabilir resmi EDB x64 indirici veya winget sessiz kurulum
            var offlineInstaller = FindLocalOfflineInstaller();
            string installerSource;

            if (!string.IsNullOrWhiteSpace(offlineInstaller))
            {
                installerSource = $"Yerel Kurulum Paketi ({Path.GetFileName(offlineInstaller)})";
                progress?.Report(new InstallProgress("Hazırlık", $"Yerel PostgreSQL kurulum paketi bulundu: {Path.GetFileName(offlineInstaller)}", 10));

                var runResult = await RunElevatedEdbInstallerAsync(
                    offlineInstaller,
                    superPassword,
                    port,
                    progress,
                    cancellationToken).ConfigureAwait(false);

                if (runResult.IsFailure)
                    return Result.Failure<AutoInstallResult>(runResult.Error);
            }
            else
            {
                // Önce yapılandırılmış veya resmi EDB x64 indiricisiyle ilerleme takipli indirme dene;
                // başarısız olursa winget sessiz kurulumuna düş.
                var installerUrl = ResolveInstallerUrl();
                var downloaded = await TryDownloadInstallerAsync(installerUrl, progress, cancellationToken).ConfigureAwait(false);

                if (downloaded.Success && !string.IsNullOrWhiteSpace(downloaded.FilePath))
                {
                    tempInstallerPath = downloaded.FilePath;
                    installerSource = "Resmi EDB PostgreSQL x64 İndiricisi";

                    var runResult = await RunElevatedEdbInstallerAsync(
                        tempInstallerPath,
                        superPassword,
                        port,
                        progress,
                        cancellationToken).ConfigureAwait(false);

                    if (runResult.IsFailure)
                        return Result.Failure<AutoInstallResult>(runResult.Error);
                }
                else if (await IsWingetAvailableAsync(cancellationToken).ConfigureAwait(false))
                {
                    installerSource = "Windows Package Manager (winget)";
                    var wingetResult = await RunElevatedWingetInstallAsync(
                        superPassword,
                        port,
                        progress,
                        cancellationToken).ConfigureAwait(false);

                    if (wingetResult.IsFailure)
                        return Result.Failure<AutoInstallResult>(wingetResult.Error);
                }
                else
                {
                    return Result.Failure<AutoInstallResult>(
                        $"PostgreSQL kurulum paketi indirilemedi ({downloaded.ErrorMessage ?? "ağ hatası"}) ve sistemde winget bulunamadı. " +
                        "İnternet bağlantınızı kontrol edin veya kurulum dosyasını SetupAssets klasörüne yerleştirin.");
                }
            }

            // 3) Windows servisinin (postgresql-x64-*) Running olmasını ve portun yanıt vermesini bekle (180s)
            progress?.Report(new InstallProgress("Servis", "PostgreSQL Windows servisinin hazır olması bekleniyor...", 72));
            var detected = await WaitForInstalledServiceReadyAsync(port, progress, cancellationToken).ConfigureAwait(false);
            if (detected is null)
            {
                return Result.Failure<AutoInstallResult>(
                    "PostgreSQL kurulumu tamamlandı ancak Windows servisi 180 saniye içinde yanıt vermedi. " +
                    "Windows Hizmetler (services.msc) üzerinden postgresql-x64-* servisini kontrol edin.");
            }

            // 4) PostgresProvisioningService ile kamatek_app + kamatek_crm + migration hazırlığını otomatik çalıştır
            progress?.Report(new InstallProgress("Veritabanı", "KamatekCRM veritabanı ve izole uygulama rolü hazırlanıyor...", 85));
            var innerProgress = new Progress<string>(msg =>
                progress?.Report(new InstallProgress("Veritabanı", msg, 90)));

            var provResult = await _provisioningService.ProvisionAsync(
                new PostgresProvisioningRequest(
                    Host: detected.Host,
                    Port: detected.Port,
                    Superuser: "postgres",
                    SuperPassword: superPassword,
                    BinDirectory: detected.BinDirectory,
                    ServiceName: detected.ServiceName,
                    ServerVersion: detected.Version,
                    AllowLanAccess: allowLanAccess),
                innerProgress,
                cancellationToken).ConfigureAwait(false);

            if (provResult.IsFailure || provResult.Value is null)
            {
                return Result.Failure<AutoInstallResult>(
                    $"PostgreSQL kuruldu ancak veritabanı hazırlığı tamamlanamadı: {provResult.Error}");
            }

            progress?.Report(new InstallProgress("Tamamlandı", "PostgreSQL kurulumu ve veritabanı hazırlığı tamamlandı.", 100));

            return Result.Success(new AutoInstallResult(
                Provisioning: provResult.Value,
                OneTimeSuperuserPassword: superPassword,
                InstalledVersion: !string.IsNullOrWhiteSpace(provResult.Value.ServerVersion)
                    ? provResult.Value.ServerVersion!
                    : detected.Version,
                ServiceName: detected.ServiceName,
                Port: detected.Port,
                InstallerSource: installerSource));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Otomatik PostgreSQL kurulumu sırasında beklenmeyen hata oluştu.");
            return Result.Failure<AutoInstallResult>($"Otomatik kurulum hatası: {ex.Message}");
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tempInstallerPath))
            {
                try
                {
                    if (File.Exists(tempInstallerPath))
                        File.Delete(tempInstallerPath);
                }
                catch (Exception cleanupEx)
                {
                    Log.Debug(cleanupEx, "Geçici PostgreSQL kurulum dosyası silinemedi: {Path}", tempInstallerPath);
                }
            }
        }
    }

    private static string? FindLocalOfflineInstaller()
    {
        try
        {
            var assetsDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "SetupAssets");
            if (!Directory.Exists(assetsDir)) return null;

            return Directory.EnumerateFiles(assetsDir, "postgresql-*-windows-x64.exe", SearchOption.TopDirectoryOnly)
                .OrderByDescending(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "SetupAssets yerel PostgreSQL kurulum paketi taranamadı.");
            return null;
        }
    }

    private static string ResolveInstallerUrl()
    {
        var configured = AppSettings.Configuration["DatabaseSettings:PostgresInstallerUrl"];
        return !string.IsNullOrWhiteSpace(configured) && Uri.TryCreate(configured, UriKind.Absolute, out _)
            ? configured.Trim()
            : DefaultEdbInstallerUrl;
    }

    private static async Task<(bool Success, string? FilePath, string? ErrorMessage)> TryDownloadInstallerAsync(
        string url,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "KamatekCRM", "PgSetup");
        Directory.CreateDirectory(tempDir);
        var targetFile = Path.Combine(tempDir, $"postgresql-setup-{Guid.NewGuid():N}.exe");

        try
        {
            progress?.Report(new InstallProgress("İndirme", "PostgreSQL 17 (x64) kurulum paketi indiriliyor...", 5));

            using var httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
            httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("KamatekCRM-Setup/1.0");

            using var response = await httpClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return (false, null, $"HTTP {(int)response.StatusCode}");
            }

            var totalBytes = response.Content.Headers.ContentLength;
            await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var fileStream = new FileStream(targetFile, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long totalRead = 0;
            int lastReportedPercent = -1;

            while (true)
            {
                var bytesRead = await contentStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (bytesRead == 0) break;

                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                totalRead += bytesRead;

                if (totalBytes is > 0)
                {
                    var downloadPct = (int)Math.Clamp((double)totalRead / totalBytes.Value * 100.0, 0, 100);
                    if (downloadPct != lastReportedPercent && (downloadPct % 2 == 0 || downloadPct == 100))
                    {
                        lastReportedPercent = downloadPct;
                        var overallPct = 5 + (downloadPct * 0.40); // %5 -> %45 aralığı
                        var mbRead = totalRead / (1024.0 * 1024.0);
                        var mbTotal = totalBytes.Value / (1024.0 * 1024.0);
                        progress?.Report(new InstallProgress(
                            "İndirme",
                            $"PostgreSQL indiriliyor... ({mbRead:F1} / {mbTotal:F1} MB)",
                            overallPct));
                    }
                }
            }

            await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            return (true, targetFile, null);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(targetFile);
            throw;
        }
        catch (Exception ex)
        {
            TryDeleteFile(targetFile);
            Log.Warning(ex, "Resmi PostgreSQL kurulum paketi indirilemedi.");
            return (false, null, ex.Message);
        }
    }

    private static async Task<Result> RunElevatedEdbInstallerAsync(
        string installerPath,
        string superPassword,
        int port,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new InstallProgress(
            "Kurulum",
            "PostgreSQL sessiz kurulumu başlatılıyor (Windows yönetici onayı gerekebilir)...",
            48));

        // KRİTİK: Türkçe locale yerine --locale "C" kullanılır (initdb collation hatasını önler)
        var arguments =
            $"--mode unattended --unattendedmodeui minimalWithDialogs " +
            $"--superpassword \"{superPassword}\" --serverport {port} --locale \"C\" --install_runtimes 1";

        var startInfo = new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = arguments,
            UseShellExecute = true,
            Verb = "runas"
        };

        try
        {
            using var proc = Process.Start(startInfo);
            if (proc is null)
                return Result.Failure("PostgreSQL kurulum süreci başlatılamadı.");

            progress?.Report(new InstallProgress("Kurulum", "PostgreSQL sessiz olarak kuruluyor, lütfen bekleyin...", 55));
            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                Log.Warning("PostgreSQL kurulum programı hata koduyla çıktı: {ExitCode}", proc.ExitCode);
                return Result.Failure($"PostgreSQL kurulumu başarısız oldu (çıkış kodu: {proc.ExitCode}).");
            }

            return Result.Success();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return Result.Failure("Kurulum için Windows yönetici (UAC) onayı iptal edildi.");
        }
    }

    private static async Task<Result> RunElevatedWingetInstallAsync(
        string superPassword,
        int port,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        progress?.Report(new InstallProgress(
            "Kurulum",
            "PostgreSQL 17 winget ile sessiz olarak kuruluyor (yönetici onayı gerekebilir)...",
            45));

        var overrideArgs =
            $"--mode unattended --unattendedmodeui minimalWithDialogs " +
            $"--superpassword \\\"{superPassword}\\\" --serverport {port} --locale \\\"C\\\" --install_runtimes 1";

        var wingetArgs =
            $"install --id PostgreSQL.PostgreSQL.17 --exact --silent " +
            $"--accept-package-agreements --accept-source-agreements --override \"{overrideArgs}\"";

        var startInfo = new ProcessStartInfo
        {
            FileName = "winget.exe",
            Arguments = wingetArgs,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };

        try
        {
            using var proc = Process.Start(startInfo);
            if (proc is null)
                return Result.Failure("winget kurulum süreci başlatılamadı.");

            await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (proc.ExitCode != 0)
            {
                Log.Warning("winget PostgreSQL kurulumu hata koduyla çıktı: {ExitCode}", proc.ExitCode);
                return Result.Failure($"winget ile PostgreSQL kurulumu başarısız oldu (çıkış kodu: {proc.ExitCode}).");
            }

            return Result.Success();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return Result.Failure("winget kurulumu için Windows yönetici (UAC) onayı iptal edildi.");
        }
    }

    private static async Task<bool> IsWingetAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "winget.exe",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(startInfo);
            if (proc is null) return false;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<DetectedPostgresInstance?> WaitForInstalledServiceReadyAsync(
        int expectedPort,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + ServiceReadyTimeout;
        bool triedManualStart = false;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var instance = await _detector.DetectPrimaryAsync(cancellationToken).ConfigureAwait(false);
            if (instance is not null)
            {
                var effectivePort = instance.Port > 0 ? instance.Port : expectedPort;

                if (instance.IsRunning &&
                    await _detector.IsTcpPortOpenAsync(instance.Host, effectivePort, 1200, cancellationToken).ConfigureAwait(false))
                {
                    return instance;
                }

                if (!instance.IsRunning && !triedManualStart && !string.IsNullOrWhiteSpace(instance.ServiceName))
                {
                    triedManualStart = true;
                    progress?.Report(new InstallProgress("Servis", $"PostgreSQL servisi başlatılıyor ({instance.ServiceName})...", 78));
                    await _detector.EnsureServiceRunningAsync(instance.ServiceName, effectivePort, instance.Host, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private static string GenerateCliSafePassword(int length)
    {
        var chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            chars[i] = SafeCliPasswordAlphabet[RandomNumberGenerator.GetInt32(SafeCliPasswordAlphabet.Length)];
        }
        return new string(chars);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Geçici dosya temizlenemedi: {Path}", path);
        }
    }
}
