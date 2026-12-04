using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using IEML.Core.Contracts;
using IEML.Core.Models;

namespace IEML.Core.Services;

public sealed class LocalInstanceBackupService(IInstanceService instances)
{
    const long MaxArchiveBytes = 50L * 1024 * 1024 * 1024;
    const int MaxFiles = 200_000;
    const string ManifestPath = "_ieml/manifest.json";
    static readonly string[] BackupDirectories = ["saves", "mods", "config", "resourcepacks", "shaderpacks"];
    static readonly HashSet<string> BackupRootFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "options.txt", "optionsof.txt", "optionsshaders.txt"
    };
    static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public async Task CreateBackupAsync(Guid instanceId, string archivePath, CancellationToken cancellationToken = default)
    {
        var config = await instances.GetAsync(instanceId)
            ?? throw new InvalidOperationException(Loc.T("LocalBackupService.001"));
        var source = Path.GetFullPath(instances.GetInstanceDir(instanceId));
        if (GameLog.Last is { ExitCode: null } launch && SamePath(launch.GameDir, source))
            throw new InvalidOperationException(Loc.T("LocalBackupService.002"));
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException(source);
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
            throw new IOException(Loc.T("LocalBackupService.003"));

        var destination = Path.GetFullPath(archivePath);
        if (IsSameOrChild(source, destination))
            throw new InvalidOperationException(Loc.T("LocalBackupService.004"));
        var destinationDirectory = Path.GetDirectoryName(destination)
            ?? throw new InvalidOperationException(Loc.T("LocalBackupService.005"));
        if (!Directory.Exists(destinationDirectory))
            throw new DirectoryNotFoundException(destinationDirectory);

        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await Task.Run(() => WriteArchive(source, config, temp, cancellationToken), cancellationToken);
            File.Move(temp, destination, true);
        }
        catch
        {
            if (File.Exists(temp)) File.Delete(temp);
            throw;
        }
    }

    public async Task<InstanceConfig> RestoreAsNewInstanceAsync(
        string archivePath, string restoredSuffix, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(archivePath))
            throw new FileNotFoundException(Loc.T("LocalBackupService.006"), archivePath);
        if (new FileInfo(archivePath).Length > MaxArchiveBytes)
            throw new InvalidDataException(Loc.T("LocalBackupService.007"));

        using var archive = ZipFile.OpenRead(archivePath);
        var manifestEntry = archive.GetEntry(ManifestPath)
            ?? throw new InvalidDataException(Loc.T("LocalBackupService.008"));
        if (manifestEntry.Length > 4 * 1024 * 1024)
            throw new InvalidDataException(Loc.T("LocalBackupService.008"));

        BackupManifest manifest;
        await using (var stream = manifestEntry.Open())
            manifest = await JsonSerializer.DeserializeAsync<BackupManifest>(stream, JsonOptions, cancellationToken)
                ?? throw new InvalidDataException(Loc.T("LocalBackupService.008"));
        await ValidateArchiveAsync(manifest, archive, cancellationToken);

        var config = manifest.Instance;
        config.Id = Guid.NewGuid();
        var baseName = config.Name + restoredSuffix;
        var existingNames = (await instances.ListAsync()).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        config.Name = baseName;
        for (var suffix = 2; existingNames.Contains(config.Name); suffix++)
            config.Name = $"{baseName} ({suffix})";
        config.AccountId = null;
        config.JavaPath = null;
        config.ExtraJvmArgs = null;
        config.AutoJoinServer = null;
        config.Servers = new();
        config.QuickCards = new();
        config.LegacyRoot = null;
        config.LegacyVersionId = null;

        try
        {
            await instances.CreateAsync(config);
            var targetRoot = Path.GetFullPath(instances.GetInstanceDir(config.Id));
            foreach (var file in manifest.Files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = archive.GetEntry(file.Path)
                    ?? throw new InvalidDataException(Loc.T("LocalBackupService.008"));
                var destination = ResolveArchivePath(targetRoot, file.Path);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var input = entry.Open();
                await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
                await input.CopyToAsync(output, cancellationToken);
            }
            await instances.SaveAsync(config);
            return config;
        }
        catch (Exception restoreError)
        {
            try
            {
                await instances.DeleteAsync(config.Id);
            }
            catch (Exception cleanupError)
            {
                throw new AggregateException(Loc.T("LocalBackupService.009"), restoreError, cleanupError);
            }
            throw;
        }
    }

    static void WriteArchive(string source, InstanceConfig config, string archivePath, CancellationToken cancellationToken)
    {
        var manifest = new BackupManifest { CreatedAtUtc = DateTime.UtcNow, Instance = CopyForBackup(config) };
        using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
        long totalSize = 0;
        foreach (var rootName in BackupDirectories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = Path.Combine(source, rootName);
            if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) continue;

            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = pending.Pop();
                foreach (var child in Directory.EnumerateDirectories(directory))
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);

                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
                    if (manifest.Files.Count >= MaxFiles)
                        throw new InvalidDataException(Loc.T("LocalBackupService.010"));

                    var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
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
                        if (totalSize > MaxArchiveBytes)
                            throw new InvalidDataException(Loc.T("LocalBackupService.007"));
                        output.Write(buffer, 0, read);
                        hash.AppendData(buffer, 0, read);
                        length += read;
                    }
                    manifest.Files.Add(new BackupFile(relative, length, Convert.ToHexString(hash.GetHashAndReset())));
                }
            }
        }

        foreach (var rootFile in BackupRootFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = Path.Combine(source, rootFile);
            if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0) continue;
            if (manifest.Files.Count >= MaxFiles)
                throw new InvalidDataException(Loc.T("LocalBackupService.010"));

            var entry = archive.CreateEntry(rootFile, CompressionLevel.Optimal);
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
                if (totalSize > MaxArchiveBytes)
                    throw new InvalidDataException(Loc.T("LocalBackupService.007"));
                output.Write(buffer, 0, read);
                hash.AppendData(buffer, 0, read);
                length += read;
            }
            manifest.Files.Add(new BackupFile(rootFile, length, Convert.ToHexString(hash.GetHashAndReset())));
        }

        var manifestEntry = archive.CreateEntry(ManifestPath, CompressionLevel.Optimal);
        using var manifestStream = manifestEntry.Open();
        JsonSerializer.Serialize(manifestStream, manifest, JsonOptions);
    }

    static async Task ValidateArchiveAsync(BackupManifest manifest, ZipArchive archive, CancellationToken cancellationToken)
    {
        if (manifest.Instance is null || manifest.Files is null || manifest.FormatVersion != 1 ||
            string.IsNullOrWhiteSpace(manifest.Instance.Name) || string.IsNullOrWhiteSpace(manifest.Instance.McVersion) ||
            !Enum.IsDefined(manifest.Instance.Loader) || manifest.Files.Count > MaxFiles)
            throw new InvalidDataException(Loc.T("LocalBackupService.008"));

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException(Loc.T("LocalBackupService.008"));
        if (entries.Count != manifest.Files.Count + 1 || !entries.ContainsKey(ManifestPath))
            throw new InvalidDataException(Loc.T("LocalBackupService.008"));

        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalSize = 0;
        foreach (var file in manifest.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file is null || file.Path is null || file.Sha256 is null ||
                !IsAllowedPath(file.Path) || file.Length < 0 ||
                file.Sha256.Length != 64 || !file.Sha256.All(Uri.IsHexDigit) ||
                !listed.Add(file.Path) || !entries.TryGetValue(file.Path, out var entry) ||
                entry.Length != file.Length)
                throw new InvalidDataException(Loc.T("LocalBackupService.008"));
            totalSize = checked(totalSize + file.Length);
            if (totalSize > MaxArchiveBytes)
                throw new InvalidDataException(Loc.T("LocalBackupService.007"));

            await using var input = entry.Open();
            var hash = await SHA256.HashDataAsync(input, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(Convert.FromHexString(file.Sha256), hash))
                throw new InvalidDataException(Loc.T("LocalBackupService.011", file.Path));
        }
    }

    static bool IsAllowedPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') ||
            path.Contains(':') || path.Contains('\0') || Path.IsPathRooted(path))
            return false;
        var parts = path.Split('/');
        if (!parts.All(part => part.Length > 0 && part != "." && part != ".." &&
                               !part.EndsWith(' ') && !part.EndsWith('.') &&
                               !part.Any(c => Path.GetInvalidFileNameChars().Contains(c)) &&
                               !ReservedWindowsNames.Contains(part.Split('.')[0])))
            return false;
        return BackupRootFiles.Contains(path) || BackupDirectories.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
    }

    static string ResolveArchivePath(string root, string relative)
    {
        if (!IsAllowedPath(relative))
            throw new InvalidDataException(Loc.T("LocalBackupService.012", relative));
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        if (!fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Loc.T("LocalBackupService.012", relative));
        return fullPath;
    }

    static InstanceConfig CopyForBackup(InstanceConfig config) => new()
    {
        Name = config.Name,
        McVersion = config.McVersion,
        Loader = config.Loader,
        LoaderVersion = config.LoaderVersion,
        MaxMemoryMb = config.MaxMemoryMb,
        CreatedAt = config.CreatedAt
    };

    static bool SamePath(string first, string second)
    {
        try { return string.Equals(Path.GetFullPath(first).TrimEnd('\\', '/'), Path.GetFullPath(second).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static bool IsSameOrChild(string root, string path)
    {
        var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(path);
        return string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase) ||
               fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    sealed class BackupManifest
    {
        public int FormatVersion { get; set; } = 1;
        public DateTime CreatedAtUtc { get; set; }
        public InstanceConfig Instance { get; set; } = new();
        public List<BackupFile> Files { get; set; } = new();
    }

    sealed record BackupFile(string Path, long Length, string Sha256);
}
