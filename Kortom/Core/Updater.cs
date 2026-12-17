using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Kortom;

public record UpdateInfo(Version Version, string Tag, string Url, string Sha256, long Size, string Notes);

/// <summary>
/// Automatisch bijwerken via de releases op GitHub: hoogstens één keer per dag kijken of er een nieuwere versie is, het
/// zip-bestand ophalen, de controlesom (sha256) van GitHub nakijken, uitpakken, en install.ps1 laten installeren zodra
/// Kortom gesloten is.
/// </summary>
public static class Updater
{
    public const string Repo = "tomvercauteren77-cmd/kortom";
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Kortom-updater");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    /// <summary>Waar de laatste versie staat; KORTOM_UPDATE_URL (ook een lokaal bestand) voor tests.</summary>
    public static string FeedUrl => Environment.GetEnvironmentVariable("KORTOM_UPDATE_URL") is { Length: > 0 } u
        ? u : $"https://api.github.com/repos/{Repo}/releases/latest";

    public static string WorkDir => Path.Combine(Path.GetDirectoryName(Config.Path)!, "update");

    public static Version Current
    {
        get
        {
            var info = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return Version.TryParse(info?.Split('+')[0], out var v) ? v : new Version(0, 0);
        }
    }

    /// <summary>
    /// Kan deze Kortom zichzelf bijwerken? Alleen een geïnstalleerde versie (install.ps1 staat naast Kortom.exe), niet een
    /// versie die vanuit Visual Studio of een build-map draait.
    /// </summary>
    public static bool Installed => File.Exists(Path.Combine(AppContext.BaseDirectory, "install.ps1"));

    /// <summary>Is het tijd om te kijken (automatisch bijwerken aan en de vorige keer meer dan een dag geleden)?</summary>
    public static bool Due() =>
        Config.Bool("auto_update") &&
        (!DateTime.TryParse(Config.Str("update_checked"), out var last) || DateTime.Now - last > TimeSpan.FromHours(20));

    static async Task<string> ReadText(string url, CancellationToken ct) =>
        url.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? await Http.GetStringAsync(url, ct) : await File.ReadAllTextAsync(url, ct);

