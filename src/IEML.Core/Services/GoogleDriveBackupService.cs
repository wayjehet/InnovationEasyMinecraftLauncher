using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Google.Apis.Util.Store;
using Google.Apis.Download;
using Google.Apis.Upload;
using IEML.Core.Contracts;
using IEML.Core.Models;
using Newtonsoft.Json;
using DriveFile = Google.Apis.Drive.v3.Data.File;
using JsonSerializer = System.Text.Json.JsonSerializer;

namespace IEML.Core.Services;

public sealed record DriveBackupRecord(string Id, string Name, DateTime? CreatedAt, long? Size)
{
    public override string ToString()
    {
        var size = Size is > 0 ? $" · {Size.Value / 1024d / 1024d:0.#} MB" : "";
        var date = CreatedAt is { } created ? $" · {created.ToLocalTime():g}" : "";
        return Name + size + date;
    }
}

public sealed class GoogleDriveBackupService
{
    const string ClientId = "821899593170-j9ape7l4np6g3kf9fmh8o8opirsgk4u1.apps.googleusercontent.com";
    const string BackupFolderName = "Innovation Easy Minecraft Launcher Backups";
    const string BackupPrefix = "ieml-backup-";
    const long MaxRestoreBytes = 50L * 1024 * 1024 * 1024;
    const int MaxRestoreFiles = 200_000;

