using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Serilog;

namespace KamatekCrm.Services;

/// <summary>
/// Windows üzerinde kurulu bağımsız bir PostgreSQL örneğinin yapılandırılmış özeti.
/// </summary>
public sealed record DetectedPostgresInstance(
    string Version,
    string ServiceName,
    bool IsRunning,
    string Host,
    int Port,
    string BinDirectory,
    string DataDirectory)
{
    public string PgDumpPath => string.IsNullOrWhiteSpace(BinDirectory)
        ? string.Empty
        : Path.Combine(BinDirectory, "pg_dump.exe");

    public string PsqlPath => string.IsNullOrWhiteSpace(BinDirectory)
        ? string.Empty
        : Path.Combine(BinDirectory, "psql.exe");

    public bool HasPgDump => !string.IsNullOrWhiteSpace(PgDumpPath) && File.Exists(PgDumpPath);
    public bool HasPsql => !string.IsNullOrWhiteSpace(PsqlPath) && File.Exists(PsqlPath);

    public int MajorVersion
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Version)) return 0;
            var match = Regex.Match(Version, @"(\d+)");
            return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var major)
                ? major
                : 0;
        }
    }
}

public interface ISystemPostgresDetector
{
    Task<IReadOnlyList<DetectedPostgresInstance>> DetectInstancesAsync(CancellationToken cancellationToken = default);
    Task<DetectedPostgresInstance?> DetectPrimaryAsync(CancellationToken cancellationToken = default);
    Task<bool> EnsureServiceRunningAsync(
        string serviceName,
        int port = 5432,
        string host = "127.0.0.1",
        CancellationToken cancellationToken = default);
    Task<bool> IsTcpPortOpenAsync(
        string host,
        int port,
        int timeoutMs = 1500,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Windows Registry (HKLM\SOFTWARE\PostgreSQL\Installations\postgresql-x64-*),
/// Windows Services (postgresql*) ve postgresql.conf üzerinden bağımsız PostgreSQL kurulumlarını tespit eder.
/// </summary>
public sealed class SystemPostgresDetector : ISystemPostgresDetector
{
    private const string RegistryInstallationsPath = @"SOFTWARE\PostgreSQL\Installations";
    private const string DefaultHost = "127.0.0.1";
    private const int DefaultPort = 5432;
    private static readonly TimeSpan ServiceStartTimeout = TimeSpan.FromSeconds(35);

    private static readonly Regex PortLineRegex = new(
        @"^\s*port\s*=\s*'?(\d{2,5})'?(?:\s*#.*)?$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ServiceDataArgRegex = new(
        @"-D\s+(?:""([^""]+)""|(\S+))",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex ServiceVersionRegex = new(
        @"postgresql(?:[-_](?:x64|x86))?[-_](\d+(?:\.\d+)?)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public Task<IReadOnlyList<DetectedPostgresInstance>> DetectInstancesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DetectedPostgresInstance>>(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            // @anchor: system-postgres-detection
            var servicesByName = QueryPostgresServices();
            var matchedServices = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var instances = new List<DetectedPostgresInstance>();

            // 1) Registry: HKLM\SOFTWARE\PostgreSQL\Installations\postgresql-x64-*
            foreach (var regEntry in ReadRegistryInstallations())
            {
                cancellationToken.ThrowIfCancellationRequested();

                var serviceName = regEntry.ServiceId;
                bool isRunning = false;

                if (!string.IsNullOrWhiteSpace(serviceName) &&
                    servicesByName.TryGetValue(serviceName, out var exactSvc))
                {
                    isRunning = exactSvc.IsRunning;
                    matchedServices.Add(exactSvc.ServiceName);
                }
                else
                {
                    // Service ID boşsa sürüm eşleşmesiyle servisi bul
                    var versionMatch = servicesByName.Values.FirstOrDefault(s =>
                        !matchedServices.Contains(s.ServiceName) &&
                        !string.IsNullOrWhiteSpace(regEntry.Version) &&
                        s.ServiceName.Contains(ExtractMajorToken(regEntry.Version), StringComparison.OrdinalIgnoreCase));

                    if (versionMatch is not null)
                    {
                        serviceName = versionMatch.ServiceName;
                        isRunning = versionMatch.IsRunning;
                        matchedServices.Add(versionMatch.ServiceName);
                    }
                }

                var binDir = ResolveBinDirectory(regEntry.BaseDirectory, serviceName);
                var dataDir = regEntry.DataDirectory;
                if (string.IsNullOrWhiteSpace(dataDir) && !string.IsNullOrWhiteSpace(serviceName))
                {
                    dataDir = TryExtractDataDirectoryFromServiceImagePath(serviceName);
                }

                var port = ParsePortFromDataDirectory(dataDir);
                var version = !string.IsNullOrWhiteSpace(regEntry.Version)
                    ? regEntry.Version
                    : ExtractVersionFromText(serviceName, binDir);

                if (string.IsNullOrWhiteSpace(binDir) && string.IsNullOrWhiteSpace(serviceName))
                    continue;

                instances.Add(new DetectedPostgresInstance(
                    Version: version,
                    ServiceName: serviceName ?? string.Empty,
                    IsRunning: isRunning,
                    Host: DefaultHost,
                    Port: port,
                    BinDirectory: binDir,
                    DataDirectory: dataDir ?? string.Empty));
            }

            // 2) Registry'de kaydı olmayan ancak Windows servisi bulunan PostgreSQL örnekleri
            foreach (var svc in servicesByName.Values)
            {
                if (matchedServices.Contains(svc.ServiceName)) continue;
                cancellationToken.ThrowIfCancellationRequested();

                var binDir = ResolveBinDirectory(null, svc.ServiceName);
                var dataDir = TryExtractDataDirectoryFromServiceImagePath(svc.ServiceName);
                var port = ParsePortFromDataDirectory(dataDir);
                var version = ExtractVersionFromText(svc.ServiceName, binDir);

                instances.Add(new DetectedPostgresInstance(
                    Version: version,
                    ServiceName: svc.ServiceName,
                    IsRunning: svc.IsRunning,
                    Host: DefaultHost,
                    Port: port,
                    BinDirectory: binDir,
                    DataDirectory: dataDir ?? string.Empty));
            }

            // Çalışan örnekler, ardından en yüksek ana sürüm, ardından pg_dump varlığı ve 5432 portu öncelikli
            var ordered = instances
                .GroupBy(i => $"{i.ServiceName}|{i.BinDirectory}|{i.Port}", StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderByDescending(i => i.IsRunning)
                .ThenByDescending(i => i.MajorVersion)
                .ThenByDescending(i => i.HasPgDump && i.HasPsql)
                .ThenBy(i => i.Port == DefaultPort ? 0 : 1)
                .ToList();

            return ordered;
        }, cancellationToken);
    }

    public async Task<DetectedPostgresInstance?> DetectPrimaryAsync(CancellationToken cancellationToken = default)
    {
        var instances = await DetectInstancesAsync(cancellationToken).ConfigureAwait(false);
        return instances.FirstOrDefault();
    }

    public async Task<bool> EnsureServiceRunningAsync(
        string serviceName,
        int port = DefaultPort,
        string host = DefaultHost,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return false;

        var effectivePort = port > 0 ? port : DefaultPort;
        var effectiveHost = string.IsNullOrWhiteSpace(host) ? DefaultHost : host;

        try
        {
            if (IsServiceRunning(serviceName))
            {
                return await WaitForTcpPortAsync(effectiveHost, effectivePort, TimeSpan.FromSeconds(5), cancellationToken)
                    .ConfigureAwait(false);
            }

            Log.Information("PostgreSQL Windows servisi durmuş görünüyor; başlatılıyor: {ServiceName}", serviceName);

            // Önce doğrudan ServiceController ile dene (admin yetkisi zaten varsa UAC penceresi açmaz)
            bool startedDirectly = false;
            try
            {
                using var sc = new ServiceController(serviceName);
                if (sc.Status is ServiceControllerStatus.Stopped or ServiceControllerStatus.Paused)
                {
                    sc.Start();
                    startedDirectly = true;
                }
            }
            catch (InvalidOperationException ex)
            {
                Log.Debug(ex, "Doğrudan ServiceController.Start yetki gerektiriyor; UAC ile sc start denenecek.");
            }
            catch (Win32Exception ex)
            {
                Log.Debug(ex, "Doğrudan ServiceController.Start Win32 hatası verdi; UAC ile sc start denenecek.");
            }

            if (!startedDirectly)
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "sc.exe",
                    Arguments = $"start \"{serviceName}\"",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };

                try
                {
                    using var proc = Process.Start(startInfo);
                    if (proc is not null)
                    {
                        await proc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    Log.Warning("Kullanıcı PostgreSQL servisini başlatmak için UAC onayını iptal etti: {ServiceName}", serviceName);
                    return false;
                }
            }

            // 35 saniye boyunca servisin Running olmasını ve TCP portunun açılmasını bekle
            var deadline = DateTime.UtcNow + ServiceStartTimeout;
            while (DateTime.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (IsServiceRunning(serviceName) &&
                    await IsTcpPortOpenAsync(effectiveHost, effectivePort, 1000, cancellationToken).ConfigureAwait(false))
                {
                    Log.Information("PostgreSQL servisi başarıyla başlatıldı: {ServiceName} ({Host}:{Port})", serviceName, effectiveHost, effectivePort);
                    return true;
                }

                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }

            Log.Warning("PostgreSQL servisi {TimeoutSeconds} saniye içinde hazır hale gelmedi: {ServiceName}", (int)ServiceStartTimeout.TotalSeconds, serviceName);
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "PostgreSQL servisi başlatılamadı: {ServiceName}", serviceName);
            return false;
        }
    }

