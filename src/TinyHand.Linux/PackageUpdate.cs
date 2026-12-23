using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace TinyHand;

/// <summary>
/// Updates for the downloads Velopack doesn't handle: the Arch package and the tar.gz. The feed's
/// packages.linux.json names the newest version, and where each file is with its size and SHA-256.
/// scripts/pack-linux.sh and the PKGBUILD leave a file called "package" next to the program that says
/// which of them this copy came from.
/// </summary>
internal sealed class PackageUpdate
{
    public const string Pacman = "pacman", Tar = "tar.gz";

    /// <summary>Read at start: installing replaces the running program, and its path then ends in "(deleted)".</summary>
    private static readonly string? Program = Environment.ProcessPath;

    /// <summary>How this copy was installed; null when it isn't one that can update itself this way.</summary>
    public static string? Kind { get; } = FindKind();

    public required string Version { get; init; }
    public required Uri Url { get; init; }
    public required string Sha256 { get; init; }
    public required long Size { get; init; }

    private static string Folder => Path.Combine(Paths.LocalData, "updates");
    private string FilePath => Path.Combine(Folder, $"tinyhand-{Version}.{(Kind == Pacman ? "pkg.tar.zst" : "tar.gz")}");

    /// <summary>What to type when the desktop can't ask for the password.</summary>
    public string Command => $"sudo pacman -U '{FilePath}'";

    private static string? FindKind()
    {
        try
        {
            var kind = File.ReadAllText(Path.Combine(Paths.AppDir, "package")).Trim();
            if (kind == Tar)
            {
                // Unpacked somewhere only root can write: nothing to do from here.
                var probe = Path.Combine(Paths.AppDir, ".update-test");
                File.WriteAllText(probe, "");
                File.Delete(probe);
            }
            return kind is Pacman or Tar ? kind : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static HttpClient Client()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TinyHand/" + AppController.Version);
        return http;
    }

    /// <summary>The newest version, or null when this one is.</summary>
    public static async Task<PackageUpdate?> Find(string feed)
    {
        using var http = Client();
        var list = new Uri(feed.TrimEnd('/') + "/packages.linux.json");
        using var json = JsonDocument.Parse(await http.GetStringAsync(list));
        var version = json.RootElement.GetProperty("version").GetString()!;
        if (System.Version.Parse(version) <= System.Version.Parse(AppController.Version))
        {
            return null;
        }
        var file = json.RootElement.GetProperty(Kind!);
        return new PackageUpdate
        {
            Version = version,
            Url = new Uri(list, file.GetProperty("url").GetString()!),
            Sha256 = file.GetProperty("sha256").GetString()!,
            Size = file.GetProperty("size").GetInt64(),
        };
    }

    /// <summary>Downloads the update, unless an earlier run already did.</summary>
    public async Task Download(Action<int> progress)
    {
        if (await IsIntact())
        {
            return;
        }
        if (Directory.Exists(Folder))
        {
            Directory.Delete(Folder, recursive: true);
        }
        Directory.CreateDirectory(Folder);
        using var http = Client();
        using (var response = await http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var from = await response.Content.ReadAsStreamAsync();
            await using var to = File.Create(FilePath);
            var buffer = new byte[128 * 1024];
            long done = 0;
            int shown = 0;
            for (int n; (n = await from.ReadAsync(buffer)) > 0;)
            {
                await to.WriteAsync(buffer.AsMemory(0, n));
                done += n;
                if (done > Size)
                {
                    throw new InvalidDataException("the download is larger than announced");
                }
                int percent = (int)(done * 100 / Size);
                if (percent != shown)
                {
                    progress(shown = percent);
                }
            }
        }
        if (!await IsIntact())
        {
            File.Delete(FilePath);
            throw new InvalidDataException("the download doesn't match its checksum");
        }
    }

    private async Task<bool> IsIntact()
    {
        if (!File.Exists(FilePath) || new FileInfo(FilePath).Length != Size)
        {
            return false;
        }
        await using var file = File.OpenRead(FilePath);
        return Convert.ToHexString(await SHA256.HashDataAsync(file)).Equals(Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public enum Outcome
    {
        Installed,
        /// <summary>The password question was closed.</summary>
        Cancelled,
        /// <summary>Nothing here can ask for the password, or pacman refused.</summary>
        Failed,
    }

    /// <summary>Puts the new version in place of this one, which keeps running from the old files until it quits.</summary>
    public async Task<Outcome> Install()
    {
        // It may have been sitting there since an earlier run.
        if (!await IsIntact())
        {
            throw new InvalidDataException("the downloaded update changed");
        }
        if (Kind == Tar)
        {
            await Task.Run(Unpack);
        }
        else
        {
            using var pacman = Process.Start(new ProcessStartInfo("pkexec", new[] { "/usr/bin/pacman", "-U", "--noconfirm", FilePath })
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            pacman.StandardInput.Close();
            var output = pacman.StandardOutput.ReadToEndAsync();
            var errors = pacman.StandardError.ReadToEndAsync();
            await pacman.WaitForExitAsync();
            if (pacman.ExitCode != 0)
            {
                Log.Write($"pacman ended with {pacman.ExitCode}: {(await errors).Trim()} {(await output).Trim()}");
                return pacman.ExitCode == 126 ? Outcome.Cancelled : Outcome.Failed;
            }
        }
        Log.Write($"update {Version} installed");
        Directory.Delete(Folder, recursive: true);
        return Outcome.Installed;
    }

    /// <summary>
    /// Unpacks next to the installed files first, so a full disk changes nothing, then moves each file over
    /// the old one, the program itself last. Anything else in the folder stays.
    /// </summary>
    private void Unpack()
    {
        var stage = Path.Combine(Paths.AppDir, ".update");
        if (Directory.Exists(stage))
        {
            Directory.Delete(stage, recursive: true);
        }
        Directory.CreateDirectory(stage);
        try
        {
            using (var file = File.OpenRead(FilePath))
            using (var gzip = new GZipStream(file, CompressionMode.Decompress))
            {
                TarFile.ExtractToDirectory(gzip, stage, overwriteFiles: false);
            }
            var root = Path.Combine(stage, "tinyhand");
            var program = Path.Combine(root, "tinyhand");
            if (!File.Exists(program))
            {
                throw new InvalidDataException("the update has no program in it");
            }
            foreach (var path in Directory.GetFiles(root, "*", SearchOption.AllDirectories).Where(p => p != program).Append(program))
            {
                var target = Path.Combine(Paths.AppDir, Path.GetRelativePath(root, path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(path, target, overwrite: true);
            }
        }
        finally
        {
            Directory.Delete(stage, recursive: true);
        }
    }

    /// <summary>Starts the new version as soon as this one is gone.</summary>
    public static void StartAfterExit()
    {
        const string wait = "i=0; while kill -0 \"$1\" 2>/dev/null && [ $i -lt 100 ]; do sleep 0.1; i=$((i+1)); done; exec \"$2\"";
        Process.Start(new ProcessStartInfo("/bin/sh", new[] { "-c", wait, "sh", Environment.ProcessId.ToString(), Program! }));
    }
}
