using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Margin
{
    internal static class ReleaseUpdates
    {
        private const string Repo = "pranaychdey20-lab/rishi-ai-listener";
        private const string Installer = "Rishi-Setup-Windows.cmd";
        private static readonly HttpClient Client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };

        public sealed class Release
        {
            public string tag_name { get; set; }
            public bool prerelease { get; set; }
            public bool draft { get; set; }
            public Asset[] assets { get; set; }
        }

        public sealed class Asset
        {
            public string name { get; set; }
            public string digest { get; set; }
            public string browser_download_url { get; set; }
        }

        public static string InstalledVersion
        {
            get
            {
                string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "version.txt");
                return File.Exists(file) ? File.ReadAllText(file).Trim() : "v0.0.0";
            }
        }

        static ReleaseUpdates()
        {
            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
            Client.DefaultRequestHeaders.UserAgent.ParseAdd("Rishi-Update/1");
        }

        public static async Task<Release> Check()
        {
            string json = await Client.GetStringAsync("https://api.github.com/repos/" + Repo + "/releases/latest").ConfigureAwait(false);
            var release = new JavaScriptSerializer().Deserialize<Release>(json);
            if (release == null || release.draft || release.prerelease || !IsNewer(release.tag_name, InstalledVersion))
                return null;
            InstallerAsset(release);
            return release;
        }

        internal static bool IsNewer(string offered, string current)
        {
            Version latest, installed;
            return IsTag(offered) && IsTag(current) && Version.TryParse(offered.Substring(1), out latest)
                && Version.TryParse(current.Substring(1), out installed) && latest > installed;
        }

        private static bool IsTag(string value) { return Regex.IsMatch(value ?? "", @"^v[0-9]+\.[0-9]+\.[0-9]+$"); }

        private static Asset InstallerAsset(Release release)
        {
            string url = "https://github.com/" + Repo + "/releases/download/" + release.tag_name + "/" + Installer;
            var asset = (release.assets ?? new Asset[0]).FirstOrDefault(item => item.name == Installer &&
                item.browser_download_url == url && Regex.IsMatch(item.digest ?? "", @"^sha256:[0-9a-f]{64}$"));
            if (asset == null) throw new InvalidOperationException("GitHub has no verified Windows updater for this release.");
            return asset;
        }

        public static async Task<string> Download(Release release)
        {
            var asset = InstallerAsset(release);
            byte[] bytes = await Client.GetByteArrayAsync(asset.browser_download_url).ConfigureAwait(false);
            using (var sha = SHA256.Create())
                if (!string.Equals(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", ""), asset.digest.Substring(7),
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The downloaded installer did not pass verification.");
            string script = Encoding.UTF8.GetString(bytes);
            const string marker = "#PSSTART";
            int offset = script.IndexOf(marker, StringComparison.Ordinal);
            if (offset < 0) throw new InvalidOperationException("GitHub returned an unrecognized Windows installer.");
            string folder = Directory.CreateDirectory(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", ".work")).FullName;
            string file = Path.Combine(folder, "update-" + release.tag_name + ".ps1");
            File.WriteAllText(file, script.Substring(offset + marker.Length), new UTF8Encoding(true));
            return file;
        }

        public static void Launch(string script, string tag)
        {
            string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -ExecutionPolicy Bypass -File " + Cli.Quote(script)) { UseShellExecute = false, WorkingDirectory = root };
            info.EnvironmentVariables["RISHI_INSTALL_FOLDER"] = root;
            info.EnvironmentVariables["RISHI_RELEASE_TAG"] = tag;
            using (Process current = Process.GetCurrentProcess())
                info.EnvironmentVariables["RISHI_WAIT_PID"] = current.Id.ToString();
            using (Process installer = Process.Start(info)) { }
        }
    }
}
