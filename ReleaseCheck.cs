using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;

namespace LapDance
{
    internal sealed class ReleaseCheck
    {
        private const string Repo = "https://github.com/artyom0241/Lap-Dance";
        private const string Api = "https://api.github.com/repos/artyom0241/Lap-Dance/releases?per_page=30";
        private const string TagPath = Repo + "/releases/tag/";
        private const string Atom = "http://www.w3.org/2005/Atom";
        private static readonly Regex TagPattern = new Regex(@"\Av([0-9]+\.[0-9]+\.[0-9]+)\z");
        internal readonly Version Version;
        internal readonly string Url;
        internal string Digest { get; private set; }

        private ReleaseCheck(string tag, Version version)
        {
            Version = version;
            Url = Repo + "/releases/download/" + tag + "/" + FileName(version);
        }

        private static string FileName(Version version) { return "LapDance-" + version + ".exe"; }

        private static ReleaseCheck Candidate(string tag, Version current)
        {
            Match match = TagPattern.Match(tag ?? "");
            Version number;
            return match.Success && Version.TryParse(match.Groups[1].Value, out number) && number > current
                ? new ReleaseCheck(tag, number) : null;
        }

        public sealed class Release
        {
            public string tag_name { get; set; }
            public bool draft { get; set; }
            public bool prerelease { get; set; }
            public Asset[] assets { get; set; }
        }

        public sealed class Asset
        {
            public string name { get; set; }
            public string state { get; set; }
            public string digest { get; set; }
        }

        internal static ReleaseCheck FromJson(string json, Version current)
        {
            ReleaseCheck best = null;
            Release[] releases = new JavaScriptSerializer().Deserialize<Release[]>(json);
            if (releases == null) return null;
            foreach (Release release in releases)
            {
                if (release == null || release.draft || release.prerelease || release.assets == null) continue;
                ReleaseCheck item = Candidate(release.tag_name, current);
                if (item == null || (best != null && item.Version <= best.Version)) continue;
                string name = FileName(item.Version);
                Asset download = Array.Find(release.assets, asset => asset != null && asset.name == name && asset.state == "uploaded");
                if (download == null) continue;
                item.Digest = download.digest;
                best = item;
            }
            return best;
        }

        private static HttpWebRequest Request(string path, string method)
        {
            HttpWebRequest request = (HttpWebRequest)WebRequest.Create(path);
            request.Method = method;
            request.UserAgent = "LapDance";
            request.Timeout = request.ReadWriteTimeout = 5000;
            request.AllowAutoRedirect = false;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return request;
        }

        internal static ReleaseCheck Find(Version installed, bool reportFailure = false)
        {
            Version current = new Version(installed.Major, installed.Minor, installed.Build);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            try
            {
                HttpWebRequest request = Request(Api, "GET");
                request.Accept = "application/vnd.github+json";
                using (WebResponse response = request.GetResponse())
                using (StreamReader view = new StreamReader(response.GetResponseStream()))
                    return FromJson(view.ReadToEnd(), current);
            }
            catch (WebException) { }
            catch (IOException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            // GitHub's public API can run out of requests on a shared connection.
            try
            {
                using (WebResponse response = Request(Repo + "/releases.atom", "GET").GetResponse())
                using (XmlReader reader = XmlReader.Create(response.GetResponseStream(), new XmlReaderSettings {
                    DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 2 * 1024 * 1024
                }))
                    return FromFeed(reader, current, AssetExists);
            }
            catch (Exception failure)
            {
                if (!(failure is WebException || failure is IOException || failure is XmlException)) throw;
                if (reportFailure) throw new IOException("GitHub release check failed.", failure);
                return null;
            }
        }

        internal static ReleaseCheck FromFeed(XmlReader reader, Version current, Func<string, bool> exists)
        {
            List<ReleaseCheck> candidates = new List<ReleaseCheck>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.Depth != 2 || reader.LocalName != "link" || reader.NamespaceURI != Atom)
                    continue;
                string href = reader.GetAttribute("href");
                if (href == null || !href.StartsWith(TagPath, StringComparison.Ordinal)) continue;
                ReleaseCheck item = Candidate(href.Substring(TagPath.Length), current);
                if (item != null) candidates.Add(item);
            }
            candidates.Sort((left, right) => right.Version.CompareTo(left.Version));
            return candidates.Find(item => exists(item.Url));
        }

        private static bool AssetExists(string url)
        {
            try
            {
                using (HttpWebResponse response = (HttpWebResponse)Request(url, "HEAD").GetResponse())
                    return response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.Redirect;
            }
            catch (WebException) { return false; }
        }
    }
}