    /// <summary>De nieuwste versie, of null als die niet nieuwer is dan <paramref name="current"/> (standaard deze versie).</summary>
    public static async Task<UpdateInfo?> Check(Version? current = null, CancellationToken ct = default)
    {
        var json = JsonNode.Parse(await ReadText(FeedUrl, ct))!;
        Config.Set("update_checked", DateTime.Now.ToString("s"));
        var tag = json["tag_name"]?.ToString() ?? "";
        if (json["draft"]?.GetValue<bool>() == true || json["prerelease"]?.GetValue<bool>() == true) return null;
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) throw new InvalidOperationException("Onbekende versie: " + tag);
        var cur = current ?? Current;
        if (ver <= cur)
        {
            Log.Write($"bijwerken: {cur} is de nieuwste versie");
            return null;
        }
        var arch = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";
        var asset = (json["assets"] as JsonArray ?? [])
            .FirstOrDefault(a => a?["name"]?.ToString() is { } n && n.StartsWith("Kortom-") && n.EndsWith($"-win-{arch}.zip"));
        if (asset is null)
        {
            Log.Write($"bijwerken: versie {ver} heeft geen zip voor {arch}");
            return null;
        }
        // zonder controlesom niet installeren: zo kan een beschadigd of vervalst bestand niet binnenraken
        var digest = asset["digest"]?.ToString() ?? "";
        if (!digest.StartsWith("sha256:"))
        {
            Log.Write($"bijwerken: versie {ver} heeft geen controlesom, niet geïnstalleerd");
            return null;
        }
        var info = new UpdateInfo(ver, tag, asset["browser_download_url"]!.ToString(), digest[7..].ToLowerInvariant(),
                                  asset["size"]?.GetValue<long>() ?? 0, json["body"]?.ToString() ?? "");
        Log.Write($"bijwerken: versie {ver} beschikbaar (nu {cur})");
        return info;
    }

    /// <summary>
    /// Ophalen, controlesom nakijken en uitpakken. Geeft de map met install.ps1 terug. Een versie die al klaarstaat,
    /// wordt niet opnieuw opgehaald.
    /// </summary>
    public static async Task<string> Download(UpdateInfo u, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        Directory.CreateDirectory(WorkDir);
        var target = Path.Combine(WorkDir, $"Kortom-{u.Version}");
        var ready = Path.Combine(target, ".klaar");
        if (File.Exists(ready) && FindInstaller(target) is { } done) return done;
        // oudere downloads opruimen
        foreach (var d in Directory.GetDirectories(WorkDir)) try { Directory.Delete(d, true); } catch { }
        foreach (var f in Directory.GetFiles(WorkDir, "*.zip")) try { File.Delete(f); } catch { }

        var zip = Path.Combine(WorkDir, $"Kortom-{u.Version}.zip");
        if (u.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            using var resp = await Http.GetAsync(u.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? u.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(zip);
            var buf = new byte[81920];
            long got = 0;
            for (int n; (n = await src.ReadAsync(buf, ct)) > 0;)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                got += n;
                if (total > 0) progress?.Report((double)got / total);
            }
        }
        else File.Copy(u.Url, zip, true);

        string sha;
        await using (var s = File.OpenRead(zip)) sha = Convert.ToHexString(await SHA256.HashDataAsync(s, ct)).ToLowerInvariant();
        if (sha != u.Sha256)
        {
            File.Delete(zip);
            throw new InvalidOperationException($"Controlesom klopt niet voor versie {u.Version}: het bestand is niet geïnstalleerd.");
        }
        Directory.CreateDirectory(target);
        ZipFile.ExtractToDirectory(zip, target, true);
        File.Delete(zip);
        var installer = FindInstaller(target) ?? throw new InvalidOperationException("Geen install.ps1 in de nieuwe versie.");
        File.WriteAllText(ready, u.Version.ToString());
        Log.Write($"bijwerken: versie {u.Version} opgehaald en nagekeken ({sha[..12]}…)");
        return installer;
    }

    static string? FindInstaller(string dir) =>
        Directory.GetFiles(dir, "install.ps1", SearchOption.AllDirectories)
                 .Select(Path.GetDirectoryName).FirstOrDefault(d => File.Exists(Path.Combine(d!, "app", "Kortom.exe")));

    /// <summary>Versie die al opgehaald is en klaarstaat om te installeren (bv. na een herstart), of null.</summary>
    public static (Version Version, string Dir)? Pending()
    {
        if (!Directory.Exists(WorkDir)) return null;
        foreach (var d in Directory.GetDirectories(WorkDir, "Kortom-*"))
            if (File.Exists(Path.Combine(d, ".klaar")) && Version.TryParse(File.ReadAllText(Path.Combine(d, ".klaar")).Trim(), out var v) &&
                v > Current && FindInstaller(d) is { } inst)
                return (v, inst);
        return null;
    }

    /// <summary>
    /// install.ps1 van de nieuwe versie starten: het wacht tot deze Kortom gesloten is, installeert in dezelfde map en
    /// start Kortom opnieuw als <paramref name="restart"/>.
    /// </summary>
    public static void Launch(string installerDir, bool restart)
    {
        var args = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{Path.Combine(installerDir, "install.ps1")}\" " +
                   $"-InstallDir \"{AppContext.BaseDirectory.TrimEnd('\\')}\" -NoShortcuts -NoKey -WaitPid {Environment.ProcessId}" +
                   (restart ? " -Start" : "");
        Process.Start(new ProcessStartInfo("powershell.exe", args)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = WorkDir,
        });
        Log.Write($"bijwerken: installatie gestart{(restart ? ", daarna opnieuw starten" : " na het sluiten")}");
    }

    /// <summary>
    /// Na een geslaagde start: de vorige versie die install.ps1 als terugvaloptie liet staan (".vorige"), en resten van
    /// een mislukte poging, opruimen. Pas na een minuut aanroepen: install.ps1 kijkt de eerste 10 s of de nieuwe versie
    /// blijft draaien en zet anders de vorige terug.
    /// </summary>
    public static void CleanupPrevious()
    {
        if (!Installed) return;
        var dir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        foreach (var suffix in new[] { ".vorige", ".mislukt", ".nieuw", ".oud" })
        {
            var d = dir + suffix;
            if (!Directory.Exists(d)) continue;
            try
            {
                Directory.Delete(d, true);
                Log.Write($"bijwerken: {Path.GetFileName(d)} opgeruimd");
            }
            catch (Exception e) { Log.Write($"bijwerken: {Path.GetFileName(d)} niet opgeruimd: {e.Message}"); }
        }
    }
}
