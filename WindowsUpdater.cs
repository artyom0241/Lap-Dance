using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Drawing;
using System.IO;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LapDance
{
    internal sealed class WindowsUpdater
    {
        private const string Install = "--install-lap-dance-update";
        private const string Cleanup = "--clean-lap-dance-update";
        private const int MaxBytes = 96 * 1024 * 1024;
        private static readonly string Helpers = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LapDance", "update");
        private readonly string target, id, checksum;

        private WindowsUpdater(string target, string id, string checksum)
        {
            this.target = target;
            this.id = id;
            this.checksum = checksum;
        }

        private string Stage { get { return target + "." + id + ".download"; } }
        private string Backup { get { return target + "." + id + ".backup"; } }
        private string Helper { get { return Path.Combine(Helpers, id + ".exe"); } }

        internal static WindowsUpdater Download(ReleaseCheck release, string installed, Action<int> progress)
        {
            string target = Path.GetFullPath(installed);
            string expected = release.Digest;
            if (string.IsNullOrEmpty(expected))
            {
                using (HttpWebResponse response = Follow(release.Url + ".sha256"))
                using (Stream data = response.GetResponseStream())
                using (MemoryStream text = new MemoryStream())
                {
                    Copy(data, text, response.ContentLength, 256, null);
                    expected = Encoding.ASCII.GetString(text.ToArray()).Trim();
                }
            }
            if (expected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) expected = expected.Substring(7);
            if (!Hex(expected, 64)) throw new InvalidDataException("The release checksum is invalid.");

            WindowsUpdater job = new WindowsUpdater(target, Guid.NewGuid().ToString("N"), expected);
            bool ready = false;
            try
            {
                using (FileStream file = new FileStream(job.Stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (HttpWebResponse response = Follow(release.Url))
                using (Stream data = response.GetResponseStream())
                    Copy(data, file, response.ContentLength, MaxBytes, progress);
                Verify(job.Stage, expected);
                Version fileVersion = AssemblyName.GetAssemblyName(job.Stage).Version;
                if (fileVersion.ToString(3) != release.Version.ToString(3) || fileVersion <= typeof(WindowsUpdater).Assembly.GetName().Version)
                    throw new InvalidDataException("The executable version does not match the update.");
                ready = true;
                return job;
            }
            finally { if (!ready) Delete(job.Stage); }
        }

        internal void Launch()
        {
            bool started = false;
            try
            {
                Directory.CreateDirectory(Helpers);
                File.Copy(target, Helper);
                string parent;
                using (Process current = Process.GetCurrentProcess()) parent = current.Id.ToString(CultureInfo.InvariantCulture);
                Start(Helper, Install + " " + parent + " " + Quote(target) + " " + id + " " + checksum);
                started = true;
            }
            finally
            {
                if (!started) { Delete(Helper); Delete(Stage); }
            }
        }

        internal void Discard() { Delete(Stage); }

        internal static bool HandleStartup(ref string[] args)
        {
            if (args.Length == 0) return false;
            if (args[0] == Cleanup && args.Length == 2 && Hex(args[1], 32))
            {
                string helper = Path.Combine(Helpers, args[1] + ".exe");
                Task.Run(() => {
                    for (int i = 0; i < 12 && !Delete(helper); i++) Thread.Sleep(250);
                });
                args = new string[0];
                return false;
            }
            if (args[0] != Install) return false;
            int pid;
            if (args.Length == 5 && int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out pid) &&
                pid > 0 && Hex(args[3], 32) && Hex(args[4], 64))
            {
                WindowsUpdater job = new WindowsUpdater(Path.GetFullPath(args[2]), args[3], args[4]);
                if (string.Equals(Application.ExecutablePath, job.Helper, StringComparison.OrdinalIgnoreCase))
                {
                    Ui.English = new Preferences(true).English;
                    job.ReplaceAndRestart(pid);
                }
            }
            return true;
        }

        private void ReplaceAndRestart(int pid)
        {
            bool parentExited = false, replaced = false;
            try
            {
                WaitForExit(pid);
                parentExited = true;
                Verify(target, Hash(Helper));
                Verify(Stage, checksum);
                File.Replace(Stage, target, Backup);
                replaced = true;
                Start(target, Cleanup + " " + id);
                Delete(Backup);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is Win32Exception)) throw;
                if (replaced || !File.Exists(target))
                {
                    try
                    {
                        if (File.Exists(Backup))
                        {
                            if (File.Exists(target)) File.Replace(Backup, target, null);
                            else File.Move(Backup, target);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                MessageBox.Show(Ui.T("Не удалось заменить или запустить Lap Dance. Закрой другие копии приложения и попробуй снова.",
                    "Lap Dance could not be replaced or started. Close other copies and try again."), "Lap Dance");
                if (parentExited && File.Exists(target))
                {
                    try { Start(target, Cleanup + " " + id); }
                    catch (Win32Exception) { }
                    catch (IOException) { }
                }
            }
            finally { Delete(Stage); }
        }

        private static void WaitForExit(int pid)
        {
            Process parent;
            try { parent = Process.GetProcessById(pid); }
            catch (ArgumentException) { return; }
            using (parent)
                if (!parent.WaitForExit(20000)) throw new IOException("Lap Dance is still running.");
        }

        private static HttpWebResponse Follow(string url)
        {
            Uri current = new Uri(url);
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            for (int i = 0; i < 5; i++)
            {
                if (current.Scheme != Uri.UriSchemeHttps || !current.IsDefaultPort || current.UserInfo.Length != 0 ||
                    (current.Host != "github.com" && current.Host != "release-assets.githubusercontent.com" &&
                     current.Host != "objects.githubusercontent.com"))
                    throw new IOException("Unexpected GitHub download host.");
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(current);
                request.UserAgent = "LapDance";
                request.AllowAutoRedirect = false;
                request.Timeout = 15000; request.ReadWriteTimeout = 15000;
                HttpWebResponse response = (HttpWebResponse)request.GetResponse();
                if (response.StatusCode == HttpStatusCode.OK) return response;
                using (response)
                {
                    int code = (int)response.StatusCode;
                    string location = response.Headers["Location"];
                    if (code < 300 || code >= 400 || string.IsNullOrEmpty(location) || !Uri.TryCreate(current, location, out current))
                        throw new IOException("GitHub did not return the update.");
                }
            }
            throw new IOException("Too many redirects.");
        }

        private static void Copy(Stream source, Stream target, long length, int limit, Action<int> progress)
        {
            if (length > limit) throw new InvalidDataException("The update file is too large.");
            int count, total = 0, previous = -1;
            byte[] buffer = new byte[65536];
            Stopwatch deadline = Stopwatch.StartNew();
            while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
            {
                if (deadline.Elapsed.TotalMinutes > 2) throw new IOException("The update download timed out.");
                total += count;
                if (total > limit) throw new InvalidDataException("The update file is too large.");
                target.Write(buffer, 0, count);
                if (progress == null || length < 1) continue;
                int percent = (int)Math.Min(100, total * 100L / length);
                if (previous != percent) { previous = percent; progress(percent); }
            }
            if (total == 0 || (length >= 0 && total != length)) throw new IOException("The update download was interrupted.");
        }

        private static string Hash(string path)
        {
            using (SHA256 hash = SHA256.Create())
            using (FileStream input = File.OpenRead(path))
                return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "");
        }

        private static void Verify(string path, string checksum)
        {
            if (!string.Equals(Hash(path), checksum, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update file failed checksum verification.");
        }

        private static bool Hex(string value, int length)
        {
            if (value.Length != length) return false;
            foreach (char c in value) if (!Uri.IsHexDigit(c)) return false;
            return true;
        }

        private static string Quote(string path) { return "\"" + path + "\""; }

        private static void Start(string exe, string arguments)
        {
            using (Process process = Process.Start(new ProcessStartInfo(exe, arguments) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)
            }))
                if (process == null) throw new IOException("Could not start Lap Dance.");
        }

        private static bool Delete(string path)
        {
            try { File.Delete(path); return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    internal sealed class UpdateProgressForm : Form
    {
        private readonly ReleaseCheck release;
        private readonly Label status;
        private readonly ProgressBar bar;
        private readonly Button done;
        private bool inProgress = true;

        internal UpdateProgressForm(ReleaseCheck release)
        {
            this.release = release;
            Text = Ui.T("Обновление Lap Dance", "Lap Dance update");
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = MinimizeBox = MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96, 96);
            ClientSize = new Size(446, 142);
            BackColor = Theme.Surface;
            TableLayoutPanel panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(16) };
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 13));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
            status = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Text, Font = Theme.Font(10, true),
                Text = Ui.T("Скачиваем и проверяем обновление…", "Downloading and verifying the update…") };
            bar = new ProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, MarqueeAnimationSpeed = 25 };
            done = MainForm.ActionButton(Ui.T("Закрыть", "Close"), 105);
            done.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            done.Visible = false; done.Click += delegate { Close(); };
            panel.Controls.Add(status, 0, 0); panel.Controls.Add(bar, 0, 1); panel.Controls.Add(done, 0, 2);
            Controls.Add(panel);
        }

        protected override async void OnShown(EventArgs e)
        {
            base.OnShown(e);
            IProgress<int> progress = new Progress<int>(percent => {
                if (IsDisposed || !inProgress) return;
                bar.Style = ProgressBarStyle.Continuous;
                bar.Value = percent;
            });
            WindowsUpdater job = null;
            try
            {
                job = await Task.Run(() => WindowsUpdater.Download(release, Application.ExecutablePath, progress.Report));
                if (IsDisposed) { job.Discard(); return; }
                status.Text = Ui.T("Перезапускаем Lap Dance…", "Restarting Lap Dance…");
                job.Launch();
                inProgress = false;
                DialogResult = DialogResult.OK;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is InvalidDataException || error is WebException || error is BadImageFormatException ||
                      error is UnauthorizedAccessException || error is Win32Exception)) throw;
                if (IsDisposed) return;
                inProgress = false;
                bar.Visible = false; done.Visible = true;
                status.Text = error is UnauthorizedAccessException
                    ? Ui.T("Нет доступа на запись в папку с Lap Dance.", "Lap Dance cannot write to its folder.")
                    : Ui.T("Не удалось скачать или проверить обновление. Попробуй ещё раз.", "Could not download or verify the update. Try again.");
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (inProgress && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            base.OnFormClosing(e);
        }
    }
}
