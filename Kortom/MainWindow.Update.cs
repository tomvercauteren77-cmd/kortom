using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Kortom;

/// <summary>
/// Automatisch bijwerken: bij de start (hoogstens één keer per dag) een nieuwe versie zoeken en ophalen. Ze wordt
/// geïnstalleerd als Kortom sluit, of meteen met de knop "Bijwerken en herstarten".
/// </summary>
public sealed partial class MainWindow
{
    string? _updateDir;
    Version? _updateVersion;

    /// <summary><paramref name="report"/>: meldingen daarheen (instellingenvenster) in plaats van in een dialoogvenster.</summary>
    async Task CheckForUpdate(bool manual = false, Action<string>? report = null)
    {
        if (!Updater.Installed)
        {
            if (manual) await Tell("Deze Kortom draait niet uit de geïnstalleerde map en kan zichzelf niet bijwerken.");
            return;
        }
        async Task Tell(string msg) { if (report != null) report(msg); else await Info("Bijwerken", msg); }
        try
        {
            if (!manual && Updater.Pending() is { } p)
            {
                ShowUpdateReady(p.Version, p.Dir);
                return;
            }
            if (!manual && !Updater.Due()) return;
            if (manual) report?.Invoke("Zoeken naar een nieuwe versie…");
            var info = await Task.Run(() => Updater.Check());
            if (info is null)
            {
                if (manual) await Tell($"Je hebt de nieuwste versie van Kortom ({Updater.Current.ToString(3)}).");
                return;
            }
            SetStatus($"Kortom {info.Version.ToString(3)} ophalen…");
            report?.Invoke($"Kortom {info.Version.ToString(3)} ophalen…");
            var dir = await Task.Run(() => Updater.Download(info));
            ShowUpdateReady(info.Version, dir);
            SetStatus($"✓ Kortom {info.Version.ToString(3)} staat klaar");
            report?.Invoke($"✓ Kortom {info.Version.ToString(3)} staat klaar: wordt geïnstalleerd als je Kortom sluit.");
        }
        catch (Exception ex)
        {
            Log.Write("bijwerken: " + ex.Message);
            if (manual) await Tell("Zoeken naar een nieuwe versie lukte niet:\n" + ex.Message);
        }
    }

    void ShowUpdateReady(Version v, string dir)
    {
        _updateDir = dir;
        _updateVersion = v;
        var now = new Button { Content = "Bijwerken en herstarten" };
        now.Click += async (_, _) => await InstallUpdateNow();
        UpdateBar.Title = $"Kortom {v.ToString(3)} is klaar";
        UpdateBar.Message = "De nieuwe versie wordt geïnstalleerd als je Kortom sluit.";
        UpdateBar.ActionButton = now;
        UpdateBar.IsOpen = true;
    }

    async Task InstallUpdateNow()
    {
        if (_updateDir is null) return;
        if (_recording)
        {
            await Info("Bijwerken", "Er loopt nog een opname. Sluit eerst de les af; de nieuwe versie wordt anders geïnstalleerd als je Kortom sluit.");
            return;
        }
        if (_lesson is { Busy: true } &&
            !await Ask("Bijwerken", "De les wordt nog verwerkt. Toch nu herstarten? De verwerking gaat daarna verder als je de les opnieuw opent.",
                       "Herstarten", "Later"))
            return;
        _restartAfterUpdate = true;
        Close();
    }

    bool _restartAfterUpdate;

    /// <summary>Bij het sluiten: een opgehaalde versie laten installeren (na het sluiten, en eventueel opnieuw starten).</summary>
    void InstallUpdateOnClose()
    {
        if (_updateDir is null) return;
        try { Updater.Launch(_updateDir, _restartAfterUpdate); }
        catch (Exception ex) { Log.Write("bijwerken: installatie starten mislukt: " + ex.Message); }
    }
}
