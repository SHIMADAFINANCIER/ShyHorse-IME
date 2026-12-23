using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Mafu.Setup
{
    internal static class SetupWizard
    {
        [STAThread]
        static int Main() { return Run(false); }
        internal static int RunUninstall() { return Run(true); }

        private static int Run(bool remove)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var form = new WizardForm(remove))
                {
                    form.Shown += async delegate {
                        try
                        {
                            // Host ownership checks can run the read-only inspection helper.
                            var backend = await Task.Run(() => new WizardBackend(remove));
                            if (form.IsDisposed) return;
                            form.Initialize(backend.InstalledVersion, backend.HasWeasel, backend.HasUserData,
                                backend.CanRemoveHost, backend.HostReason);
                            form.Apply = delegate(WizardOptions options, Action<int, string> progress) {
                                if (remove)
                                {
                                    backend.Remove(options.Erase, options.RemoveHost, progress);
                                    return;
                                }
                                progress(2, "正在解压安装文件…");
                                using (var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"))
                                    WizardPayload.WithFiles(payload, root =>
                                        backend.Install(root, options.Recommended, options.Startup, progress));
                            };
                        }
                        catch (Exception e) { if (!form.IsDisposed) form.Fail(e); }
                    };
                    Application.Run(form);
                    return form.ExitCode;
                }
            }
            catch (Exception e)
            {
                MessageBox.Show(e.Message, "马头输入法", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }

    internal sealed class WizardOptions
    {
        internal bool Recommended = true, Startup = true, Erase, RemoveHost;
    }

    // Page changes never write files. A single confirmed transition runs the backend.
    internal sealed class WizardForm : Form
    {
        internal enum Step { Checking, Welcome, Options, Confirm, Working, Done, Error }
        internal Step Page { get; private set; }
        internal int ExitCode { get; private set; }
        internal Action<WizardOptions, Action<int, string>> Apply;
        internal readonly WizardOptions Choices = new WizardOptions();

        static readonly bool Contrast = SystemInformation.HighContrast;
        static readonly Color Surface = ColorOf(0x04141E, SystemColors.Window);
        static readonly Color Raised = ColorOf(0x081C28, SystemColors.Window);
        static readonly Color Gold = ColorOf(0xE2C17F, SystemColors.WindowText);
        static readonly Color Ivory = ColorOf(0xF7EACE, SystemColors.WindowText);
        static readonly Color Muted = ColorOf(0xACBEC2, SystemColors.WindowText);
        static readonly Color Cyan = ColorOf(0x73D9D2, SystemColors.WindowText);
        static readonly Color Rule = ColorOf(0x655536, SystemColors.WindowText);
        static readonly Color Inner = ColorOf(0x2A424C, SystemColors.WindowText);
        static readonly Color Warning = ColorOf(0xFFB29B, SystemColors.WindowText);
        static Color ColorOf(int rgb, Color system) { return Contrast ? system : Color.FromArgb(255, Color.FromArgb(rgb)); }

        readonly bool remove;
        readonly float scale;
        readonly Panel body = new Panel { AutoScroll = true };
        readonly Button cancel, previous, next;
        readonly Bitmap logo;
        readonly Timer animation = new Timer { Interval = 16 };
        readonly Stopwatch elapsed = new Stopwatch();
        readonly Func<long> previewTime;
        WelcomeMotion welcome;
        readonly Icon logoIcon;
        readonly List<Font> fonts = new List<Font>();
        readonly Font regular, hint, option, headline, hero, banner, active, number;
        readonly string release;
        bool hasHost, hasData, canRemoveHost;
        string installed, hostReason;
        int top, progress;
        Label task;
        Panel bar;
        bool Upgrade { get { return !remove && !string.IsNullOrWhiteSpace(installed); } }
        string Verb { get { return remove ? "卸载" : Upgrade ? "升级" : "安装"; } }
        string Versions { get { return installed + "  →  " + release; } }
        int Px(int value) { return (int)Math.Round(value * scale); }
        Font Face(int size, bool bold)
        {
            var font = new Font("Microsoft YaHei UI", Px(size), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            fonts.Add(font);
            return font;
        }

        internal WizardForm(bool removal, Func<long> previewTime = null)
        {
            remove = removal;
            this.previewTime = previewTime;
            ExitCode = 2; // closed before confirmation
            var assembly = Assembly.GetExecutingAssembly();
            Version v = assembly.GetName().Version;
            release = v.ToString(v.Build > 0 ? 3 : 2);
            using (Stream stream = assembly.GetManifestResourceStream("ShyHorse.png"))
            using (Image image = Image.FromStream(stream)) logo = new Bitmap(image);
            using (Stream stream = assembly.GetManifestResourceStream("Mafu.ico"))
            using (var icon = new Icon(stream, 128, 128)) logoIcon = (Icon)icon.Clone();

            Icon = logoIcon;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Surface;
            ForeColor = Ivory;
            DoubleBuffered = true;
            animation.Tick += delegate {
                if (elapsed.ElapsedMilliseconds >= WelcomeMotion.Duration) animation.Stop();
                Invalidate(new Rectangle(1, Px(116), ClientSize.Width - 2, Px(269)));
            };
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            using (var g = CreateGraphics())
                scale = Math.Max(.78f, Math.Min(g.DpiX / 96f,
                    Math.Min((area.Width - 32) / 664f, (area.Height - 2 * SystemInformation.CaptionHeight - 22) / 516f)));
            ClientSize = new Size(Px(664), Px(516));
            regular = Face(14, false);
            hint = Face(13, false);
            option = Face(15, false);
            headline = Face(22, true);
            hero = Face(25, true);
            banner = Face(17, true);
            active = Face(14, true);
            number = Face(12, false);
            Font = regular;
            body.Bounds = new Rectangle(Px(32), Px(121), Px(600), Px(314));
            body.BackColor = Surface;
            Controls.Add(body);
            cancel = Command("取消", false);
            previous = Command("上一步", false);
            next = Command("下一步", true);
            cancel.Click += delegate { Close(); };
            previous.Click += delegate { ShowPage(Page == Step.Options ? Step.Welcome : Step.Options); };
            next.Click += delegate {
                switch (Page)
                {
                    case Step.Welcome: ShowPage(Step.Options); break;
                    case Step.Options: ShowPage(Step.Confirm); break;
                    case Step.Confirm: RunConfirmed(); break;
                    case Step.Done: case Step.Error: Close(); break;
                }
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (Page == Step.Working && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            };
            ShowPage(Step.Checking);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                animation.Dispose();
                if (welcome != null) { welcome.Dispose(); welcome = null; }
            }
            base.Dispose(disposing);
            if (!disposing) return;
            foreach (var font in fonts) font.Dispose();
            fonts.Clear();
            if (logo != null) logo.Dispose();
            if (logoIcon != null) logoIcon.Dispose();
        }

        internal void Initialize(string previousVersion, bool weasel, bool data, bool allowed, string reason)
        {
            installed = previousVersion;
            hasHost = weasel;
            hasData = data;
            canRemoveHost = allowed && weasel;
            hostReason = reason;
            Choices.Recommended = !hasData;
            ShowPage(remove ? Step.Options : Step.Welcome);
        }

        private async void RunConfirmed()
        {
            ShowPage(Step.Working);
            try
            {
                // Capture the UI synchronization context before starting PowerShell.
                var updates = new Progress<KeyValuePair<int, string>>(item => {
                    if (IsDisposed || Page != Step.Working) return;
                    progress = Math.Max(progress, Math.Min(100, item.Key));
                    task.Text = item.Value;
                    bar.Invalidate();
                });
                IProgress<KeyValuePair<int, string>> reporter = updates;
                await Task.Run(() => Apply(Choices, (p, text) => reporter.Report(new KeyValuePair<int, string>(p, text))));
                if (IsDisposed) return;
                ExitCode = 0;
                ShowPage(Step.Done);
            }
            catch (Exception e) { if (!IsDisposed) Fail(e); }
        }

        internal void Fail(Exception error)
        {
            ExitCode = 1;
            ShowPage(Step.Error);
            Heading(Verb + "未完成", error.Message);
        }

        Button Command(string label, bool primary)
        {
            var button = new Button {
                Text = label, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
                BackColor = primary ? ColorOf(0x143B44, SystemColors.Highlight) : Raised,
                ForeColor = primary && Contrast ? SystemColors.HighlightText : primary ? Ivory : Gold,
                Font = primary ? active : regular, Size = new Size(Px(primary ? 108 : 80), Px(38))
            };
            button.FlatAppearance.BorderColor = primary ? Gold : Rule;
            if (!Contrast)
            {
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(19, 64, 75);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(9, 42, 53);
            }
            Controls.Add(button);
            return button;
        }

        void ShowPage(Step page)
        {
            animation.Stop();
            if (page == Step.Welcome && !Contrast && (Visible || previewTime != null))
            {
                if (welcome == null) welcome = new WelcomeMotion(logo, Px(246));
                elapsed.Restart();
                if (previewTime == null) animation.Start();
            }
            Page = page;
            Text = "马头输入法 · " + Verb + "向导";
            AccessibleName = page == Step.Welcome ? "欢迎" + Verb + "马头输入法" :
                page == Step.Done ? Verb + "完成" : Text;
            AccessibleDescription = page == Step.Done && remove ? "期待你下次再次使用马头输入法" : "";
            SuspendLayout();
            body.SuspendLayout();
            while (body.Controls.Count > 0) body.Controls[0].Dispose();
            body.AutoScrollPosition = Point.Empty;
            body.Visible = page != Step.Welcome && page != Step.Done;
            top = Px(10);
            if (page == Step.Checking) Heading("正在检查安装环境", "请稍候…");
            if (page == Step.Options) OptionsPage();
            if (page == Step.Confirm) ConfirmPage();
            if (page == Step.Working)
            {
                top += Px(28);
                Heading("正在" + Verb + "马头输入法", "请稍候，向导完成后会显示结果。");
                bar = new Panel { BackColor = Inner, Bounds = new Rectangle(0, top + Px(10), BodyWidth, Px(10)) };
                bar.Paint += delegate(object sender, PaintEventArgs e) {
                    using (var brush = new SolidBrush(Cyan))
                        e.Graphics.FillRectangle(brush, 0, 0, bar.Width * progress / 100, bar.Height);
                };
                body.Controls.Add(bar);
                task = Caption("正在准备…", regular, Cyan, 0, bar.Bottom + Px(15));
            }
            bool backward = page == Step.Confirm || (!remove && page == Step.Options);
            cancel.Visible = page == Step.Options || page == Step.Welcome || page == Step.Confirm;
            previous.Visible = backward;
            next.Visible = page != Step.Working && page != Step.Checking;
            cancel.FlatAppearance.BorderSize = 0;
            cancel.ForeColor = Muted;
            int y = Px(464);
            next.Location = new Point(Px(532), y);
            previous.Location = new Point(Px(443), y);
            cancel.Location = new Point(Px(backward ? 354 : 443), y);
            next.Text = page == Step.Confirm ? (remove ? (Choices.Erase ? "卸载并删除" : "确认卸载") : "开始" + Verb)
                : page == Step.Done ? "完成" : page == Step.Error ? "关闭" : "下一步";
            bool danger = page == Step.Confirm && remove && (Choices.Erase || Choices.RemoveHost);
            next.BackColor = ColorOf(danger ? 0x342024 : 0x143B44, SystemColors.Highlight);
            next.ForeColor = Contrast ? SystemColors.HighlightText : danger ? Warning : Ivory;
            next.FlatAppearance.BorderColor = danger ? Warning : Gold;
            AcceptButton = remove && page == Step.Confirm ? null : next;
            CancelButton = page == Step.Working || page == Step.Checking ? null :
                page == Step.Done || page == Step.Error ? next : cancel;
            body.ResumeLayout(true);
            ResumeLayout(true);
            if (page == Step.Confirm && remove) ActiveControl = cancel;
            else if (page == Step.Options && !Upgrade) body.SelectNextControl(null, true, true, true, true);
            else if (page != Step.Working && page != Step.Checking) ActiveControl = next;
            Invalidate();
        }

        int BodyWidth { get { return body.Width - SystemInformation.VerticalScrollBarWidth; } }
        Label Caption(string text, Font face, Color color, int x, int y)
        {
            var caption = new Label {
                Text = text, AutoSize = true, UseMnemonic = false, Location = new Point(x, y),
                Font = face, ForeColor = color, MaximumSize = new Size(BodyWidth - x, 0)
            };
            body.Controls.Add(caption);
            caption.Size = caption.GetPreferredSize(caption.MaximumSize);
            return caption;
        }

        void Heading(string title, string note)
        {
            top = Caption(title, headline, Ivory, 0, top).Bottom + Px(9);
            top = Caption(note, regular, Muted, 0, top).Bottom + Px(19);
        }

        void Divider()
        {
            body.Controls.Add(new Panel { BackColor = Inner, Bounds = new Rectangle(0, top, BodyWidth, 1) });
        }

        // Keep native checkbox input and accessibility, drawing only the
        // indicator and caption. High contrast uses the system renderer.
        sealed class Choice : CheckBox
        {
            internal int Side;
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Contrast) { base.OnPaint(e); return; }
                var g = e.Graphics;
                int y = (Height - Side) / 2;
                g.Clear(Surface);
                using (var brush = new SolidBrush(Checked ? Gold : Color.FromArgb(52,56,56)))
                    g.FillRectangle(brush, 0, y, Side, Side);
                using (var pen = new Pen(Checked ? Gold : Enabled ? Muted : Rule))
                    g.DrawRectangle(pen, 0, y, Side - 1, Side - 1);
                if (Checked)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var pen = new Pen(Raised, Side * .14f))
                        g.DrawLines(pen, new[] { new PointF(Side*.2f, y+Side*.52f),
                            new PointF(Side*.41f, y+Side*.73f), new PointF(Side*.8f, y+Side*.25f) });
                }
                int left = Side * 5 / 3;
                var rect = new Rectangle(left, 0, Width - left, Height);
                Write(g, Text, Font, Enabled ? Gold : Muted, rect);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, rect, Ivory, Surface);
            }
        }

        void Option(string title, string note, bool value, bool enabled, Action<bool> set)
        {
            Divider();
            var choice = new Choice {
                Text = title, Side = Px(18), Font = option, ForeColor = Gold, Checked = value,
                Enabled = enabled, AccessibleDescription = note, UseMnemonic = false,
                Size = new Size(BodyWidth - Px(3), Math.Max(Px(24), option.Height + Px(3))),
                Location = new Point(Px(3), top + Px(14)), Cursor = enabled ? Cursors.Hand : Cursors.Default
            };
            choice.CheckedChanged += delegate { set(choice.Checked); };
            body.Controls.Add(choice);
            top = choice.Bottom + Px(6);
            if (!string.IsNullOrEmpty(note)) top = Caption(note, hint, Muted, Px(30), top).Bottom;
            top += Px(16);
        }

        void Line(string key, string value, bool warn = false)
        {
            Divider();
            int y = top + Px(11);
            var label = Caption(key, regular, Muted, 0, y);
            var detail = Caption(value, regular, warn ? Warning : Ivory, Px(116), y);
            top = Math.Max(label.Bottom, detail.Bottom) + Px(11);
        }

        void OptionsPage()
        {
            if (remove)
            {
                Heading("卸载马头输入法", "将移除马头输入法、对局候选窗和对应的 Windows 输入法入口。");
                Option("同时删除个人词库和设置", "默认保留，方便以后重装。删除后无法恢复。",
                    Choices.Erase, true, value => Choices.Erase = value);
                string note = canRemoveHost ? "" : !hasHost ? "未检测到小狼毫。" :
                    string.IsNullOrWhiteSpace(hostReason) ? "小狼毫可能仍由其他输入方案使用，将予以保留。" : hostReason;
                Option("同时卸载小狼毫", note, Choices.RemoveHost, canRemoveHost, value => Choices.RemoveHost = canRemoveHost && value);
            }
            else if (Upgrade)
            {
                Heading("发现已安装的马头输入法", "可以直接升级，无需先卸载旧版。");
                Line("版本", Versions);
                Line("个人词库", "保留已有词条、排序和分段");
                Line("推荐词库", "完整未改动的旧版推荐库将精简为 1 条，已编辑的词库保留");
                Line("输入法设置", "保留已有配置和登录启动选项");
            }
            else
            {
                Heading("安装选项", hasHost ? "已安装小狼毫，向导会直接使用现有版本。" :
                    "未检测到小狼毫。向导将从 Rime 官方下载、校验并安装小狼毫 0.18.0。");
                Option("安装推荐词库", hasData ? "检测到保留的个人词库，将继续使用，不重复导入。" :
                    "仅含 1 条示例「你家里人身体健康 → 你加里仁身体健康」，可编辑或删除。",
                    Choices.Recommended, !hasData, value => Choices.Recommended = value);
                Option("登录 Windows 时启动对局候选窗", "取消勾选后，可从开始菜单手动启动。",
                    Choices.Startup, true, value => Choices.Startup = value);
            }
        }

        void ConfirmPage()
        {
            Heading("确认" + Verb + "马头输入法", remove && Choices.Erase ?
                "个人词库和设置将被永久删除，请再次确认。" : "请核对以下内容。Windows 可能会请求管理员授权。");
            if (remove) Line("移除内容", "马头输入法及对局候选窗");
            else Line("程序目录", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MatouInput"));
            Line("小狼毫", remove ? (Choices.RemoveHost ? "同时卸载" : hasHost ? "保留" : "未安装") :
                hasHost ? "复用现有版本" : "下载并安装 0.18.0", remove && Choices.RemoveHost);
            if (remove || Upgrade)
            {
                Line("词库和设置", Choices.Erase ? "永久删除马头输入法的个人数据" : "全部保留", Choices.Erase);
                if (Upgrade) Line("软件版本", Versions);
            }
            else
            {
                Line("推荐词库", hasData ? "保留原有词库" : Choices.Recommended ? "安装，可在设置中编辑" : "不安装，仅创建空白个人词库");
                Line("对局候选窗", Choices.Startup ? "登录时自动启动" : "手动启动");
            }
        }

        static void Write(Graphics g, string text, Font face, Color ink, Rectangle area,
            TextFormatFlags align = TextFormatFlags.Left)
        {
            TextRenderer.DrawText(g, text, face, area, ink, align | TextFormatFlags.NoPadding |
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var head = new Rectangle(0, 0, ClientSize.Width, Px(66));
            using (var brush = new LinearGradientBrush(head, ColorOf(0x102D3B, Surface), ColorOf(0x061723, Surface), 15f))
                g.FillRectangle(brush, head);
            g.DrawImage(logo, new Rectangle(Px(23), Px(13), Px(40), Px(40)));
            Write(g, "马头输入法", banner, Ivory, new Rectangle(Px(73), 0, Px(104), head.Height));
            Write(g, "/", banner, Gold, new Rectangle(Px(170), 0, Px(14), head.Height));
            Write(g, Verb + "向导", banner, Ivory, new Rectangle(Px(188), 0, Px(135), head.Height));
            Write(g, release, hint, Gold, new Rectangle(Px(500), 0, Px(140), head.Height), TextFormatFlags.Right);
            if (Page != Step.Checking && Page != Step.Error) PaintSteps(g);
            if (Page == Step.Welcome || Page == Step.Done) PaintPoster(g);
            using (var brush = new SolidBrush(Raised))
                g.FillRectangle(brush, 0, Px(449), Width, Height);
            using (var pen = new Pen(Rule))
            {
                g.DrawLine(pen, 0, head.Bottom, ClientSize.Width, head.Bottom);
                g.DrawLine(pen, 0, Px(449), ClientSize.Width, Px(449));
                g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            }
        }

        void PaintSteps(Graphics g)
        {
            string[] labels = { "欢迎", Upgrade ? "版本检查" : Verb + "选项", "确认" + Verb, "正在" + Verb, "完成" };
            int start = remove ? 1 : 0;
            int step = (int)Page - (int)Step.Welcome;
            int pitch = Px(544) / (4 - start);
            using (var connector = new Pen(ColorOf(0x35525B, Muted)))
            for (int i = start; i < labels.Length; i++)
            {
                int x = Px(32) + (i - start) * pitch;
                bool passed = i < step, current = i == step;
                Color color = passed ? Cyan : current ? Gold : Muted;
                var circle = new Rectangle(x, Px(86), Px(23), Px(23));
                if (current)
                    using (var fill = new SolidBrush(ColorOf(0x2B2C27, Surface))) g.FillEllipse(fill, circle);
                using (var pen = new Pen(color)) g.DrawEllipse(pen, circle);
                Write(g, passed ? "✓" : (i + 1 - start).ToString(), number, color, circle, TextFormatFlags.HorizontalCenter);
                var rect = new Rectangle(circle.Right + Px(8), circle.Top, Px(70), circle.Height);
                Write(g, labels[i], current ? active : hint, color, rect);
                if (i < 4)
                {
                    int y = circle.Top + circle.Height / 2;
                    g.DrawLine(connector, rect.Left + Px(labels[i].Length * 14 + 6), y, x + pitch - Px(12), y);
                }
            }
        }

        void PaintPoster(Graphics g)
        {
            bool farewell = Page == Step.Done && remove;
            if (!Contrast)
            {
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(Px(28), Px(114), Px(608), Px(310));
                    using (var glow = new PathGradientBrush(path))
                    {
                        glow.CenterColor = Color.FromArgb(16, 47, 61);
                        glow.SurroundColors = new[] { Surface };
                        g.FillPath(glow, path);
                    }
                }
            }
            int side = Px(farewell ? 218 : 246);
            var bounds = new Rectangle((ClientSize.Width - side) / 2, Px(128), side, side);
            if (Page == Step.Welcome && welcome != null)
                welcome.Paint(g, bounds, previewTime == null ? elapsed.ElapsedMilliseconds : previewTime());
            else g.DrawImage(logo, bounds);
            string caption = Page == Step.Welcome ? "欢迎" + Verb + "马头输入法" : Verb + "完成";
            Write(g, caption, hero, ColorOf(0xF3DFB3, Ivory), new Rectangle(0, Px(138) + side, ClientSize.Width, Px(38)),
                TextFormatFlags.HorizontalCenter);
            if (farewell)
                Write(g, "期待你下次再次使用马头输入法", option, Ivory, new Rectangle(0, Px(393), ClientSize.Width, Px(24)),
                    TextFormatFlags.HorizontalCenter);
        }
    }
}
