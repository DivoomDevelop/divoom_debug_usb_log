using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: System.Reflection.AssemblyVersion("0.1.1.0")]
[assembly: System.Reflection.AssemblyFileVersion("0.1.1.0")]

namespace DivoomUsbLog
{
    internal sealed class Release
    {
        public string tag_name { get; set; }
        public bool? draft { get; set; }
        public bool prerelease { get; set; }
        public string published_at { get; set; }
        public Asset[] assets { get; set; }
    }

    internal sealed class Asset
    {
        public string name { get; set; }
        public string browser_download_url { get; set; }
        public string state { get; set; }
        public string digest { get; set; }
        public long size { get; set; }
        internal Version Version;
        internal bool Preview;
    }

    internal static class Updates
    {
        internal const string Repo = "DivoomDevelop/divoom_debug_usb_log";
        const string Api = "https://api.github.com/repos/" + Repo + "/releases?per_page=100";
        internal static readonly Version Current = new Version(typeof(Updates).Assembly.GetName().Version.ToString(3));

        internal static Asset Select(string json, Version installed)
        {
            var list = new JavaScriptSerializer { MaxJsonLength = 8388608 }.Deserialize<Release[]>(json);
            Asset best = null;
            foreach (Release r in list) {
                if (r == null || r.draft != false || String.IsNullOrEmpty(r.published_at) || r.assets == null ||
                    !Regex.IsMatch(r.tag_name ?? "", @"\A[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\z")) continue;
                foreach (Asset a in r.assets) {
                    if (a == null || a.state != "uploaded" || a.size <= 0 || a.size > 67108864 ||
                        !Regex.IsMatch(a.digest ?? "", @"\Asha256:[0-9a-f]{64}\z")) continue;
                    var m = Regex.Match(a.name ?? "", @"\ADivoom-USB-Log-((?:0|[1-9][0-9]{0,7})(?:\.(?:0|[1-9][0-9]{0,7})){2})-win-x64-setup\.exe\z");
                    if (!m.Success || a.browser_download_url != "https://github.com/" + Repo +
                        "/releases/download/" + r.tag_name + "/" + a.name) continue;
                    var v = new Version(m.Groups[1].Value);
                    if (v <= installed || (best != null && v <= best.Version)) continue;
                    a.Version = v;
                    a.Preview = r.prerelease;
                    best = a;
                }
            }
            return best;
        }

        static HttpClient Client(bool download)
        {
            System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.SystemDefault;
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = download, UseCookies = false });
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Divoom-USB-Log/" + Current);
            client.Timeout = TimeSpan.FromSeconds(download ? 180 : 15);
            client.MaxResponseContentBufferSize = download ? 67108864 : 8388608;
            return client;
        }

        internal static async Task<Asset> Query(Version version)
        {
            using (var client = Client(false)) {
                var json = await client.GetStringAsync(Api).ConfigureAwait(false);
                return Select(json, version);
            }
        }

        internal static void Verify(Stream file, Asset a)
        {
            using (SHA256 sha = SHA256.Create()) {
                if (file.Length != a.size || "sha256:" + BitConverter.ToString(sha.ComputeHash(file))
                    .Replace("-", "").ToLowerInvariant() != a.digest)
                    throw new InvalidDataException("安装包大小或 SHA-256 校验失败");
            }
        }

        internal static async Task<string> Download(Asset a)
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                      "Divoom", "UsbLog", "updates", Guid.NewGuid().ToString("N"));
            using (var client = Client(true))
            using (HttpResponseMessage response = await client.GetAsync(a.browser_download_url).ConfigureAwait(false)) {
                response.EnsureSuccessStatusCode();
                if (response.RequestMessage.RequestUri.Scheme != "https") throw new IOException("下载地址无效");
                byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                using (var stream = new MemoryStream(bytes)) Verify(stream, a);
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, a.name);
                using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    file.Write(bytes, 0, bytes.Length);
                return path;
            }
        }
    }
}
