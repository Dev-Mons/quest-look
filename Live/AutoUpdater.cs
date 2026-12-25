using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QuestLook.Live;

internal sealed record AppRelease(Version Version, Uri Page, Uri Zip, string? Hash, Uri? Checksum);

internal static class AutoUpdater
{
    const string Latest = "https://api.github.com/repos/Dev-Mons/quest-look/releases/latest";
    const string Exe = "QuestLook.Live.exe";
    static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        DefaultRequestHeaders = { { "User-Agent", "QuestLook.Live" } },
        MaxResponseContentBufferSize = 4 * 1024 * 1024
    };

    public static readonly Version Current = ParseVersion(typeof(AutoUpdater).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion)
        ?? throw new InvalidDataException("앱 버전을 확인할 수 없습니다.");

    public static Version? ParseVersion(string tag)
    {
        var match = Regex.Match(tag, @"\Av?((?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z");
        return match.Success && Version.TryParse(match.Groups[1].Value, out var version) ? version : null;
    }

    internal static Uri Trusted(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
            !(uri.IdnHost == "github.com" || uri.IdnHost.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("허용되지 않은 GitHub 다운로드 주소입니다.");
        return uri;
    }

    static string HashValue(string value)
    {
        if (!Regex.IsMatch(value, @"\A[0-9a-fA-F]{64}\z"))
            throw new InvalidDataException("SHA-256 형식이 잘못되었습니다.");
        return value;
    }

    internal static AppRelease? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var version = ParseVersion(root.GetProperty("tag_name").GetString()!);
        if (version == null) return null;
        var assets = root.GetProperty("assets").EnumerateArray().ToArray();
        static string Name(JsonElement item) => item.GetProperty("name").GetString()!;
        static Uri Url(JsonElement item) => Trusted(item.GetProperty("browser_download_url").GetString()!);
        var zips = assets.Where(a => Name(a).EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToArray();
        var zip = zips.FirstOrDefault(a => Name(a).Equals("QuestLook.zip", StringComparison.OrdinalIgnoreCase));
        if (zip.ValueKind == JsonValueKind.Undefined)
        {
            if (zips.Length != 1) throw new InvalidDataException("릴리스에서 QuestLook.zip을 찾을 수 없습니다.");
            zip = zips[0];
        }
        string? digest = zip.TryGetProperty("digest", out var d) ? d.GetString() : null;
        string? hash = digest?.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) == true
            ? HashValue(digest[7..]) : null;
        var checksum = assets.FirstOrDefault(a => Name(a).Equals(Name(zip) + ".sha256", StringComparison.OrdinalIgnoreCase)
            || Name(a).Equals(Path.ChangeExtension(Name(zip), ".sha256"), StringComparison.OrdinalIgnoreCase));
        return new(version, Trusted(root.GetProperty("html_url").GetString()!), Url(zip), hash,
            checksum.ValueKind == JsonValueKind.Undefined ? null : Url(checksum));
    }

    public static async Task<AppRelease?> CheckAsync(CancellationToken token, HttpClient? client = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var response = await (client ?? Client).GetAsync(Latest, timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return ParseRelease(await response.Content.ReadAsStringAsync(timeout.Token));
    }

    internal static async Task Download(HttpClient client, Uri uri, Stream output, long limit, CancellationToken token)
    {
        byte[] buffer = new byte[81920];
        for (int i = 0; i <= 5; i++)
        {
            using var response = await client.GetAsync(Trusted(uri.AbsoluteUri), HttpCompletionOption.ResponseHeadersRead, token);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is Uri next)
            {
                uri = new Uri(uri, next);
                continue;
            }
            response.EnsureSuccessStatusCode();
            using var input = await response.Content.ReadAsStreamAsync(token);
            int count;
            while ((count = await input.ReadAsync(buffer, token)) > 0)
            {
                if ((limit -= count) < 0) throw new InvalidDataException("업데이트 파일이 너무 큽니다.");
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            }
            return;
        }
        throw new InvalidDataException("다운로드 주소 이동 횟수를 초과했습니다.");
    }

    public static async Task<string> PrepareAsync(AppRelease release, string temp, CancellationToken token, HttpClient? client = null)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        string? hash = release.Hash;
        if (hash == null && release.Checksum != null)
        {
            using var text = new MemoryStream();
            await Download(client ?? Client, release.Checksum, text, 4096, timeout.Token);
            text.Position = 0;
            using var reader = new StreamReader(text);
            hash = HashValue((await reader.ReadToEndAsync(timeout.Token)).Trim().Split((char[]?)null)[0]);
        }
        var zip = Path.Combine(temp, "download.zip");
        await using (var output = File.Create(zip))
            await Download(client ?? Client, release.Zip, output, 512L << 20, timeout.Token);
        return Stage(zip, temp, hash, timeout.Token);
    }

    internal static void CopyEntry(Stream input, Stream output, byte[] buffer, ref long remaining, CancellationToken token)
    {
        int count;
        while ((count = input.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            if (count > remaining) throw new InvalidDataException("압축 해제 용량을 초과했습니다.");
            remaining -= count;
            output.Write(buffer, 0, count);
        }
    }

    internal static string Stage(string zip, string temp, string? hash, CancellationToken token = default)
    {
        using var file = File.OpenRead(zip);
        if (hash != null && !Convert.ToHexString(SHA256.HashData(file)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SHA-256 검증 실패로 설치를 중단했습니다.");
        file.Position = 0;
        using var archive = new ZipArchive(file);
        var root = Directory.CreateDirectory(Path.Combine(temp, Guid.NewGuid().ToString("N"))).FullName;
        long remaining = 1L << 30;
        var buffer = new byte[81920];
        if (archive.Entries.Count > 10000) throw new InvalidDataException("압축 파일 항목이 너무 많습니다.");
        foreach (var entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName.Replace('\\', '/');
            if (Path.IsPathRooted(name) || name.Contains(':') ||
                name.TrimEnd('/').Split('/').Any(x => x.Length == 0 || x.EndsWith('.') || x.EndsWith(' ')))
                throw new InvalidDataException("압축 파일에 허용되지 않은 경로가 있습니다.");
            var path = Path.GetFullPath(name, root);
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("압축 해제 범위를 벗어난 경로입니다.");
            if (entry.Length < 0 || entry.Length > remaining) throw new InvalidDataException("압축 해제 용량을 초과했습니다.");
            if (name.EndsWith('/')) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            long before = remaining;
            CopyEntry(input, output, buffer, ref remaining, token);
            if (before - remaining != entry.Length) throw new InvalidDataException("압축 파일 크기가 일치하지 않습니다.");
        }
        if (File.Exists(Path.Combine(root, Exe))) return root;
        var nested = Path.Combine(root, "QuestLook");
        if (File.Exists(Path.Combine(nested, Exe)) && Directory.GetFileSystemEntries(root).Length == 1) return nested;
        throw new InvalidDataException("패키지에 QuestLook.Live.exe가 없습니다.");
    }

    public static void CheckInstallFolder(string install)
    {
        using var probe = new FileStream(Path.Combine(install, Path.GetRandomFileName()), FileMode.CreateNew,
            FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    public static Process Launch(string temp, string stage, string install, int pid, bool redirectErrors = false)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory,
            RedirectStandardError = redirectErrors,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-Command", ReplaceScript }
        };
        // Paths are data, never interpolated into PowerShell source.
        if (redirectErrors) start.Environment["QL_TEST_ERRORS"] = "1";
        else start.Environment.Remove("QL_TEST_ERRORS");
        start.Environment["QL_TEMP"] = temp;
        start.Environment["QL_STAGE"] = stage;
        start.Environment["QL_INSTALL"] = install;
        start.Environment["QL_PID"] = pid.ToString();
        return Process.Start(start) ?? throw new IOException("업데이트 도우미를 시작할 수 없습니다.");
    }

    // The backup lives on the installation volume so each file replacement is atomic.
    const string ReplaceScript = """
        $ErrorActionPreference = 'Stop'
        $root = $env:QL_INSTALL
        $backup = [IO.Path]::Combine($root, [IO.Path]::GetRandomFileName())
        $changes = [Collections.Generic.Stack[object]]::new()
        $failed = $false
        $keep = $false
        try {
            $parent = Get-Process -Id ([int]$env:QL_PID) -ErrorAction SilentlyContinue
            if ($parent -and !$parent.WaitForExit(60000)) { throw '앱 종료 대기 시간 초과' }
            [void][IO.Directory]::CreateDirectory($backup)
            foreach ($src in [IO.Directory]::GetFiles($env:QL_STAGE, '*', [IO.SearchOption]::AllDirectories)) {
                $relative = $src.Substring($env:QL_STAGE.Length + 1)
                $dest = $root
                foreach ($part in $relative.Split('\')) {
                    $dest = [IO.Path]::Combine($dest, $part)
                    if (([IO.Directory]::Exists($dest) -or [IO.File]::Exists($dest)) -and
                        ([IO.File]::GetAttributes($dest) -band [IO.FileAttributes]::ReparsePoint)) {
                        throw '설치 경로에 링크가 있습니다.'
                    }
                }
                [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
                $pending = [IO.Path]::Combine($backup, 'pending')
                [IO.File]::Copy($src, $pending)
                $old = $null
                if ([IO.File]::Exists($dest)) {
                    $old = [IO.Path]::Combine($backup, $changes.Count.ToString())
                }
                for ($attempt = 1; ; $attempt++) {
                    try {
                        if ($old) { [IO.File]::Replace($pending, $dest, $old) }
                        else { [IO.File]::Move($pending, $dest) }
                        break
                    } catch [IO.IOException], [UnauthorizedAccessException] {
                        if ($attempt -ge 5) { throw }
                        Start-Sleep -Milliseconds 150
                    }
                }
                $changes.Push(@{ dest = $dest; old = $old })
            }
            Start-Process -FilePath ([IO.Path]::Combine($root, 'QuestLook.Live.exe')) -WorkingDirectory $root
        } catch {
            $failed = $true
            $reason = $_.Exception.Message
            foreach ($change in $changes) {
                try {
                    if ($change.old) { [IO.File]::Copy($change.old, $change.dest, $true) }
                    else { [IO.File]::Delete($change.dest) }
                } catch { $keep = $true }
            }
            if ($keep) { $reason += ' 복구용 백업 위치: ' + $backup }
            if ($env:QL_TEST_ERRORS) { [Console]::Error.WriteLine($reason) }
            else {
                Add-Type -AssemblyName PresentationFramework
                [void][Windows.MessageBox]::Show(('설치 실패. 폴더 권한과 실행 중인 앱을 확인하세요. ' + $reason), 'Quest Look')
            }
        } finally {
            if (!$keep) { Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue }
            Remove-Item -LiteralPath $env:QL_TEMP -Recurse -Force -ErrorAction SilentlyContinue
        }
        if ($failed) { exit 1 }
        """;
}