    static readonly string[] Scopes = { DriveService.Scope.DriveFile };
    static readonly HashSet<string> ExcludedRootDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "assets", "libraries", "runtime", "versions", "natives", "logs", "crash-reports",
        "downloads", ".cache", "webcache"
    };
    static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    readonly IInstanceService _instances;
    readonly DpapiDataStore _tokenStore = new(AppPaths.GoogleDriveToken);
    readonly SemaphoreSlim _authGate = new(1, 1);
    DriveService? _drive;

    public bool HasSavedCredential => _tokenStore.HasValue;

    public GoogleDriveBackupService(IInstanceService instances) => _instances = instances;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await _authGate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(AppPaths.GoogleDriveOAuthClient))
                throw new InvalidOperationException(Loc.T("GoogleDriveBackupService.016", AppPaths.GoogleDriveOAuthClient));

            GoogleClientSecrets googleClientSecrets;
            await using (var stream = File.OpenRead(AppPaths.GoogleDriveOAuthClient))
                googleClientSecrets = GoogleClientSecrets.FromStream(stream);

            var clientSecrets = googleClientSecrets.Secrets;
            if (!string.Equals(clientSecrets.ClientId, ClientId, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(clientSecrets.ClientSecret))
                throw new InvalidOperationException(Loc.T("GoogleDriveBackupService.017"));

            var credential = await GoogleWebAuthorizationBroker.AuthorizeAsync(
                clientSecrets,
                Scopes,
                "IEML",
                cancellationToken,
                _tokenStore);

            _drive?.Dispose();
            _drive = new DriveService(new BaseClientService.Initializer
            {
                HttpClientInitializer = credential,
                ApplicationName = "Innovation Easy Minecraft Launcher"
            });
        }
        finally
        {
            _authGate.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        await _authGate.WaitAsync();
        try
        {
            _drive?.Dispose();
            _drive = null;
            await _tokenStore.ClearAsync();
        }
        finally
        {
            _authGate.Release();
        }
    }

    public async Task<IReadOnlyList<DriveBackupRecord>> ListBackupsAsync(CancellationToken cancellationToken = default)
    {
        var drive = await GetDriveAsync(cancellationToken);
        var folderId = await GetBackupFolderIdAsync(drive, cancellationToken);
        var records = new List<DriveBackupRecord>();
        string? pageToken = null;
        do
        {
            var request = drive.Files.List();
            request.Q = $"'{folderId}' in parents and trashed = false";
            request.PageSize = 1000;
            request.PageToken = pageToken;
            request.Fields = "nextPageToken,files(id,name,mimeType,size,createdTime)";
            var response = await request.ExecuteAsync(cancellationToken);
            foreach (var file in response.Files ?? new List<DriveFile>())
            {
                if (file.MimeType != "application/zip" || file.Name is null ||
                    !file.Name.StartsWith(BackupPrefix, StringComparison.Ordinal))
                    continue;
                records.Add(new DriveBackupRecord(file.Id, file.Name, file.CreatedTimeDateTimeOffset?.UtcDateTime, file.Size));
            }
            pageToken = response.NextPageToken;
        } while (!string.IsNullOrEmpty(pageToken));

        return records.OrderByDescending(x => x.CreatedAt).ToArray();
    }

    public async Task<DriveBackupRecord> CreateBackupAsync(Guid instanceId, CancellationToken cancellationToken = default)
    {
        var drive = await GetDriveAsync(cancellationToken);
        var config = await _instances.GetAsync(instanceId)
            ?? throw new InvalidOperationException(Loc.T("GoogleDriveBackupService.001"));
        var source = Path.GetFullPath(_instances.GetInstanceDir(instanceId));

        if (GameLog.Last is { ExitCode: null } launch && SamePath(launch.GameDir, source))
            throw new InvalidOperationException(Loc.T("GoogleDriveBackupService.002"));
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException(source);
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(Loc.T("GoogleDriveBackupService.003"));

        var archivePath = Path.Combine(Path.GetTempPath(), $"ieml-backup-{Guid.NewGuid():N}.zip");
        try
        {
            await Task.Run(() => CreateArchive(source, config, archivePath, cancellationToken), cancellationToken);
            if (new FileInfo(archivePath).Length > MaxRestoreBytes)
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.011"));
            var folderId = await GetBackupFolderIdAsync(drive, cancellationToken);
            var title = SafeFilePart(config.Name);
            var fileName = $"{BackupPrefix}{title}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
            var metadata = new DriveFile
            {
                Name = fileName[..Math.Min(fileName.Length, 180)] + ".zip",
                MimeType = "application/zip",
                Parents = new List<string> { folderId }
            };

            await using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
            var upload = drive.Files.Create(metadata, stream, "application/zip");
            upload.Fields = "id,name,size,createdTime";
            var result = await upload.UploadAsync(cancellationToken);
            if (result.Status != UploadStatus.Completed || upload.ResponseBody is null)
                throw new IOException(Loc.T("GoogleDriveBackupService.004", result.Exception?.Message ?? result.Status.ToString()));

            var file = upload.ResponseBody;
            return new DriveBackupRecord(file.Id, file.Name, file.CreatedTimeDateTimeOffset?.UtcDateTime, file.Size);
        }
        finally
        {
            if (File.Exists(archivePath)) File.Delete(archivePath);
        }
    }

    public async Task DeleteBackupAsync(DriveBackupRecord backup, CancellationToken cancellationToken = default)
    {
        var drive = await GetDriveAsync(cancellationToken);
        await drive.Files.Delete(backup.Id).ExecuteAsync(cancellationToken);
    }

    public async Task<InstanceConfig> RestoreAsNewInstanceAsync(
        DriveBackupRecord backup, string restoredSuffix, CancellationToken cancellationToken = default)
    {
        var drive = await GetDriveAsync(cancellationToken);
        var archivePath = Path.Combine(Path.GetTempPath(), $"ieml-restore-{Guid.NewGuid():N}.zip");
        try
        {
            var metadataRequest = drive.Files.Get(backup.Id);
            metadataRequest.Fields = "size,mimeType";
            var metadata = await metadataRequest.ExecuteAsync(cancellationToken);
            if (metadata.MimeType != "application/zip" || metadata.Size is null)
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.010"));
            if (metadata.Size > MaxRestoreBytes)
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.011"));
            await using (var stream = new FileStream(archivePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                var download = await drive.Files.Get(backup.Id).DownloadAsync(stream, cancellationToken);
                if (download.Status != DownloadStatus.Completed)
                    throw new IOException(Loc.T("GoogleDriveBackupService.005", download.Exception?.Message ?? download.Status.ToString()));
            }

            return await RestoreArchiveAsync(archivePath, restoredSuffix, cancellationToken);
        }
        finally
        {
            if (File.Exists(archivePath)) File.Delete(archivePath);
        }
    }

    async Task<InstanceConfig> RestoreArchiveAsync(string archivePath, string restoredSuffix, CancellationToken cancellationToken)
    {
        BackupManifest manifest;
        using (var archive = ZipFile.OpenRead(archivePath))
        {
            var manifestEntry = archive.GetEntry("_ieml/manifest.json")
                ?? throw new InvalidDataException(Loc.T("GoogleDriveBackupService.006"));
            if (manifestEntry.Length > 4 * 1024 * 1024)
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.007"));

            await using (var manifestStream = manifestEntry.Open())
                manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(manifestStream, JsonOptions, cancellationToken)
                    ?? throw new InvalidDataException(Loc.T("GoogleDriveBackupService.006"));
            await ValidateManifestAsync(manifest, archive, cancellationToken);
        }

        var config = manifest.Instance;
        config.Id = Guid.NewGuid();
        var baseName = config.Name + restoredSuffix;
        var existingNames = (await _instances.ListAsync()).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        config.Name = baseName;
        for (var suffix = 2; existingNames.Contains(config.Name); suffix++)
            config.Name = $"{baseName} ({suffix})";
        config.AccountId = null;
        config.JavaPath = null;
        config.QuickCards = new();
        config.Servers ??= new();
        config.LegacyRoot = null;
        config.LegacyVersionId = null;

        try
        {
            await _instances.CreateAsync(config);
            var target = Path.GetFullPath(_instances.GetInstanceDir(config.Id));
            using var archive = ZipFile.OpenRead(archivePath);
            foreach (var item in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = archive.GetEntry(item.Path)!;
                var destination = ResolveArchivePath(target, item.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var input = entry.Open();
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                await input.CopyToAsync(output, cancellationToken);
            }
            await _instances.SaveAsync(config);
            return config;
        }
        catch (Exception restoreError)
        {
            try
            {
                await _instances.DeleteAsync(config.Id);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(Loc.T("GoogleDriveBackupService.009"), restoreError, cleanupError);
            }
            throw;
        }
    }

    static void CreateArchive(string source, InstanceConfig config, string archivePath, CancellationToken cancellationToken)
    {
        var manifest = new BackupManifest
        {
            CreatedAtUtc = DateTime.UtcNow,
            Instance = CopyForBackup(config)
        };

        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var pending = new Stack<string>();
            long totalSize = 0;
            pending.Push(source);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = pending.Pop();
                var isRoot = string.Equals(directory, source, StringComparison.OrdinalIgnoreCase);
                foreach (var child in Directory.EnumerateDirectories(directory))
                {
                    var name = Path.GetFileName(child);
                    if (isRoot && ExcludedRootDirectories.Contains(name)) continue;
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
                }

                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (manifest.Files.Count >= MaxRestoreFiles)
                        throw new InvalidDataException(Loc.T("GoogleDriveBackupService.015"));
                    var name = Path.GetFileName(file);
                    if (isRoot && (name.Equals("instance.json", StringComparison.OrdinalIgnoreCase) ||
                                   name.Equals(LegacyInstances.ConfigName, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;

                    var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
                    if (relative.Equals("_ieml", StringComparison.OrdinalIgnoreCase) ||
                        relative.StartsWith("_ieml/", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException(Loc.T("GoogleDriveBackupService.010"));
                    var entry = archive.CreateEntry(relative, CompressionLevel.Optimal);
                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                    using var output = entry.Open();
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[81920];
                    long length = 0;
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        totalSize = checked(totalSize + read);
                        if (totalSize > MaxRestoreBytes)
                            throw new InvalidDataException(Loc.T("GoogleDriveBackupService.011"));
                        output.Write(buffer, 0, read);
                        hash.AppendData(buffer, 0, read);
                        length += read;
                    }
                    manifest.Files.Add(new BackupFile(relative, length, Convert.ToHexString(hash.GetHashAndReset())));
                }
            }

            var manifestEntry = archive.CreateEntry("_ieml/manifest.json", CompressionLevel.Optimal);
            using var manifestStream = manifestEntry.Open();
            JsonSerializer.Serialize(manifestStream, manifest, JsonOptions);
        }
    }

    static async Task ValidateManifestAsync(BackupManifest manifest, ZipArchive archive, CancellationToken cancellationToken)
    {
        if (manifest.Instance is null || manifest.Files is null || manifest.FormatVersion != 1 ||
            string.IsNullOrWhiteSpace(manifest.Instance.Name) || string.IsNullOrWhiteSpace(manifest.Instance.McVersion) ||
            !Enum.IsDefined(manifest.Instance.Loader) || manifest.Files.Count > MaxRestoreFiles)
            throw new InvalidDataException(Loc.T("GoogleDriveBackupService.010"));
        if (manifest.Instance.Servers is null)
            manifest.Instance.Servers = new();

        var byPath = new Dictionary<string, BackupFile>(StringComparer.OrdinalIgnoreCase);
        long totalSize = 0;
        foreach (var file in manifest.Files)
        {
            if (file is null || file.Path is null || file.Sha256 is null ||
                !IsSafeArchivePath(file.Path) || file.Length < 0 ||
                file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit) ||
                !byPath.TryAdd(file.Path, file))
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.010"));
            totalSize = checked(totalSize + file.Length);
            if (totalSize > MaxRestoreBytes)
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.011"));
            if (file.Path.Equals("instance.json", StringComparison.OrdinalIgnoreCase) ||
                file.Path.Equals(LegacyInstances.ConfigName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.010"));

            var entry = archive.GetEntry(file.Path);
            if (entry is null || entry.Length != file.Length)
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.010"));

            await using var stream = entry.Open();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hash.AppendData(buffer, 0, read);
            }
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(file.Sha256), hash.GetHashAndReset()))
                throw new InvalidDataException(Loc.T("GoogleDriveBackupService.012", file.Path));
        }

        if (archive.Entries.Count != byPath.Count + 1 ||
            archive.Entries.Any(e => e.FullName != "_ieml/manifest.json" && !byPath.ContainsKey(e.FullName)))
            throw new InvalidDataException(Loc.T("GoogleDriveBackupService.010"));
    }

    static bool IsSafeArchivePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') ||
            path.Contains(':') || path.Contains('\0') || Path.IsPathRooted(path))
            return false;
        var parts = path.Split('/');
        return parts.All(part =>
        {
            if (part.Length == 0 || part == "." || part == ".." ||
                part.EndsWith(' ') || part.EndsWith('.') ||
                part.Any(c => Path.GetInvalidFileNameChars().Contains(c)))
                return false;
            var deviceName = part.Split('.')[0];
            return !ReservedWindowsNames.Contains(deviceName);
        });
    }

    static string ResolveArchivePath(string root, string relative)
    {
        if (!IsSafeArchivePath(relative))
            throw new InvalidDataException(Loc.T("GoogleDriveBackupService.013", relative));
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.T("GoogleDriveBackupService.013", relative));
        return fullPath;
    }

    static InstanceConfig CopyForBackup(InstanceConfig config) => new()
    {
        Name = config.Name,
        McVersion = config.McVersion,
        Loader = config.Loader,
        LoaderVersion = config.LoaderVersion,
        MaxMemoryMb = config.MaxMemoryMb,
        ExtraJvmArgs = config.ExtraJvmArgs,
        AutoJoinServer = config.AutoJoinServer,
        Servers = config.Servers.Select(x => new InstanceServer { Name = x.Name, Address = x.Address }).ToList(),
        CreatedAt = config.CreatedAt
    };

    async Task<DriveService> GetDriveAsync(CancellationToken cancellationToken)
    {
        if (_drive is not null) return _drive;
        if (!HasSavedCredential)
            throw new InvalidOperationException(Loc.T("GoogleDriveBackupService.014"));
        await ConnectAsync(cancellationToken);
        return _drive!;
    }

    async Task<string> GetBackupFolderIdAsync(DriveService drive, CancellationToken cancellationToken)
    {
        var request = drive.Files.List();
        request.Q = $"name = '{BackupFolderName}' and mimeType = 'application/vnd.google-apps.folder' and trashed = false";
        request.PageSize = 100;
        request.Fields = "files(id,name)";
        var response = await request.ExecuteAsync(cancellationToken);
        var folder = response.Files?.FirstOrDefault();
        if (folder is not null) return folder.Id;

        var created = await drive.Files.Create(new DriveFile
        {
            Name = BackupFolderName,
            MimeType = "application/vnd.google-apps.folder"
        }).ExecuteAsync(cancellationToken);
        return created.Id;
    }

    static bool SamePath(string first, string second)
    {
        try { return string.Equals(Path.GetFullPath(first).TrimEnd('\\', '/'), Path.GetFullPath(second).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static string SafeFilePart(string name)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
        safe = safe.Trim(' ', '.', '-');
        return string.IsNullOrEmpty(safe) ? "instance" : safe[..Math.Min(safe.Length, 60)];
    }

    sealed class BackupManifest
    {
        public int FormatVersion { get; set; } = 1;
        public DateTime CreatedAtUtc { get; set; }
        public InstanceConfig Instance { get; set; } = new();
        public List<BackupFile> Files { get; set; } = new();
    }

    sealed record BackupFile(string Path, long Length, string Sha256);

    sealed class DpapiDataStore(string path) : IDataStore
    {
        readonly SemaphoreSlim _gate = new(1, 1);
        public bool HasValue => File.Exists(path);

        public async Task StoreAsync<T>(string key, T value)
        {
            ArgumentNullException.ThrowIfNull(key);
            await _gate.WaitAsync();
            try
            {
                var clear = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value));
                byte[]? protectedData = null;
                try
                {
                    protectedData = Secrets.Protect(clear, Secrets.GoogleDriveToken);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    try
                    {
                        await File.WriteAllBytesAsync(temp, protectedData);
                        File.Move(temp, path, true);
                    }
                    finally
                    {
                        if (File.Exists(temp)) File.Delete(temp);
                    }
                }
                finally
                {
                    Secrets.Zero(clear);
                    Secrets.Zero(protectedData);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<T> GetAsync<T>(string key)
        {
            ArgumentNullException.ThrowIfNull(key);
            await _gate.WaitAsync();
            try
            {
                if (!File.Exists(path)) return default!;
                var protectedData = await File.ReadAllBytesAsync(path);
                byte[]? clear = null;
                try
                {
                    clear = Secrets.Unprotect(protectedData, Secrets.GoogleDriveToken);
                    return JsonConvert.DeserializeObject<T>(Encoding.UTF8.GetString(clear))!;
                }
                finally
                {
                    Secrets.Zero(protectedData);
                    Secrets.Zero(clear);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task DeleteAsync<T>(string key)
        {
            ArgumentNullException.ThrowIfNull(key);
            await _gate.WaitAsync();
            try { if (File.Exists(path)) File.Delete(path); }
            finally { _gate.Release(); }
        }

        public async Task ClearAsync()
        {
            await _gate.WaitAsync();
            try { if (File.Exists(path)) File.Delete(path); }
            finally { _gate.Release(); }
        }
    }
}
