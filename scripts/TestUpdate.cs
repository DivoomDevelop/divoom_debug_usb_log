using System;
using System.IO;
using System.Web.Script.Serialization;
using DivoomUsbLog;

class TestUpdate
{
    static void Require(bool ok) { if (!ok) throw new Exception("Updater test failed"); }
    static void Main(string[] args)
    {
        string name = "Divoom-USB-Log-1.10.0-win-x64-setup.exe";
        string digest = "sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
        var asset = new Asset {
            name = name, size = 3, state = "uploaded", digest = digest,
            browser_download_url = "https://github.com/" + Updates.Repo + "/releases/download/v1.10.0/" + name
        };
        var r = new Release { draft = false, published_at = "test", prerelease = true,
            tag_name = "v1.10.0", assets = new[] { asset } };
        var json = new JavaScriptSerializer().Serialize(new[] { r });
        var old = new Version("1.9.0");
        Require(Updates.Select(json, old).Preview);
        Require(Updates.Select(json, new Version("1.10.0")) == null);
        foreach (string bad in new[] { json.Replace("github.com","example.org"), json.Replace("win-x64-setup.exe","mac-x64.dmg"),
            json.Replace(digest,""), json.Replace("\"draft\":false","\"draft\":true") })
            Require(Updates.Select(bad, old) == null);
        Updates.Verify(new MemoryStream(new byte[]{97,98,99}),asset);
        foreach (var bytes in new[] {new byte[]{97,98},new byte[]{97,98,100}}) {
            try { Updates.Verify(new MemoryStream(bytes),asset); Require(false); }
            catch(InvalidDataException) {}
        }
        Console.WriteLine("PASS upgrade, no downgrade, prerelease, host, platform, digest, size, draft");
        if (args.Length == 1 && args[0] == "--online") {
            Asset published;
            try { published = Updates.Query(new Version("0.0.0")).GetAwaiter().GetResult(); }
            catch (Exception ex) {
                Console.Error.WriteLine(ex.GetBaseException().Message);
                Environment.ExitCode = 1;
                return;
            }
            Console.WriteLine("GitHub release: " + (published == null ? "none" : published.name));
            if (published != null) {
                var path = Updates.Download(published).GetAwaiter().GetResult();
                using (var f = File.OpenRead(path)) Updates.Verify(f,published);
                Console.WriteLine("PASS verified published installer");
            }
        }
    }
}
