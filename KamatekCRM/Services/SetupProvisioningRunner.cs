using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Services;
using KamatekCrm.Settings;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KamatekCrm.Services;

/// <summary>
/// Inno Setup kurulum/doğrulama/kaldırma aşamalarında WPF penceresi açmadan çalışan
/// kurşun geçirmez headless CLI provizyon motoru.
/// </summary>
public static class SetupProvisioningRunner
{
    public const int ExitOk = 0;
    public const int ExitMissingRuntime = 10;
    public const int ExitPortBusy = 20;
    public const int ExitInitDbFailed = 30;
    public const int ExitStartTimeout = 40;
    public const int ExitMigrationFailed = 50;
    public const int ExitVerificationFailed = 60;

    public const string DefaultServiceName = "KamatekCrmPostgres";
    public const string DefaultDatabaseName = "kamatek_crm";

    public static bool IsSetupCliMode(string[]? args)
    {
        if (args is null || args.Length == 0) return false;
        return args.Any(a =>
            string.Equals(a, "--setup-provision", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--setup-verify", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--setup-uninstall-service", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        var opts = ParseArgs(args);
        var logPath = opts.TryGetValue("log", out var customLog) && !string.IsNullOrWhiteSpace(customLog)
            ? customLog
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "KamatekCRM", "Logs", "setup-provision.log");

        var logger = new SetupFileLogger(logPath);
        logger.Info($"KamatekCRM Setup CLI başladı. Argüman sayısı: {args.Length}");

        try
        {
            if (args.Any(a => string.Equals(a, "--setup-verify", StringComparison.OrdinalIgnoreCase)))
                return await RunVerifyAsync(logger, ct);

            if (args.Any(a => string.Equals(a, "--setup-uninstall-service", StringComparison.OrdinalIgnoreCase)))
                return await RunUninstallServiceAsync(logger, ct);

            var mode = opts.TryGetValue("mode", out var m) && !string.IsNullOrWhiteSpace(m)
                ? m.Trim().ToLowerInvariant()
                : "standalone";

            return mode == "client"
                ? await RunClientProvisionAsync(opts, logger, ct)
                : await RunStandaloneProvisionAsync(opts, logger, ct);
        }
        catch (Exception ex)
        {
            logger.Error($"Beklenmeyen kurulum hatası: {ex.GetBaseException().Message}");
            return ExitVerificationFailed;
        }
    }

    private static async Task<int> RunStandaloneProvisionAsync(
        Dictionary<string, string> opts,
        SetupFileLogger logger,
        CancellationToken ct)
    {
        var dataDir = opts.TryGetValue("datadir", out var d) && !string.IsNullOrWhiteSpace(d)
            ? d.Trim().Trim('"')
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KamatekCRM", "pgdata");

        var dbPass = opts.TryGetValue("dbpass", out var dp) && !string.IsNullOrWhiteSpace(dp)
            ? dp
            : "KamatekCrm!2026";
        var adminUser = opts.TryGetValue("adminuser", out var au) && !string.IsNullOrWhiteSpace(au)
            ? au.Trim()
            : "admin";
        var adminPass = opts.TryGetValue("adminpass", out var ap) && !string.IsNullOrWhiteSpace(ap)
            ? ap
            : string.Empty;
        var keepExisting = ParseBool(opts, "keep-existing", defaultValue: true);
        var registerService = ParseBool(opts, "register-service", defaultValue: true);
        var allowLan = ParseBool(opts, "allow-lan", defaultValue: false);
        var useInstalledPostgres = ParseBool(opts, "use-installed-postgres", defaultValue: false);
        var explicitBinDir = opts.TryGetValue("pgbindir", out var pb) && !string.IsNullOrWhiteSpace(pb)
            ? pb.Trim().Trim('"')
            : null;
        var requestedPortRaw = opts.TryGetValue("port", out var pRaw) ? pRaw.Trim() : "auto";

        // 1. PostgreSQL bin dizinini çöz (resmi kurulu PostgreSQL 17 veya gömülü PostgresRuntime)
        var binDir = ResolvePostgresBinDirectory(explicitBinDir);
        if (!useInstalledPostgres && binDir is null)
        {
            logger.Error("Gömülü PostgresRuntime (initdb.exe / pg_ctl.exe / postgres.exe) bulunamadı.");
            return ExitMissingRuntime;
        }
        if (binDir is not null)
            logger.Info($"PostgreSQL bin dizini: {binDir}");

        // 2. Port çözümle (5439..5459)
        var pgVersionPath = Path.Combine(dataDir, "PG_VERSION");
        var hasExistingCluster = File.Exists(pgVersionPath);

        int port;
        if (int.TryParse(requestedPortRaw, out var explicitPort) && explicitPort is >= 1024 and <= 65535)
        {
            port = explicitPort;
            logger.Info($"İstenen port kullanılacak: {port}");
        }
        else if (hasExistingCluster && keepExisting && TryReadExistingPort(dataDir, out var existingPort))
        {
            port = existingPort;
            logger.Info($"Mevcut PGDATA korundu; yapılandırılmış port: {port}");
        }
        else if (string.Equals(requestedPortRaw, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var freePort = FindFirstAvailablePort(5439, 5459);
            if (!freePort.HasValue)
            {
                logger.Error("5439-5459 aralığındaki tüm portlar kullanımda.");
                return ExitPortBusy;
            }
            port = freePort.Value;
            logger.Info($"Otomatik boş port seçildi: {port}");
        }
        else
        {
            logger.Error($"Geçersiz port değeri: '{requestedPortRaw}'.");
            return ExitPortBusy;
        }

        var useManagedPgCtl = false;
        if (useInstalledPostgres)
        {
            logger.Info($"Resmi kurulu PostgreSQL servisi ({DefaultServiceName}) modu aktif (port={port}).");
            if (allowLan && Directory.Exists(dataDir))
            {
                ConfigurePostgresFiles(dataDir, port, allowLan: true, logger);
                await RunProcessAsync("sc.exe", $"stop {DefaultServiceName}", TimeSpan.FromSeconds(15), ct);
                await RunProcessAsync("sc.exe", $"start {DefaultServiceName}", TimeSpan.FromSeconds(20), ct);
            }
            else
            {
                await RunProcessAsync("sc.exe", $"start {DefaultServiceName}", TimeSpan.FromSeconds(15), ct);
            }

            var pgIsReadyExe = binDir is not null ? Path.Combine(binDir, "pg_isready.exe") : string.Empty;
            var ready = await WaitForPostgresReadyAsync(pgIsReadyExe, "127.0.0.1", port, TimeSpan.FromSeconds(30), ct);
            if (!ready)
            {
                logger.Error($"Kurulu PostgreSQL servisi 30 saniye içinde port {port} üzerinde yanıt vermedi.");
                return ExitStartTimeout;
            }
            logger.Info($"Kurulu PostgreSQL port {port} üzerinde hazır.");
        }
        else
        {
            // 3. DataDir hazırlığı & initdb (gömülü PostgresRuntime fallback modu)
            Directory.CreateDirectory(dataDir);
            if (hasExistingCluster && keepExisting)
            {
                logger.Info($"Mevcut PostgreSQL veri kümesi korunuyor: {dataDir}");
            }
            else
            {
                var pwFile = Path.Combine(Path.GetTempPath(), $"kamatek_pgpw_{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllTextAsync(pwFile, dbPass, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);
                    var initDbExe = Path.Combine(binDir!, "initdb.exe");
                    var initArgs = $"-D \"{dataDir}\" -U postgres --encoding=UTF8 --locale=C --auth=scram-sha-256 --pwfile=\"{pwFile}\"";
                    logger.Info("initdb.exe çalıştırılıyor (--encoding=UTF8 --locale=C --auth=scram-sha-256)...");
                    var (initExit, initOut, initErr) = await RunProcessAsync(initDbExe, initArgs, TimeSpan.FromSeconds(60), ct);
                    if (initExit != 0)
                    {
                        logger.Error($"initdb başarısız (exit={initExit}): {SanitizeLog(initErr + " " + initOut)}");
                        return ExitInitDbFailed;
                    }
                    logger.Info("initdb başarıyla tamamlandı.");
                }
                finally
                {
                    try
                    {
                        if (File.Exists(pwFile)) File.Delete(pwFile);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(ex.Message);
                    }
                }
            }

            // 4. postgresql.conf & pg_hba.conf sertleştirme
            ConfigurePostgresFiles(dataDir, port, allowLan, logger);

            // 5. Stale postmaster.pid temizliği + servis / pg_ctl başlatma
            CleanStalePostmasterPid(dataDir, logger);

            var pgCtlExe = Path.Combine(binDir!, "pg_ctl.exe");
            var pgIsReadyExe = Path.Combine(binDir!, "pg_isready.exe");
            var pgLogFile = Path.Combine(Path.GetDirectoryName(dataDir) ?? dataDir, "Logs", "postgres.log");
            Directory.CreateDirectory(Path.GetDirectoryName(pgLogFile)!);

            var started = await IsPostgresReadyAsync(pgIsReadyExe, "127.0.0.1", port, ct);

            if (!started && registerService)
            {
                logger.Info($"Windows servisi ({DefaultServiceName}) kaydedilip başlatılıyor...");
                await RunProcessAsync("sc.exe", $"stop {DefaultServiceName}", TimeSpan.FromSeconds(10), ct);
                await RunProcessAsync(pgCtlExe, $"unregister -N {DefaultServiceName}", TimeSpan.FromSeconds(10), ct);

                var (regExit, regOut, regErr) = await RunProcessAsync(
                    pgCtlExe,
                    $"register -N {DefaultServiceName} -D \"{dataDir}\" -S auto",
                    TimeSpan.FromSeconds(15),
                    ct);

                if (regExit == 0)
                {
                    var (startExit, startOut, startErr) = await RunProcessAsync(
                        "sc.exe", $"start {DefaultServiceName}", TimeSpan.FromSeconds(20), ct);
                    if (startExit == 0 || startOut.Contains("RUNNING", StringComparison.OrdinalIgnoreCase))
                    {
                        started = await WaitForPostgresReadyAsync(pgIsReadyExe, "127.0.0.1", port, TimeSpan.FromSeconds(45), ct);
                    }
                    else
                    {
                        logger.Info($"Servis başlatma yanıtı (exit={startExit}): {SanitizeLog(startErr + " " + startOut)} — pg_ctl yedeğine geçiliyor.");
                    }
                }
                else
                {
                    logger.Info($"Servis kaydı engellendi/başarısız (exit={regExit}): {SanitizeLog(regErr + " " + regOut)} — yönetilen pg_ctl moduna geçiliyor.");
                }
            }

            if (!started)
            {
                useManagedPgCtl = true;
                logger.Info("PostgreSQL yönetilen pg_ctl start ile başlatılıyor...");
                var (ctlExit, ctlOut, ctlErr) = await RunProcessAsync(
                    pgCtlExe,
                    $"start -D \"{dataDir}\" -l \"{pgLogFile}\" -w -t 45",
                    TimeSpan.FromSeconds(50),
                    ct);
                if (ctlExit != 0)
                {
                    logger.Error($"pg_ctl start başarısız (exit={ctlExit}): {SanitizeLog(ctlErr + " " + ctlOut)}");
                }
                started = await WaitForPostgresReadyAsync(pgIsReadyExe, "127.0.0.1", port, TimeSpan.FromSeconds(45), ct);
            }

            if (!started)
            {
                logger.Error($"PostgreSQL 45 saniye içinde port {port} üzerinde hazır hale gelmedi.");
                return ExitStartTimeout;
            }
            logger.Info($"PostgreSQL port {port} üzerinde hazır.");
        }

        // 6. Veritabanı oluştur & Makine-geneli runtime_settings.json kaydet
        var adminConnString = BuildConnectionString("127.0.0.1", port, "postgres", "postgres", dbPass);
        var appConnString = BuildConnectionString("127.0.0.1", port, DefaultDatabaseName, "postgres", dbPass);

        try
        {
            await using var conn = new NpgsqlConnection(adminConnString);
            await conn.OpenAsync(ct);
            await using var checkCmd = new NpgsqlCommand($"SELECT 1 FROM pg_database WHERE datname = '{DefaultDatabaseName}';", conn);
            var exists = await checkCmd.ExecuteScalarAsync(ct);
            if (exists is null)
            {
                await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{DefaultDatabaseName}\" ENCODING 'UTF8';", conn);
                await createCmd.ExecuteNonQueryAsync(ct);
                logger.Info($"'{DefaultDatabaseName}' veritabanı oluşturuldu.");
            }
            else
            {
                logger.Info($"'{DefaultDatabaseName}' veritabanı zaten mevcut.");
            }
        }
        catch (Exception ex)
        {
            logger.Error($"Veritabanı oluşturma/bağlantı hatası: {SanitizeLog(ex.GetBaseException().Message)}");
            return ExitMigrationFailed;
        }

        AppSettings.SaveMachineRuntimeSettings(
            AppSettings.DatabaseRuntimeMode.SystemPostgres,
            appConnString,
            port,
            allowLan,
            binDirectory: binDir,
            serviceName: useManagedPgCtl ? null : DefaultServiceName,
            dataDirectory: dataDir,
            useManagedPgCtl: useManagedPgCtl);
        logger.Info($"Makine-geneli ayarlar kaydedildi: {AppSettings.MachineRuntimeSettingsFilePath}");

        // 7. Şema Migration + İlk Yönetici Seed
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(appConnString)
                .Options;
            var factory = new SimpleDbContextFactory(options);
            var initializer = new DatabaseInitializationService(factory);
            var hasCustomAdmin = !string.IsNullOrWhiteSpace(adminPass);
            await initializer.InitializeAsync(ct, seedDefaultAdminIfEmpty: !hasCustomAdmin);

            if (hasCustomAdmin)
            {
                await using var db = await factory.CreateDbContextAsync(ct);
                if (!await db.Users.AnyAsync(ct))
                {
                    db.Users.Add(new User
                    {
                        Username = adminUser,
                        PasswordHash = BCrypt.Net.BCrypt.HashPassword(adminPass),
                        Role = "Admin",
                        Ad = "Sistem",
                        Soyad = "Yöneticisi",
                        IsActive = true,
                        MustChangePassword = false,
                        CanViewFinance = true,
                        CanViewAnalytics = true,
                        CanDeleteRecords = true,
                        CanApprovePurchase = true,
                        CanAccessSettings = true
                    });
                    await db.SaveChangesAsync(ct);
                    logger.Info($"İlk yönetici hesabı oluşturuldu: '{adminUser}'.");
                }
            }
            logger.Info("Veritabanı şeması ve başlangıç verileri doğrulandı.");
        }
        catch (Exception ex)
        {
            logger.Error($"Migration/Seed hatası: {SanitizeLog(ex.GetBaseException().Message)}");
            return ExitMigrationFailed;
        }

        // 8. Son canlı doğrulama
        return await VerifyConnectionAsync(appConnString, logger, ct);
    }

