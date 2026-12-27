using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;
using Fields = System.Collections.Generic.Dictionary<string, object>;

namespace Matou
{
    // The dictionary server and WebView never supply an update URL. Only a
    // published GitHub Release of this exact repository can offer Setup.exe.
    internal sealed class ReleaseAsset
    {
        internal const string Repository = "SHIMADAFINANCIER/ShyHorse-IME";
        internal const string Latest = "https://api.github.com/repos/" + Repository + "/releases/latest";
        internal const string DownloadRoot = "https://github.com/" + Repository + "/releases/download/";
        const int MetadataLimit = 512 * 1024;
        internal const int MaxSize = 256 * 1024 * 1024;
        internal readonly string Tag, Url;
        internal readonly Version Version;
        readonly int size;
        readonly string digest;

        ReleaseAsset(string tag, Version version, int length, string sha256)
        {
            Tag = tag;
            Url = DownloadRoot + tag + "/Setup.exe";
            Version = version;
            size = length;
            digest = sha256;
        }

        static InvalidDataException InvalidRelease()
        {
            return new InvalidDataException("无法核对正式版的版本、安装包或 SHA-256，请稍后再试。");
        }

        static object Get(Fields data, string key)
        {
            object value;
            if (data == null || !data.TryGetValue(key, out value)) throw InvalidRelease();
            return value;
        }

        internal static ReleaseAsset Parse(string metadata, Version current)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = MetadataLimit, RecursionLimit = 16 };
            var release = serializer.DeserializeObject(metadata) as Fields;
            if (!false.Equals(Get(release, "draft")) || !false.Equals(Get(release, "prerelease")))
                throw InvalidRelease();
            string tag = Get(release, "tag_name") as string;
            if (tag == null || !Regex.IsMatch(tag, @"\Av?(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){1,2}\z"))
                throw InvalidRelease();
            var v = new Version(tag.TrimStart('v'));
            if (v.Major > 65534 || v.Minor > 65534 || v.Build > 65534) throw InvalidRelease();
            var version = new Version(v.Major, v.Minor, Math.Max(0, v.Build), 0);
            if (version <= current) return null;

