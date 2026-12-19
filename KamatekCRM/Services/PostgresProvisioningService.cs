using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Infrastructure.Services;
using KamatekCrm.Settings;
using KamatekCrm.Shared.Services;
using Npgsql;
using Serilog;

namespace KamatekCrm.Services;

public sealed record PostgresProvisioningRequest(
    string Host,
    int Port,
    string Superuser,
    string SuperPassword,
    string? BinDirectory = null,
    string? ServiceName = null,
    string? ServerVersion = null,
    bool AllowLanAccess = false);

public sealed record ProvisioningSummary(
    string Host,
    int Port,
    string DatabaseName,
    string AppUsername,
    string? BinDirectory,
    string? ServiceName,
    string? ServerVersion,
    bool ExtensionPgTrgmEnabled,
    bool HasAnyUsers,
    int UserCount);

public interface IPostgresProvisioningService
{
    Task<Result<bool>> TestSuperuserConnectionAsync(
        string host,
        int port,
        string superuser,
        string superPassword,
        CancellationToken cancellationToken = default);

    Task<Result<ProvisioningSummary>> ProvisionAsync(
        PostgresProvisioningRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Bağımsız sistem PostgreSQL örneğinde izole uygulama rolü (kamatek_app) ve veritabanını (kamatek_crm)
/// idempotent olarak oluşturur, pg_trgm eklentisini etkinleştirir, yalnızca kamatek_app bağlantı bilgisini
/// DPAPI ile şifreleyerek kaydeder ve EF Core migration'larını çalıştırır.
/// Superuser (postgres) parolası ASLA diske veya loglara yazılmaz.
/// </summary>
public sealed class PostgresProvisioningService : IPostgresProvisioningService
{
    public const string DefaultAppRoleName = "kamatek_app";
    public const string DefaultDatabaseName = "kamatek_crm";
    private const int AppPasswordLength = 24;

    // SQL tek tırnak / Npgsql bağlantı dizesi kaçış riski olmayan güçlü karakter havuzu
    private const string PasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%*-_";

    private readonly ISystemPostgresDetector _detector;
    private readonly IDatabaseConnectionProvider _connectionProvider;
    private readonly IDatabaseInitializationService _databaseInitializationService;

    public PostgresProvisioningService(
        ISystemPostgresDetector detector,
        IDatabaseConnectionProvider connectionProvider,
        IDatabaseInitializationService databaseInitializationService)
    {
        _detector = detector;
        _connectionProvider = connectionProvider;
        _databaseInitializationService = databaseInitializationService;
    }

    public async Task<Result<bool>> TestSuperuserConnectionAsync(
        string host,
        int port,
        string superuser,
        string superPassword,
        CancellationToken cancellationToken = default)
    {
        var normalizedHost = string.IsNullOrWhiteSpace(host) ? "127.0.0.1" : host.Trim();
        var normalizedPort = port is > 0 and <= 65535 ? port : 5432;
        var normalizedUser = string.IsNullOrWhiteSpace(superuser) ? "postgres" : superuser.Trim();

        if (string.IsNullOrEmpty(superPassword))
            return Result.Failure<bool>("PostgreSQL yönetici (postgres) şifresi boş olamaz.");

        var superConnString = BuildConnectionString(normalizedHost, normalizedPort, "postgres", normalizedUser, superPassword);
        try
        {
            await using var conn = new NpgsqlConnection(superConnString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand("SELECT 1;", conn);
            await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success(true);
        }
        catch (PostgresException pgEx) when (pgEx.SqlState == "28P01")
        {
            return Result.Failure<bool>("PostgreSQL yönetici şifresi hatalı (kimlik doğrulama başarısız).");
        }
        catch (PostgresException pgEx)
        {
            Log.Warning("PostgreSQL superuser bağlantı testi SQL hatası döndürdü: {SqlState}", pgEx.SqlState);
            return Result.Failure<bool>($"PostgreSQL bağlantı hatası ({pgEx.SqlState}): {pgEx.MessageText}");
        }
        catch (Exception ex)
        {
            Log.Warning("PostgreSQL superuser bağlantı testi başarısız ({Host}:{Port}): {Type}", normalizedHost, normalizedPort, ex.GetType().Name);
            return Result.Failure<bool>($"PostgreSQL sunucusuna bağlanılamadı ({normalizedHost}:{normalizedPort}): {ex.Message}");
        }
    }

    public async Task<Result<ProvisioningSummary>> ProvisionAsync(
        PostgresProvisioningRequest request,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            return Result.Failure<ProvisioningSummary>("Kurulum isteği geçersiz.");

        var host = string.IsNullOrWhiteSpace(request.Host) ? "127.0.0.1" : request.Host.Trim();
        var port = request.Port is > 0 and <= 65535 ? request.Port : 5432;
        var superuser = string.IsNullOrWhiteSpace(request.Superuser) ? "postgres" : request.Superuser.Trim();

        if (string.IsNullOrEmpty(request.SuperPassword))
            return Result.Failure<ProvisioningSummary>("PostgreSQL yönetici (postgres) şifresi gereklidir.");

        // @anchor: system-postgres-provisioning
        try
        {
            progress?.Report($"PostgreSQL sunucusuna bağlanılıyor ({host}:{port})...");

            var superConnString = BuildConnectionString(host, port, "postgres", superuser, request.SuperPassword);
            string serverVersion = request.ServerVersion ?? string.Empty;

            // 1) Database=postgres bağlantısını doğrula ve sürüm bilgisini al
            await using (var adminConn = new NpgsqlConnection(superConnString))
            {
                await adminConn.OpenAsync(cancellationToken).ConfigureAwait(false);

                await using (var versionCmd = new NpgsqlCommand("SELECT current_setting('server_version');", adminConn))
                {
                    var v = await versionCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
                    if (!string.IsNullOrWhiteSpace(v))
                        serverVersion = v.Trim();
                }

                // 2) İzole uygulama rolü için 24 karakterli kriptografik rastgele parola üret
                var appPassword = GenerateStrongPassword(AppPasswordLength);

                // 3) kamatek_app rolünü idempotent olarak oluştur / güncelle
                progress?.Report($"Uygulama rolü hazırlanıyor ({DefaultAppRoleName})...");
                var roleExists = await ScalarExistsAsync(
                    adminConn,
                    "SELECT 1 FROM pg_roles WHERE rolname = @name;",
                    DefaultAppRoleName,
                    cancellationToken).ConfigureAwait(false);

                var escapedAppPassword = EscapeSqlLiteral(appPassword);
                var roleSql = roleExists
                    ? $"ALTER ROLE \"{DefaultAppRoleName}\" WITH LOGIN PASSWORD '{escapedAppPassword}';"
                    : $"CREATE ROLE \"{DefaultAppRoleName}\" WITH LOGIN PASSWORD '{escapedAppPassword}';";

                await ExecuteNonQueryAsync(adminConn, roleSql, cancellationToken).ConfigureAwait(false);

                // 4) kamatek_crm veritabanını idempotent olarak oluştur / sahipliğini ata
                progress?.Report($"Veritabanı hazırlanıyor ({DefaultDatabaseName})...");
                var dbExists = await ScalarExistsAsync(
                    adminConn,
                    "SELECT 1 FROM pg_database WHERE datname = @name;",
                    DefaultDatabaseName,
                    cancellationToken).ConfigureAwait(false);

                if (!dbExists)
                {
                    await ExecuteNonQueryAsync(
                        adminConn,
                        $"CREATE DATABASE \"{DefaultDatabaseName}\" WITH OWNER = \"{DefaultAppRoleName}\" ENCODING = 'UTF8';",
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await ExecuteNonQueryAsync(
                        adminConn,
                        $"ALTER DATABASE \"{DefaultDatabaseName}\" OWNER TO \"{DefaultAppRoleName}\";",
                        cancellationToken).ConfigureAwait(false);
                }

                await ExecuteNonQueryAsync(
                    adminConn,
                    $"GRANT ALL PRIVILEGES ON DATABASE \"{DefaultDatabaseName}\" TO \"{DefaultAppRoleName}\";",
                    cancellationToken).ConfigureAwait(false);

                // 5) kamatek_crm üzerinde şema yetkileri + pg_trgm eklentisi
                progress?.Report("Şema yetkileri ve pg_trgm eklentisi yapılandırılıyor...");
                bool pgTrgmEnabled = false;
                var superAppDbConnString = BuildConnectionString(host, port, DefaultDatabaseName, superuser, request.SuperPassword);
                await using (var dbAdminConn = new NpgsqlConnection(superAppDbConnString))
                {
                    await dbAdminConn.OpenAsync(cancellationToken).ConfigureAwait(false);

                    await ExecuteNonQueryAsync(
                        dbAdminConn,
                        $"GRANT USAGE, CREATE ON SCHEMA public TO \"{DefaultAppRoleName}\";",
                        cancellationToken).ConfigureAwait(false);

                    await ExecuteNonQueryAsync(
                        dbAdminConn,
                        $"GRANT ALL PRIVILEGES ON ALL TABLES IN SCHEMA public TO \"{DefaultAppRoleName}\";",
                        cancellationToken).ConfigureAwait(false);

                    await ExecuteNonQueryAsync(
                        dbAdminConn,
                        $"GRANT ALL PRIVILEGES ON ALL SEQUENCES IN SCHEMA public TO \"{DefaultAppRoleName}\";",
                        cancellationToken).ConfigureAwait(false);

                    await ExecuteNonQueryAsync(
                        dbAdminConn,
                        $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT ALL ON TABLES TO \"{DefaultAppRoleName}\";",
                        cancellationToken).ConfigureAwait(false);

                    await ExecuteNonQueryAsync(
                        dbAdminConn,
                        $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT ALL ON SEQUENCES TO \"{DefaultAppRoleName}\";",
                        cancellationToken).ConfigureAwait(false);

                    try
                    {
                        await ExecuteNonQueryAsync(
                            dbAdminConn,
                            "CREATE EXTENSION IF NOT EXISTS pg_trgm;",
                            cancellationToken).ConfigureAwait(false);
                        pgTrgmEnabled = true;
                    }
                    catch (Exception extEx)
                    {
                        Log.Warning(extEx, "pg_trgm eklentisi etkinleştirilemedi; kurulum devam edecek.");
                        pgTrgmEnabled = false;
                    }
                }

                // 6) Yalnızca kamatek_app bağlantı dizesini doğrula ve DPAPI ile kaydet
                progress?.Report("Uygulama rolü bağlantısı doğrulanıyor...");
                var appConnectionString = BuildAppConnectionString(host, port, DefaultDatabaseName, DefaultAppRoleName, appPassword);
                await using (var verifyConn = new NpgsqlConnection(appConnectionString))
                {
                    await verifyConn.OpenAsync(cancellationToken).ConfigureAwait(false);
                    await using var pingCmd = new NpgsqlCommand("SELECT 1;", verifyConn);
                    await pingCmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                }

                // BinDirectory / ServiceName boşsa yerel tespit ile zenginleştir
                var binDir = request.BinDirectory;
                var serviceName = request.ServiceName;
                if (string.IsNullOrWhiteSpace(binDir) || string.IsNullOrWhiteSpace(serviceName))
                {
                    var detected = await _detector.DetectPrimaryAsync(cancellationToken).ConfigureAwait(false);
                    if (detected is not null)
                    {
                        if (string.IsNullOrWhiteSpace(binDir)) binDir = detected.BinDirectory;
                        if (string.IsNullOrWhiteSpace(serviceName)) serviceName = detected.ServiceName;
                        if (string.IsNullOrWhiteSpace(serverVersion)) serverVersion = detected.Version;
                    }
                }

                // KRİTİK: Yalnızca kamatek_app bağlantı dizesi kaydedilir; superPassword asla yazılmaz!
                AppSettings.SaveSystemPostgresState(
                    plainAppConnectionString: appConnectionString,
                    binDirectory: binDir,
                    serviceName: serviceName,
                    version: serverVersion,
                    port: port,
                    allowLanAccess: request.AllowLanAccess);

                _connectionProvider.UpdateConnectionString(appConnectionString);
                _connectionProvider.SetServerIp(host);

                // 7) Mevcut DatabaseInitializationService ile migration + idempotent DDL çalıştır
                progress?.Report("Veritabanı tabloları ve migration'lar uygulanıyor...");
                var initResult = await _databaseInitializationService.InitializeAsync(
                    cancellationToken,
                    seedDefaultAdminIfEmpty: false).ConfigureAwait(false);

                _connectionProvider.SetConnectionState(true);

                Log.Information(
                    "Sistem PostgreSQL hazırlığı tamamlandı (Host={Host}, Port={Port}, DB={Db}, Role={Role}, Version={Version}, pg_trgm={PgTrgm})",
                    host, port, DefaultDatabaseName, DefaultAppRoleName, serverVersion, pgTrgmEnabled);

                var summary = new ProvisioningSummary(
                    Host: host,
                    Port: port,
                    DatabaseName: DefaultDatabaseName,
                    AppUsername: DefaultAppRoleName,
                    BinDirectory: binDir,
                    ServiceName: serviceName,
                    ServerVersion: serverVersion,
                    ExtensionPgTrgmEnabled: pgTrgmEnabled,
                    HasAnyUsers: initResult.HasAnyUsers,
                    UserCount: initResult.UserCount);

                return Result.Success(summary);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PostgresException pgEx) when (pgEx.SqlState == "28P01")
        {
            return Result.Failure<ProvisioningSummary>("PostgreSQL yönetici (postgres) şifresi hatalı.");
        }
        catch (PostgresException pgEx)
        {
            Log.Error("PostgreSQL hazırlık SQL hatası ({SqlState}): {Message}", pgEx.SqlState, pgEx.MessageText);
            return Result.Failure<ProvisioningSummary>($"Veritabanı hazırlama hatası ({pgEx.SqlState}): {pgEx.MessageText}");
        }
        catch (Exception ex)
        {
            Log.Error("Sistem PostgreSQL hazırlığı başarısız ({Host}:{Port}): {Type}", host, port, ex.GetType().Name);
            return Result.Failure<ProvisioningSummary>($"Veritabanı hazırlama başarısız: {ex.Message}");
        }
    }

    private static string BuildConnectionString(
        string host,
        int port,
        string database,
        string username,
        string password)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = port,
            Database = database,
            Username = username,
            Password = password,
            Timeout = 10,
            CommandTimeout = 60,
            Pooling = false
        };
        return builder.ConnectionString;
    }

    private static string BuildAppConnectionString(
        string host,
        int port,
        string database,
        string username,
        string password)
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Port = port,
            Database = database,
            Username = username,
            Password = password,
            Timeout = 15,
            CommandTimeout = 60,
            Pooling = true,
            MinPoolSize = 1,
            MaxPoolSize = 50
        };
        return builder.ConnectionString;
    }

    private static async Task<bool> ScalarExistsAsync(
        NpgsqlConnection conn,
        string sql,
        string nameParam,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("name", nameParam);
        var result = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is not null && result != DBNull.Value;
    }

    private static async Task ExecuteNonQueryAsync(
        NpgsqlConnection conn,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string GenerateStrongPassword(int length)
    {
        var chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            chars[i] = PasswordAlphabet[RandomNumberGenerator.GetInt32(PasswordAlphabet.Length)];
        }
        return new string(chars);
    }

    private static string EscapeSqlLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}