    public async Task<bool> IsTcpPortOpenAsync(
        string host,
        int port,
        int timeoutMs = 1500,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(host) || port <= 0 || port > 65535)
            return false;

        try
        {
            using var client = new TcpClient();
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linkedCts.CancelAfter(Math.Max(200, timeoutMs));
            await client.ConnectAsync(host, port, linkedCts.Token).ConfigureAwait(false);
            return client.Connected;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// BackupService tarafından pg_dump/pg_restore çözümlemesinde kullanılan hızlı Registry bin klasörü tarayıcısı.
    /// </summary>
    public static IReadOnlyList<string> EnumerateRegistryBinDirectories()
    {
        var dirs = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in ReadRegistryInstallations())
        {
            var binDir = ResolveBinDirectory(entry.BaseDirectory, entry.ServiceId);
            if (!string.IsNullOrWhiteSpace(binDir) && Directory.Exists(binDir) && seen.Add(binDir))
            {
                dirs.Add(binDir);
            }
        }

        return dirs;
    }

    private async Task<bool> WaitForTcpPortAsync(
        string host,
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await IsTcpPortOpenAsync(host, port, 1000, cancellationToken).ConfigureAwait(false))
                return true;
            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        }
        return false;
    }

    private static bool IsServiceRunning(string serviceName)
    {
        try
        {
            using var sc = new ServiceController(serviceName);
            return sc.Status == ServiceControllerStatus.Running;
        }
        catch
        {
            return false;
        }
    }

    private static Dictionary<string, ServiceEntry> QueryPostgresServices()
    {
        var map = new Dictionary<string, ServiceEntry>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var svc in ServiceController.GetServices())
            {
                using (svc)
                {
                    if (!svc.ServiceName.StartsWith("postgresql", StringComparison.OrdinalIgnoreCase))
                        continue;

                    map[svc.ServiceName] = new ServiceEntry(
                        svc.ServiceName,
                        svc.Status == ServiceControllerStatus.Running);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Windows PostgreSQL servisleri listelenemedi.");
        }

        return map;
    }

    private static List<RegistryEntry> ReadRegistryInstallations()
    {
        var entries = new List<RegistryEntry>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var installRoot = hklm.OpenSubKey(RegistryInstallationsPath);
                if (installRoot is null) continue;

                foreach (var subKeyName in installRoot.GetSubKeyNames())
                {
                    if (!subKeyName.StartsWith("postgresql", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (!seenKeys.Add(subKeyName))
                        continue;

                    using var subKey = installRoot.OpenSubKey(subKeyName);
                    if (subKey is null) continue;

                    var baseDir = subKey.GetValue("Base Directory") as string ?? string.Empty;
                    var dataDir = subKey.GetValue("Data Directory") as string ?? string.Empty;
                    var version = subKey.GetValue("Version") as string ?? string.Empty;
                    var serviceId = subKey.GetValue("Service ID") as string ?? subKeyName;

                    entries.Add(new RegistryEntry(
                        SubKeyName: subKeyName,
                        BaseDirectory: baseDir.Trim(),
                        DataDirectory: dataDir.Trim(),
                        Version: version.Trim(),
                        ServiceId: serviceId.Trim()));
                }
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "PostgreSQL Registry taraması atlandı ({View}).", view);
            }
        }

        return entries;
    }

    private static string ResolveBinDirectory(string? baseDirectory, string? serviceName)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            var candidate = Path.Combine(baseDirectory, "bin");
            if (Directory.Exists(candidate))
                return candidate;
            if (Directory.Exists(baseDirectory) &&
                (File.Exists(Path.Combine(baseDirectory, "pg_dump.exe")) || File.Exists(Path.Combine(baseDirectory, "psql.exe"))))
            {
                return baseDirectory;
            }
        }

        if (!string.IsNullOrWhiteSpace(serviceName))
        {
            var imagePath = ReadServiceImagePath(serviceName);
            var exePath = ExtractExecutableFromImagePath(imagePath);
            if (!string.IsNullOrWhiteSpace(exePath))
            {
                var dir = Path.GetDirectoryName(exePath);
                if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                    return dir;
            }
        }

        return string.Empty;
    }

    private static string? TryExtractDataDirectoryFromServiceImagePath(string serviceName)
    {
        var imagePath = ReadServiceImagePath(serviceName);
        if (string.IsNullOrWhiteSpace(imagePath)) return null;

        var match = ServiceDataArgRegex.Match(imagePath);
        if (!match.Success) return null;

        var raw = !string.IsNullOrWhiteSpace(match.Groups[1].Value)
            ? match.Groups[1].Value
            : match.Groups[2].Value;

        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    private static string? ReadServiceImagePath(string serviceName)
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}");
            return key?.GetValue("ImagePath") as string;
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractExecutableFromImagePath(string? imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath)) return null;
        var trimmed = imagePath.Trim();
        if (trimmed.StartsWith('"'))
        {
            var endQuote = trimmed.IndexOf('"', 1);
            return endQuote > 1 ? trimmed[1..endQuote] : null;
        }

        var firstSpace = trimmed.IndexOf(' ');
        return firstSpace > 0 ? trimmed[..firstSpace] : trimmed;
    }

    private static int ParsePortFromDataDirectory(string? dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory) || !Directory.Exists(dataDirectory))
            return DefaultPort;

        // PostgreSQL'de postgresql.auto.conf, postgresql.conf değerini ezer
        int? port = TryParsePortFromConfFile(Path.Combine(dataDirectory, "postgresql.auto.conf"))
                    ?? TryParsePortFromConfFile(Path.Combine(dataDirectory, "postgresql.conf"));

        return port is > 0 and <= 65535 ? port.Value : DefaultPort;
    }

    private static int? TryParsePortFromConfFile(string filePath)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            int? lastPort = null;
            foreach (var line in File.ReadLines(filePath))
            {
                var match = PortLineRegex.Match(line);
                if (match.Success &&
                    int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
                    parsed is > 0 and <= 65535)
                {
                    lastPort = parsed;
                }
            }
            return lastPort;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "postgresql.conf okunamadı (yetki veya kilit): {FilePath}", filePath);
            return null;
        }
    }

    private static string ExtractVersionFromText(string? serviceName, string? binDirectory)
    {
        if (!string.IsNullOrWhiteSpace(serviceName))
        {
            var match = ServiceVersionRegex.Match(serviceName);
            if (match.Success) return match.Groups[1].Value;
        }

        if (!string.IsNullOrWhiteSpace(binDirectory))
        {
            var match = Regex.Match(binDirectory, @"PostgreSQL[\\/](\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
            if (match.Success) return match.Groups[1].Value;
        }

        return string.Empty;
    }

    private static string ExtractMajorToken(string version)
    {
        var match = Regex.Match(version, @"(\d+)");
        return match.Success ? match.Groups[1].Value : version;
    }

    private sealed record ServiceEntry(string ServiceName, bool IsRunning);
    private sealed record RegistryEntry(
        string SubKeyName,
        string BaseDirectory,
        string DataDirectory,
        string Version,
        string ServiceId);
}