            var assets = Get(release, "assets") as object[];
            if (assets == null) throw InvalidRelease();
            ReleaseAsset found = null;
            foreach (Fields asset in assets)
            {
                if ((string)Get(asset, "name") != "Setup.exe") continue;
                var length = Get(asset, "size");
                var sha = Get(asset, "digest") as string;
                if (found != null || (string)Get(asset, "state") != "uploaded" ||
                    !(length is int) || (int)length <= 0 || (int)length > MaxSize ||
                    sha == null || !Regex.IsMatch(sha, @"\Asha256:[0-9a-fA-F]{64}\z") ||
                    !String.Equals(Get(asset, "browser_download_url") as string,
                                   DownloadRoot + tag + "/Setup.exe", StringComparison.OrdinalIgnoreCase))
                    throw InvalidRelease();
                found = new ReleaseAsset(tag, version, (int)length, sha.Substring(7));
            }
            if (found == null) throw InvalidRelease();
            return found;
        }

        internal static HttpClient Client()
        {
            var handler = new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, SslProtocols = SslProtocols.Tls12
            };
            var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ShyHorse-IME");
            return client;
        }

        internal static bool AllowedRedirect(Uri target)
        {
            return target != null && target.IsAbsoluteUri && target.Scheme == Uri.UriSchemeHttps &&
                target.IsDefaultPort && target.UserInfo == "" && target.Fragment == "" &&
                (target.Host == "release-assets.githubusercontent.com" ||
                 target.Host == "objects.githubusercontent.com" ||
                 target.Host == "github-releases.githubusercontent.com");
        }

        static async Task Fetch(HttpClient client, ReleaseAsset asset, Stream output,
                                IProgress<int> progress, CancellationToken token)
        {
            int limit = asset == null ? MetadataLimit : asset.size;
            var url = new Uri(asset == null ? Latest : asset.Url);
            for (int redirects = 0; ; ++redirects)
            {
                using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    if (asset == null)
                    {
                        request.Headers.Accept.ParseAdd("application/vnd.github+json");
                        request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
                    }
                    using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token))
                    {
                        if (response.StatusCode == HttpStatusCode.Redirect ||
                            response.StatusCode == HttpStatusCode.TemporaryRedirect)
                        {
                            var location = response.Headers.Location;
                            if (asset == null || redirects >= 2 || !AllowedRedirect(location))
                                throw new InvalidDataException("更新地址发生变化，已停止下载。");
                            url = location;
                            continue;
                        }
                        if (asset == null && response.StatusCode == HttpStatusCode.NotFound)
                            throw new InvalidDataException("GitHub 暂时没有可访问的公开正式版。");
                        if (response.StatusCode == HttpStatusCode.Forbidden || (int)response.StatusCode == 429)
                            throw new InvalidDataException("GitHub 限制了本次访问，请稍后再试。");
                        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException();
                        var length = response.Content.Headers.ContentLength;
                        if (length > limit || (asset != null && length.HasValue && length != limit))
                            throw InvalidRelease();

                        // On .NET Framework the per-read token alone may not
                        // interrupt a stalled response body after the headers.
                        using (token.Register(response.Dispose))
                        using (var input = await response.Content.ReadAsStreamAsync())
                        {
                            byte[] buffer = new byte[65536];
                            int total = 0, count, last = -1;
                            while ((count = await input.ReadAsync(buffer, 0, buffer.Length, token)) != 0)
                            {
                                if (count > limit - total) throw InvalidRelease();
                                output.Write(buffer, 0, count);
                                total += count;
                                int percent = (int)(total * 100L / limit);
                                if (progress != null && last != percent) progress.Report(last = percent);
                            }
                            token.ThrowIfCancellationRequested();
                            if (asset != null && total != limit) throw InvalidRelease();
                            return;
                        }
                    }
                }
            }
        }

        internal static async Task<ReleaseAsset> Check(HttpClient client, Version current, CancellationToken token)
        {
            using (var data = new MemoryStream())
            {
                await Fetch(client, null, data, null, token);
                return Parse(new UTF8Encoding(false, true).GetString(data.ToArray()), current);
            }
        }

        internal void Verify(string file)
        {
            using (var input = File.OpenRead(file))
            using (var hash = SHA256.Create())
            {
                if (input.Length != size || !String.Equals(
                    BitConverter.ToString(hash.ComputeHash(input)).Replace("-", ""), digest,
                    StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包完整性校验失败，已停止更新。");
                // Read only the assembly metadata. Never load or run this file.
                var identity = AssemblyName.GetAssemblyName(file);
                if (identity.Name != "MatouSetup" || identity.Version != Version) throw InvalidRelease();
            }
        }

        // Ask Windows Attachment Manager to apply its normal download policy
        // and preserve the source zone. Invoke Save only, never Execute.
        [ComImport, Guid("73db1241-1e85-4581-8e4f-a81e1d0f8c57"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAttachmentExecute
        {
            void SetClientTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetClientGuid(ref Guid id);
            void SetLocalPath([MarshalAs(UnmanagedType.LPWStr)] string path);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void SetSource([MarshalAs(UnmanagedType.LPWStr)] string source);
            void SetReferrer([MarshalAs(UnmanagedType.LPWStr)] string url);
            void CheckPolicy();
            void Prompt(IntPtr window, int prompt, out int action);
            void Save();
        }

        Task SaveAttachment(string file)
        {
            // This shell COM interface is apartment-threaded. Keep both the
            // download and the system scan off the tray's input thread.
            var done = new TaskCompletionSource<bool>();
            var worker = new Thread(delegate() {
                try { Scan(file); done.SetResult(true); }
                catch (Exception ex) { done.SetException(ex); }
            }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            return done.Task;
        }

        void Scan(string file)
        {
            var clsid = new Guid("4125dd96-e03a-4103-8f70-e0597d803b9c");
            var attachment = (IAttachmentExecute)Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true));
            try
            {
                var client = new Guid("4ee5b535-f38a-46ee-855f-bc4f78197013");
                attachment.SetClientGuid(ref client);
                attachment.SetLocalPath(file);
                attachment.SetSource(Url);
                attachment.Save();
            }
            finally { Marshal.ReleaseComObject(attachment); }
        }

        internal async Task<string> Download(HttpClient client, string root, IProgress<int> progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string folder = Path.Combine(root, Tag + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string temp = Path.Combine(folder, "Setup.download");
            string path = Path.Combine(folder, "Setup.exe");
            bool created = false, moved = false, ready = false;
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    await Fetch(client, this, output, progress, token);
                }
                Verify(temp);
                token.ThrowIfCancellationRequested();
                File.Move(temp, path);
                moved = true;
                await SaveAttachment(path);
                Verify(path);
                token.ThrowIfCancellationRequested();
                ready = true;
                return path;
            }
            finally
            {
                if (created && !ready)
                {
                    File.Delete(moved ? path : temp);
                    Directory.Delete(folder, false);
                }
            }
        }
    }

    // Owned by the installed tray only. Neither command-line tools nor
    // keyboard/pipe handlers start a request or wait for a network operation.
    internal sealed class ReleaseUpdates : IDisposable
    {
        const string Title = "马头输入法 · 更新";
        const string Preferences = @"HKEY_CURRENT_USER\Software\MatouInput\Updates";
        readonly NotifyIcon tray;
        readonly Func<bool> defer;
        readonly ToolStripMenuItem notify = new ToolStripMenuItem("自动检查更新") { CheckOnClick = true };
        readonly ToolStripMenuItem check = new ToolStripMenuItem("检查更新…") { Name = "updates" };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 60000 };
        readonly Version current = typeof(ReleaseUpdates).Assembly.GetName().Version;
        CancellationTokenSource job;
        string available;
        bool manual, downloading, disposed;

        internal ReleaseUpdates(ContextMenuStrip menu, NotifyIcon icon, Func<bool> defer)
        {
            tray = icon;
            this.defer = defer;
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(check);
            menu.Items.Add(notify);
            try { notify.Checked = !Object.Equals(Registry.GetValue(Preferences, "AutoCheck", 1), 0); }
            catch { notify.Checked = false; }
            notify.Click += Toggle;
            check.Click += Manual;
            tray.BalloonTipClicked += Manual;
            timer.Tick += delegate {
                if (defer()) { timer.Interval = 60000; return; }
                timer.Interval = 24 * 60 * 60 * 1000;
                if (notify.Checked && job == null) Check(false);
            };
            if (notify.Checked) timer.Start();
        }

        void Toggle(object sender, EventArgs e)
        {
            try { Registry.SetValue(Preferences, "AutoCheck", notify.Checked ? 1 : 0, RegistryValueKind.DWord); }
            catch
            {
                notify.Checked = !notify.Checked;
                MessageBox.Show("保存更新偏好失败，已保留原设置。", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            timer.Stop();
            if (notify.Checked) { timer.Interval = 60000; timer.Start(); }
            else if (job != null && !manual) job.Cancel();
        }

        void Manual(object sender, EventArgs e)
        {
            if (job == null) Check(true);
            else if (downloading)
            {
                if (sender == check) job.Cancel();
            }
            else manual = true;
        }

        async void Check(bool interactive)
        {
            manual = interactive;
            check.Text = "正在检查更新…";
            using (job = new CancellationTokenSource())
            try
            {
                var token = job.Token;
                job.CancelAfter(TimeSpan.FromSeconds(20));
                using (var client = ReleaseAsset.Client())
                {
                    var release = await Task.Run(() => ReleaseAsset.Check(client, current, token));
                    if (disposed || token.IsCancellationRequested) return;
                    job.CancelAfter(Timeout.Infinite);
                    available = release == null ? null : release.Tag;
                    if (release == null)
                    {
                        if (manual) MessageBox.Show("当前版本无需更新。", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    if (!manual)
                    {
                        if (notify.Checked && !defer()) tray.ShowBalloonTip(8000, "马头输入法有新版本 " + release.Tag,
                            "点击查看更新。安装前请保存设置并结束对局。", ToolTipIcon.Info);
                        return;
                    }
                    if (MessageBox.Show("发现正式版 " + release.Tag + "。是否从 GitHub 下载安装包？\r\n\r\n" +
                        "下载后会校验文件，再由你决定何时安装。", Title, MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes || disposed) return;
                    downloading = true;
                    check.Text = "取消下载 0%";
                    tray.ShowBalloonTip(5000, Title, "正在下载安装包，右键托盘图标可查看进度或取消。", ToolTipIcon.Info);
                    job.CancelAfter(TimeSpan.FromMinutes(10));
                    var progress = new Progress<int>(value => {
                        if (!disposed && downloading && job.Token == token) check.Text = "取消下载 " + value + "%";
                    });
                    string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "MatouInput", "Updates");
                    string path = await Task.Run(() => release.Download(client, folder, progress, token));
                    if (disposed || token.IsCancellationRequested) return;
                    downloading = false;
                    job.CancelAfter(Timeout.Infinite);
                    if (MessageBox.Show("安装包已校验。请先保存设置并结束对局，再双击 Setup.exe 升级。\r\n\r\n" +
                        path + "\r\n\r\n现在打开所在文件夹吗？", Title, MessageBoxButtons.YesNo, MessageBoxIcon.Information)
                        == DialogResult.Yes && !disposed)
                    {
                        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                        Process.Start(new ProcessStartInfo(explorer, "/select,\"" + path + "\"") { UseShellExecute = false });
                    }
                }
            }
            catch (Exception ex)
            {
                if (!disposed && manual)
                {
                    string message = job.IsCancellationRequested ? "操作已取消或超时。" :
                        ex is InvalidDataException ? ex.Message : downloading ?
                        "安装包下载或验证失败，请检查网络、可用空间和系统安全提示。" :
                        "无法检查更新，请检查 GitHub 连接并稍后重试。";
                    MessageBox.Show(message, Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally
            {
                downloading = false;
                job = null;
                if (!disposed) check.Text = available == null ? "检查更新…" : "新版本 " + available + "…";
            }
        }

        public void Dispose()
        {
            disposed = true;
            timer.Dispose();
            tray.BalloonTipClicked -= Manual;
            if (job != null) job.Cancel();
        }
    }
}
