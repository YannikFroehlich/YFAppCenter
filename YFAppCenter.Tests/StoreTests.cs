using System.Diagnostics;
using System.IO;
using System.Net.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace YFAppCenter.Tests;

[TestClass]
public sealed class StoreTests
{
    private const string Hash = "46583820c8d399a80d45571952374939f05219dd2a409f8a121fcf85c7fec6b7";

    private static string Catalog(string repo = "YannikFroehlich/YFRemote.Server", string url = "https://github.com/YannikFroehlich/YFRemote.Server/releases/download/v2.74.2/YFRemote-win-Setup-2.74.2.exe",
        string name = "YFRemote-win-Setup-2.74.2.exe", string sha = Hash, string key = "YFRemote") =>
        $$$"""{"{{{repo}}}": {"version": "2.74.2", "name": "{{{name}}}", "size": 1, "url": "{{{url}}}", "sha256": "{{{sha}}}", "key": "{{{key}}}"}}""";

    [TestMethod]
    public void Accepts_a_release_installer_of_an_own_repo()
    {
        var entry = Store.Parse(Catalog())["YannikFroehlich/YFRemote.Server"];
        Assert.AreEqual("2.74.2", entry.Version);
        Assert.AreEqual("YFRemote", entry.Key);
    }

    [TestMethod]
    public void Accepts_a_develop_prerelease_installer_with_separate_pack_id()
    {
        var json = Catalog(
            url: "https://github.com/YannikFroehlich/YFRemote.Server/releases/download/develop/YFRemoteDev-win-Setup-2.74.2-dev.123.exe",
            name: "YFRemoteDev-win-Setup-2.74.2-dev.123.exe",
            key: "YFRemoteDev");
        var entry = Store.Parse(json)["YannikFroehlich/YFRemote.Server"];
        Assert.AreEqual("YFRemoteDev", entry.Key);
        Assert.AreEqual("YFRemoteDev-win-Setup-2.74.2-dev.123.exe", entry.Name);
    }

    [TestMethod]
    [DataRow("Someone/YFRemote.Server", "https://github.com/Someone/YFRemote.Server/releases/download/v1/YFRemote-win-Setup-2.74.2.exe", "YFRemote-win-Setup-2.74.2.exe", Hash, "YFRemote")]
    [DataRow("YannikFroehlich/YFRemote.Server", "https://evil.example/YFRemote-win-Setup-2.74.2.exe", "YFRemote-win-Setup-2.74.2.exe", Hash, "YFRemote")]
    [DataRow("YannikFroehlich/YFRemote.Server", "https://github.com/YannikFroehlich/Other/releases/download/v1/YFRemote-win-Setup-2.74.2.exe", "YFRemote-win-Setup-2.74.2.exe", Hash, "YFRemote")]
    [DataRow("YannikFroehlich/YFRemote.Server", "https://github.com/YannikFroehlich/YFRemote.Server/releases/download/../YFRemote-win-Setup-2.74.2.exe", "YFRemote-win-Setup-2.74.2.exe", Hash, "YFRemote")]
    [DataRow("YannikFroehlich/..", "https://github.com/YannikFroehlich/../releases/download/v1/x.exe", "x.exe", Hash, "YFRemote")]
    [DataRow("YannikFroehlich/YFRemote.Server", "https://github.com/YannikFroehlich/YFRemote.Server/releases/download/v1/setup.msi", "setup.msi", Hash, "YFRemote")]
    [DataRow("YannikFroehlich/YFRemote.Server", "https://github.com/YannikFroehlich/YFRemote.Server/releases/download/v1/YFRemote-win-Setup-2.74.2.exe", "YFRemote-win-Setup-2.74.2.exe", "", "YFRemote")]
    [DataRow("YannikFroehlich/YFRemote.Server", "https://github.com/YannikFroehlich/YFRemote.Server/releases/download/v1/YFRemote-win-Setup-2.74.2.exe", "YFRemote-win-Setup-2.74.2.exe", Hash, @"..\\Run")]
    public void Drops_entries_that_are_not_an_own_release_installer(string repo, string url, string name, string sha, string key) =>
        Assert.IsEmpty(Store.Parse(Catalog(repo, url, name, sha, key)));