    private static async Task<int> RunClientProvisionAsync(
        Dictionary<string, string> opts,
        SetupFileLogger logger,
        CancellationToken ct)
    {
        var serverHost = opts.TryGetValue("serverhost", out var h) && !string.IsNullOrWhiteSpace(h)
            ? h.Trim()
            : "127.0.0.1";
        var port = opts.TryGetValue("port", out var p) && int.TryParse(p, out var parsed) && parsed > 0
            ? parsed
            : 5439;
        var dbPass = opts.TryGetValue("dbpass", out var dp) ? dp : string.Empty;

        var connString = BuildConnectionString(serverHost, port, DefaultDatabaseName, "postgres", dbPass, timeoutSeconds: 8);
        var verifyCode = await VerifyConnectionAsync(connString, logger, ct);
        if (verifyCode != ExitOk)
            return verifyCode;

        AppSettings.SaveMachineRuntimeSettings(
            AppSettings.DatabaseRuntimeMode.Client,
            connString,
            port,
            allowLanAccess: false);
        logger.Info($"İstemci modu ayarları kaydedildi ({serverHost}:{port}).");
        return ExitOk;
    }

    private static async Task<int> RunVerifyAsync(SetupFileLogger logger, CancellationToken ct)
    {
        var connString = AppSettings.ActiveConnectionString;
        if (string.IsNullOrWhiteSpace(connString))
        {
            logger.Error("Doğrulama başarısız: Aktif bağlantı dizesi bulunamadı.");
            return ExitVerificationFailed;
        }
        return await VerifyConnectionAsync(connString, logger, ct);
    }

