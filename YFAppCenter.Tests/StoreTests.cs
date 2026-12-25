using System.IO;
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
    public void Only_the_store_page_itself_counts_as_store()
    {
        Assert.IsTrue(Store.IsStorePage("https://apps.yfserver.de/#/x"));
        Assert.IsFalse(Store.IsStorePage("http://apps.yfserver.de/"));
        Assert.IsFalse(Store.IsStorePage("https://apps.yfserver.de.evil.example/"));
        Assert.IsFalse(Store.IsStorePage("https://yfserver.de/"));
        Assert.IsFalse(Store.IsStorePage(null));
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
    public void Finds_updates_of_installed_programs_only(string version, string? installed, bool update)
    {
        var entry = Store.Parse(Catalog()).Values.Single() with { Version = version };
        Assert.HasCount(update ? 1 : 0, Store.FindUpdates([entry], _ => installed));
        Assert.IsEmpty(Store.FindUpdates([entry with { Repo = Store.OwnRepo }], _ => installed));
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
}
