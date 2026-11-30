using System.IO;
using System.Windows;
using NuGet.Versioning;
using NuGetCollector;

namespace RepoSync;

public partial class MainWindow
{
    // ---- Publish: push a repo's packages (latest version in the feed folder) to GitHub Packages ----------------

    void RowPublish_Click(object s, RoutedEventArgs e)
    {
        if (((FrameworkElement)s).DataContext is RepoItem r) _ = PublishRepo(r);
    }

    async Task PublishRepo(RepoItem r)
    {
        if (_busy || _feedPath == "" || !r.PublishEnabled) return;
        var token = PublishTokenBox.Password.Trim() is { Length: > 0 } w ? w : TokenBox.Password.Trim(); // separate write token if given
        var owner = ProfileName();
        if (!DryRun && (token == "" || owner == "")) { r.Status = "Publish failed: enter the GitHub profile and a write token (write:packages)"; return; }

        _busy = true;
        UpdateBtn.IsEnabled = CheckBtn.IsEnabled = false;
        r.PublishBusy = true;
        r.Status = "Working…";
        try
        {
            // The repo's library projects name the packages; the feed folder holds the built versions.
            var dir = Path.Combine(FolderBox.Text.Trim(), r.Name);
            var feedPath = _feedPath;
            var dry = DryRun;
            var all = await Task.Run(() => PackageCollector.ScanRepoAsync(dir, feedPath, new Dictionary<string, NuGetVersion>(), includeNewProjects: true));
            var ids = all.Candidates.Select(c => c.Id).Distinct().ToList();
            if (ids.Count == 0) { r.Status = "OK — no library projects to publish"; return; }

            var results = await Task.Run(() => PackageCollector.PublishAsync(ids, feedPath, owner, token, dry));
            var failed = results.FirstOrDefault(x => x.Status.StartsWith("Failed"));
            var would = results.Where(x => x.Status == "Would publish").ToList();
            var pushed = results.Where(x => x.Status == "Published").ToList();
            var skipped = results.Where(x => x.Status == "Already published").ToList();
            r.Status = failed != null ? $"Publish failed: {failed.Id} {failed.Version}: {failed.Status}"
                : would.Count > 0 ? $"OK — dry run, would publish {string.Join(", ", would.Select(x => $"{x.Id} {x.Version}"))}"
                : pushed.Count > 0 ? $"OK — published {string.Join(", ", pushed.Select(x => $"{x.Id} {x.Version}"))}"
                : $"OK — already on GitHub Packages: {string.Join(", ", skipped.Select(x => $"{x.Id} {x.Version}"))}";
        }
        catch (Exception ex) { r.Status = "Publish failed: " + ex.Message.Replace(token, "***"); }
        finally
        {
            r.PublishBusy = false;
            UpdateBtn.IsEnabled = CheckBtn.IsEnabled = true;
            _busy = false;
            SaveSettings();
        }
    }
}