    private static async Task<int> VerifyConnectionAsync(string connString, SetupFileLogger logger, CancellationToken ct)
    {
        try
        {
            await using var conn = new NpgsqlConnection(connString);
            await conn.OpenAsync(ct);
            await using var ping = new NpgsqlCommand("SELECT 1;", conn);
            var one = await ping.ExecuteScalarAsync(ct);
            await using var usersCmd = new NpgsqlCommand("SELECT COUNT(*) FROM \"Users\";", conn);
            var userCount = Convert.ToInt32(await usersCmd.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            logger.Info($"Doğrulama başarılı: SELECT 1={one}, Kullanıcı sayısı={userCount}.");
            return ExitOk;
        }
        catch (Exception ex)
        {
            logger.Error($"Veritabanı doğrulaması başarısız: {SanitizeLog(ex.GetBaseException().Message)}");
            return ExitVerificationFailed;
        }
    }

    private static async Task<int> RunUninstallServiceAsync(SetupFileLogger logger, CancellationToken ct)
    {
        logger.Info($"'{DefaultServiceName}' servisi durduruluyor ve kaldırılıyor (pgdata korunur)...");
        await RunProcessAsync("sc.exe", $"stop {DefaultServiceName}", TimeSpan.FromSeconds(15), ct);
        var binDir = ResolvePostgresBinDirectory();
        if (binDir is not null)
        {
            var pgCtl = Path.Combine(binDir, "pg_ctl.exe");
            if (File.Exists(pgCtl))
                await RunProcessAsync(pgCtl, $"unregister -N {DefaultServiceName}", TimeSpan.FromSeconds(10), ct);
        }
        await RunProcessAsync("sc.exe", $"delete {DefaultServiceName}", TimeSpan.FromSeconds(10), ct);
        logger.Info("Servis kaldırma adımı tamamlandı.");
        return ExitOk;
    }

    private static string? ResolvePostgresBinDirectory(string? explicitBinDir = null)
    {
        var baseDir = AppContext.BaseDirectory;
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitBinDir))
            candidates.Add(explicitBinDir);
        candidates.Add(Path.Combine(baseDir, "PostgreSQL", "bin"));
        candidates.Add(Path.Combine(programFiles, "KamatekCRM", "PostgreSQL", "bin"));
        candidates.Add(Path.Combine(baseDir, "PostgresRuntime", "bin"));
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "PostgresRuntime", "bin")));
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "PostgresRuntime", "bin")));
        candidates.Add(Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "PostgresRuntime", "bin")));

        foreach (var dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "pg_ctl.exe"))
                && File.Exists(Path.Combine(dir, "postgres.exe")))
                return dir;
        }

        foreach (var regBin in SystemPostgresDetector.EnumerateRegistryBinDirectories())
        {
            if (File.Exists(Path.Combine(regBin, "pg_ctl.exe")))
                return regBin;
        }

        return null;
    }

    private static int? FindFirstAvailablePort(int startPort, int endPort)
    {
        for (var port = startPort; port <= endPort; port++)
        {
            try
            {
                var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                listener.Stop();
                return port;
            }
            catch (SocketException)
            {
                // Port kullanımda, sonrakini dene
            }
        }
        return null;
    }

    private static bool TryReadExistingPort(string dataDir, out int port)
    {
        port = 5439;
        var confPath = Path.Combine(dataDir, "postgresql.conf");
        if (!File.Exists(confPath)) return false;
        foreach (var line in File.ReadLines(confPath))
        {
            var trimmed = line.Trim();
            if (!trimmed.StartsWith("port", StringComparison.OrdinalIgnoreCase) || trimmed.StartsWith('#'))
                continue;
            var eq = trimmed.IndexOf('=');
            if (eq <= 0) continue;
            var valPart = trimmed[(eq + 1)..].Split('#')[0].Trim().Trim('\'');
            if (int.TryParse(valPart, out var parsed) && parsed is >= 1024 and <= 65535)
            {
                port = parsed;
                return true;
            }
        }
        return false;
    }

    private static void ConfigurePostgresFiles(string dataDir, int port, bool allowLan, SetupFileLogger logger)
    {
        var confPath = Path.Combine(dataDir, "postgresql.conf");
        if (File.Exists(confPath))
        {
            var lines = File.ReadAllLines(confPath)
                .Where(l => !l.TrimStart().StartsWith("# KamatekCRM Managed", StringComparison.OrdinalIgnoreCase))
                .ToList();
            lines.Add(string.Empty);
            lines.Add("# KamatekCRM Managed Settings");
            lines.Add($"port = {port}");
            lines.Add($"listen_addresses = '{(allowLan ? "*" : "localhost")}'");
            lines.Add("max_connections = 100");
            lines.Add("shared_buffers = 128MB");
            lines.Add("logging_collector = on");
            File.WriteAllLines(confPath, lines, new UTF8Encoding(false));
        }

        var hbaPath = Path.Combine(dataDir, "pg_hba.conf");
        if (File.Exists(hbaPath))
        {
            var sb = new StringBuilder();
            sb.AppendLine("# KamatekCRM Managed pg_hba.conf");
            sb.AppendLine("host    all             all             127.0.0.1/32            scram-sha-256");
            sb.AppendLine("host    all             all             ::1/128                 scram-sha-256");
            if (allowLan)
            {
                sb.AppendLine("host    all             all             10.0.0.0/8              scram-sha-256");
                sb.AppendLine("host    all             all             172.16.0.0/12           scram-sha-256");
                sb.AppendLine("host    all             all             192.168.0.0/16          scram-sha-256");
            }
            File.WriteAllText(hbaPath, sb.ToString(), new UTF8Encoding(false));
        }
        logger.Info($"postgresql.conf ve pg_hba.conf yapılandırıldı (port={port}, LAN={allowLan}).");
    }

    private static void CleanStalePostmasterPid(string dataDir, SetupFileLogger logger)
    {
        var pidPath = Path.Combine(dataDir, "postmaster.pid");
        if (!File.Exists(pidPath)) return;
        try
        {
            var firstLine = File.ReadLines(pidPath).FirstOrDefault()?.Trim();
            if (int.TryParse(firstLine, out var pid))
            {
                try
                {
                    var proc = Process.GetProcessById(pid);
                    if (!proc.HasExited && proc.ProcessName.Contains("postgres", StringComparison.OrdinalIgnoreCase))
                        return;
                }
                catch (ArgumentException)
                {
                    // Process artık yok -> stale pid
                }
            }
            File.Delete(pidPath);
            logger.Info("Bayat postmaster.pid temizlendi.");
        }
        catch (Exception ex)
        {
            logger.Info($"postmaster.pid kontrolü atlandı: {ex.Message}");
        }
    }

    private static async Task<bool> WaitForPostgresReadyAsync(
        string pgIsReadyExe, string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
        {
            if (await IsPostgresReadyAsync(pgIsReadyExe, host, port, ct))
                return true;
            await Task.Delay(750, ct);
        }
        return false;
    }

    private static async Task<bool> IsPostgresReadyAsync(string pgIsReadyExe, string host, int port, CancellationToken ct)
    {
        if (File.Exists(pgIsReadyExe))
        {
            var (exitCode, _, _) = await RunProcessAsync(pgIsReadyExe, $"-h {host} -p {port} -t 2", TimeSpan.FromSeconds(5), ct);
            return exitCode == 0;
        }
        try
        {
            using var client = new TcpClient();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            await client.ConnectAsync(host, port, cts.Token);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        string fileName, string arguments, TimeSpan timeout, CancellationToken ct)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };

        process.Start();
        var stdOutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stdErrTask = process.StandardError.ReadToEndAsync(ct);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex.Message);
            }
            return (-1, string.Empty, "İşlem zaman aşımına uğradı.");
        }

        return (process.ExitCode, await stdOutTask, await stdErrTask);
    }

    private static string BuildConnectionString(
        string host, int port, string database, string username, string password, int timeoutSeconds = 10)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = port,
            Database = database,
            Username = username,
            Password = password,
            Timeout = timeoutSeconds,
            CommandTimeout = 30
        };
        return builder.ConnectionString;
    }

    private static Dictionary<string, string> ParseArgs(string[] args)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            if (!token.StartsWith("--", StringComparison.Ordinal)) continue;
            var body = token[2..];
            var eq = body.IndexOf('=');
            if (eq > 0)
            {
                dict[body[..eq]] = body[(eq + 1)..].Trim('"');
            }
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                dict[body] = args[++i].Trim('"');
            }
            else
            {
                dict[body] = "true";
            }
        }
        return dict;
    }

    private static bool ParseBool(Dictionary<string, string> opts, string key, bool defaultValue) =>
        opts.TryGetValue(key, out var raw) && bool.TryParse(raw, out var parsed) ? parsed : defaultValue;

    private static string SanitizeLog(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return System.Text.RegularExpressions.Regex.Replace(
            text,
            @"(Password|dbpass|adminpass)\s*=\s*[^;\s""']+",
            "$1=***",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private sealed class SimpleDbContextFactory(DbContextOptions<AppDbContext> options) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => new(options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateDbContext());
    }

    private sealed class SetupFileLogger
    {
        private readonly string _path;
        private readonly object _sync = new();

        public SetupFileLogger(string path)
        {
            _path = path;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
        }

        public void Info(string message) => Write("INFO", message);
        public void Error(string message) => Write("ERROR", message);

        private void Write(string level, string message)
        {
            var line = $"[{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z] [{level}] {message}{Environment.NewLine}";
            lock (_sync)
            {
                try
                {
                    using var fs = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    var bytes = Encoding.UTF8.GetBytes(line);
                    fs.Write(bytes, 0, bytes.Length);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex.Message);
                }
            }
        }
    }
}