    [TestMethod]
    public void Pictures_come_from_the_store_page_or_any_https_address()
    {
        Assert.AreEqual("https://apps.yfserver.de/icons/x.png", Store.Resolve("icons/x.png")?.AbsoluteUri);
        Assert.AreEqual("https://yfserver.de/screens/x.webp", Store.Resolve("https://yfserver.de/screens/x.webp")?.AbsoluteUri);
        Assert.IsNull(Store.Resolve("http://yfserver.de/x.png"));
        Assert.IsNull(Store.Resolve("file:///C:/Windows/win.ini"));
        Assert.IsNull(Store.Resolve(null));
    }

    [TestMethod]
    public void Reads_the_texts_of_the_store_page_without_the_app_itself()
    {
        var apps = Store.ParseApps("""
            [{"id": "a", "repo": "YannikFroehlich/YFMirror", "name": "YFMirror", "summary": "Text", "link": "https://yfserver.de/", "game": true, "shots": [["a.webp", "b.webp", "Bild"]]},
             {"id": "b", "repo": "YannikFroehlich/YFRemote.Server", "catalogKey": "private:YannikFroehlich/YFRemote.Server", "private": true, "name": "Dev", "summary": "Text"},
             {"id": "c", "repo": "YannikFroehlich/YFAppCenter", "name": "YFAppCenter", "summary": "Text"},
             {"id": "d", "repo": "YannikFroehlich/Ohne-Name", "summary": "Text"}, null]
            """);
        Assert.HasCount(2, apps);
        Assert.IsTrue(apps[0].Game);
        Assert.AreEqual("Bild", apps[0].Shots![0][2]);
        Assert.AreEqual("private:YannikFroehlich/YFRemote.Server", apps[1].CatalogKey);
    }

    [TestMethod]
    public void Version_comes_from_velopacks_sq_version()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.IsNull(Store.ReadVelopackVersion(dir));
            Directory.CreateDirectory(Path.Combine(dir, "current"));
            File.WriteAllText(Path.Combine(dir, "current", "sq.version"),
                """<?xml version="1.0" encoding="utf-8"?><package xmlns="http://schemas.microsoft.com/packaging/2010/07/nuspec.xsd"><metadata><id>YFRemote</id><version>2.74.2</version></metadata></package>""");
            Assert.AreEqual("2.74.2", Store.ReadVelopackVersion(dir));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    [DataRow("2.90.0", "2.74.2", true)]
    [DataRow("2.10.0", "2.9.0", true)]
    [DataRow("2.74.2-dev.124", "2.74.2-dev.23", true)]
    [DataRow("2.74.2", "2.74.2-dev.5", true)]
    [DataRow("2.74.2", "2.74.2", false)]
    [DataRow("2.74.1", "2.74.2", false)]
    [DataRow("2.74.2", null, false)]
    [DataRow("2.74.2", "unbekannt", false)]
    [DataRow("5.1-custom.5", "5.1-custom.4", true)]
    [DataRow("5.1-custom.10", "5.1-custom.9", true)]
    [DataRow("5.1-custom.5", "5.1-custom.5", false)]
    public void Finds_updates_of_installed_programs_only(string version, string? installed, bool update)
    {
        var item = Item(version);
        item.SetInstalled(installed, machine: false);
        Assert.AreEqual(update ? StoreState.Update : installed is null ? StoreState.Available : StoreState.Installed, item.State);
        // Für alle Benutzer installiert: der Store kann es nicht aktualisieren und bietet es auch nicht an.
        item.SetInstalled(installed, machine: true);
        Assert.AreNotEqual(StoreState.Update, item.State);
    }

    private static StoreItem Item(string version = "2.74.2") => new(
        new Store.AppInfo("YannikFroehlich/YFRemote.Server", "YFRemote", "Text", null, null, "#6366f1", null, null, false, false, false, null),
        Store.Parse(Catalog()).Values.Single() with { Version = version });

    [TestMethod]
    public void A_download_can_be_cancelled_until_the_installer_runs()
    {
        var item = Item();
        var cancel = item.Begin();
        item.Report(0.42);
        Assert.AreEqual("Lädt … 42 %", item.Status);
        // Ein neuer Katalog darf den laufenden Download nicht zurücksetzen.
        item.SetCatalog(item.Info, item.Entry with { Version = "2.75.0" });
        Assert.AreEqual(StoreState.Downloading, item.State);
        item.Cancel();
        Assert.IsTrue(cancel.IsCancellationRequested);
        item.End(null);
        Assert.AreEqual(StoreState.Available, item.State);

        cancel = item.Begin();
        item.BeginInstall();
        item.Cancel();
        Assert.IsFalse(cancel.IsCancellationRequested);
        item.End("Keine Verbindung");
        Assert.AreEqual("Keine Verbindung", item.Status);
        Assert.IsTrue(item.IsOffer);
    }

    [TestMethod]
    public async Task Private_programs_need_the_saved_login()
    {
        var login = Store.ProtectLogin("yannik", "geheim:ä");
        Assert.DoesNotContain("geheim", login);
        var server = new PrivateServer();
        Assert.IsTrue(await Store.IsValidLoginAsync(new HttpClient(server), login));
        Assert.IsFalse(await Store.IsValidLoginAsync(new HttpClient(server), Store.ProtectLogin("yannik", "falsch")));
        Assert.HasCount(2, await Store.LoadCatalogAsync(new HttpClient(server), login));
        Assert.HasCount(1, await Store.LoadCatalogAsync(new HttpClient(server)));
        // Von einem anderen PC übernommene Einstellungen: wie nicht angemeldet.
        Assert.HasCount(1, await Store.LoadCatalogAsync(new HttpClient(server), "bm9wZQ=="));
    }

    private sealed class PrivateServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            var allowed = !request.RequestUri!.AbsolutePath.StartsWith("/private/", StringComparison.Ordinal)
                || request.Headers.Authorization?.Parameter == Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("yannik:geheim:ä"));
            return Task.FromResult(new HttpResponseMessage(allowed ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.Unauthorized) { Content = new StringContent(Catalog()) });
        }
    }

    [TestMethod]
    public void Hash_check_compares_the_file_content()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "abc");
            Assert.IsTrue(Store.HashMatches(path, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"));
            Assert.IsFalse(Store.HashMatches(path, Hash));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void Path_matching_only_matches_executables_inside_install_directory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "YFRemote");
        Assert.IsTrue(Store.IsPathInDirectory(Path.Combine(dir, "current", "YFRemote.exe"), dir));
        Assert.IsTrue(Store.IsPathInDirectory(Path.Combine(dir, "YFRemote.exe"), dir + Path.DirectorySeparatorChar));
        Assert.IsFalse(Store.IsPathInDirectory(Path.Combine(Path.GetTempPath(), "YFRemote2", "YFRemote.exe"), dir));
        Assert.IsFalse(Store.IsPathInDirectory(null, dir));
        Assert.IsFalse(Store.IsPathInDirectory("", dir));
    }

    [TestMethod]
    public void Closing_ends_a_program_that_is_started_again_meanwhile()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        var exe = Path.Combine(dir, "ping.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);
        // cmd liegt außerhalb des Ordners und startet das Programm nach dem Beenden noch einmal.
        var run = $"\"{exe}\" -n 60 127.0.0.1";
        using var outer = Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{run} & {run}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            Assert.IsTrue(SpinWait.SpinUntil(() => Store.ProcessesInDirectory(dir).Count > 0, 5000), "Programm läuft nicht");
            Store.CloseProcessesInDirectory(dir);
            Assert.IsEmpty(Store.ProcessesInDirectory(dir));
            // Frei für den Installer: ersetzbar.
            File.WriteAllText(exe, "neu");
        }
        finally
        {
            if (!outer.HasExited)
            {
                outer.Kill(entireProcessTree: true);
                outer.WaitForExit();
            }

            Directory.Delete(dir, true);
        }
    }

    [TestMethod]
    public async Task Download_starts_again_when_the_connection_stalls()
    {
        var server = new StallingServer();
        var entry = Store.Parse(Catalog()).Values.Single() with
        {
            Name = $"{Guid.NewGuid():N}.exe",
            Sha256 = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
        };
        var path = await Store.DownloadAsync(new HttpClient(server), entry, new Progress<double>(), stall: TimeSpan.FromMilliseconds(200));
        try
        {
            Assert.AreEqual(2, server.Requests);
            Assert.AreEqual("abc", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>Die erste Antwort bleibt nach den Kopfzeilen stehen, die zweite liefert „abc“.</summary>
    private sealed class StallingServer : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(new HttpResponseMessage
            {
                Content = Requests++ == 0 ? new StreamContent(new System.IO.Pipelines.Pipe().Reader.AsStream()) : new StringContent("abc"),
            });
    }
}
