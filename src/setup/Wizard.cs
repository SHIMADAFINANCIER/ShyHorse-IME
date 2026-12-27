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
                            if (backend.CanStartTutorial) form.OpenTutorial = () => Task.Run(() => backend.StartTutorial());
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
        internal Func<Task> OpenTutorial;
        internal readonly WizardOptions Choices = new WizardOptions();

        static readonly bool Contrast = SystemInformation.HighContrast;
        static readonly Color Surface = ColorOf(0x04141E, SystemColors.Window);
        static readonly Color Raised = ColorOf(0x081C28, SystemColors.Window);
        static readonly Color Gold = ColorOf(0xE2C17F, SystemColors.WindowText);
        static readonly Color SloganLight = ColorOf(0xFFE8B4, SystemColors.WindowText);
        static readonly Color SloganShade = ColorOf(0xC19148, SystemColors.WindowText);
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
        readonly Choice acknowledged;
        Choice tutorial;
        readonly LinkLabel noticeLink;
        const string NoticeTitle = "使用须知与免责声明";
        const string ConsentText = "我已阅读、理解并同意";
        const int StepTop = 86, StepDiameter = 23, FooterTop = 449;
        readonly Bitmap logo;
        readonly Timer animation = new Timer { Interval = 16 };
        readonly Stopwatch elapsed = new Stopwatch();
        readonly Func<long> previewTime;
        WelcomeMotion welcome;
        readonly Icon logoIcon;
        readonly List<Font> fonts = new List<Font>();
        readonly Font regular, hint, option, headline, hero, banner, active, number, slogan;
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
        Rectangle WelcomeArea
        {
            get { return Rectangle.FromLTRB(1, Px(StepTop) + Px(StepDiameter) + 1, ClientSize.Width - 1, Px(FooterTop)); }
        }
        Font Face(int size, bool bold)
        {
            var font = new Font("Microsoft YaHei UI", Px(size), bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
            fonts.Add(font);
            return font;
        }

        Font SloganFace()
        {
            // KaiTi is optional on Windows. Keep the standard Chinese UI font
            // as a fallback rather than allowing a silent Latin substitution.
            if (!Contrast)
            {
                try
                {
                    using (var family = new FontFamily("KaiTi"))
                    {
                        var font = new Font(family, Px(39), FontStyle.Bold, GraphicsUnit.Pixel);
                        fonts.Add(font);
                        return font;
                    }
                }
                catch (ArgumentException) { }
            }
            return Face(34, true);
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
                animation.Interval = Math.Max(16, WelcomeMotion.PauseRemaining(elapsed.ElapsedMilliseconds));
                Invalidate(WelcomeArea);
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
            if (!remove)
            {
                slogan = SloganFace();
                acknowledged = new Choice {
                    Text = ConsentText, AccessibleName = ConsentText + "《" + NoticeTitle + "》",
                    AccessibleDescription = "按 Tab 移至条款链接，按 Enter 查看全文。勾选后才能继续。",
                    Side = Px(17), BackColor = Raised, ForeColor = Gold, Font = regular,
                    UseMnemonic = false, Cursor = Cursors.Hand, TabIndex = 0,
                    Bounds = new Rectangle(Px(25), Px(465), Px(180), Px(36))
                };
                noticeLink = new LinkLabel {
                    Text = "《" + NoticeTitle + "》", AccessibleName = "查看" + NoticeTitle,
                    LinkColor = ColorOf(0x73D9D2, SystemColors.HotTrack), ActiveLinkColor = Gold,
                    LinkBehavior = LinkBehavior.AlwaysUnderline, BackColor = Raised, Font = regular,
                    TextAlign = ContentAlignment.MiddleLeft, TabIndex = 1, TabStop = true,
                    Bounds = new Rectangle(acknowledged.Right, Px(465), Px(190), Px(36))
                };
                acknowledged.CheckedChanged += delegate { if (Page == Step.Welcome) UpdateWelcomeAction(); };
                noticeLink.LinkClicked += delegate {
                    using (var reader = CreateNoticeDialog()) reader.ShowDialog(this);
                    acknowledged.Focus();
                };
                Controls.Add(acknowledged);
                Controls.Add(noticeLink);
            }
            cancel = Command("取消", false);
            previous = Command("上一步", false);
            next = Command("下一步", true);
            // FlatStyle.Flat otherwise draws disabled text in black on dark blue.
            next.Paint += delegate(object sender, PaintEventArgs e) {
                if (next.Enabled || Contrast) return;
                var r = next.ClientRectangle;
                e.Graphics.Clear(Raised);
                using (var pen = new Pen(Inner)) e.Graphics.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
                Write(e.Graphics, next.Text, active, Muted, r, TextFormatFlags.HorizontalCenter);
            };
            cancel.Click += delegate { Close(); };
            previous.Click += delegate { ShowPage(Page == Step.Options ? Step.Welcome : Step.Options); };
            next.Click += delegate {
                if (!remove && !acknowledged.Checked &&
                    (Page == Step.Welcome || Page == Step.Options || Page == Step.Confirm)) return;
                switch (Page)
                {
                    case Step.Welcome: ShowPage(Step.Options); break;
                    case Step.Options: ShowPage(Step.Confirm); break;
                    case Step.Confirm: RunConfirmed(); break;
                    case Step.Done: Finish(); break;
                    case Step.Error: Close(); break;
                }
            };
            FormClosing += delegate(object sender, FormClosingEventArgs e) {
                if (Page == Step.Working && e.CloseReason == CloseReason.UserClosing) e.Cancel = true;
            };
            ShowPage(Step.Checking);
        }

        void TutorialHint(string text)
        {
            Controls.Add(new Label {
                Text = text, BackColor = Raised, ForeColor = Muted, Font = regular,
                TextAlign = ContentAlignment.MiddleLeft, Bounds = new Rectangle(Px(25), Px(453), Px(491), Px(58))
            });
        }

        void TutorialOption()
        {
            if (OpenTutorial == null)
            {
                TutorialHint("从开始菜单打开「马头输入法游戏候选窗」，\r\n再右键托盘马头图标，选择「新手教程」。");
                return;
            }
            tutorial = new Choice {
                Text = "完成后打开新手教程", Checked = !Upgrade,
                AccessibleDescription = "推荐", RecommendationFont = banner,
                Side = Px(17), BackColor = Raised, ForeColor = Gold, Font = regular,
                UseMnemonic = false, Cursor = Cursors.Hand, TabIndex = 0,
                Bounds = new Rectangle(Px(25), Px(465), Px(230), Px(36))
            };
            Controls.Add(tutorial);
        }

        async void Finish()
        {
            if (!next.Enabled) return;
            if (tutorial != null && tutorial.Checked)
            {
                next.Enabled = tutorial.Enabled = false;
                next.Text = "正在打开…";
                try { await OpenTutorial(); }
                catch (Exception)
                {
                    if (IsDisposed) return;
                    // Keep the successful installation and offer an explicit retry or exit.
                    next.Enabled = tutorial.Enabled = true;
                    next.Text = "重试";
                    if (!Controls.ContainsKey("tutorial-warning"))
                    {
                        tutorial.CheckedChanged += delegate { next.Text = tutorial.Checked ? "重试" : "完成"; };
                        Controls.Add(new Label {
                            Name = "tutorial-warning", Font = hint, BackColor = Raised, ForeColor = Warning,
                            Text = "未能确认教程已打开。可重试，\r\n或取消勾选后从托盘打开。",
                            Bounds = new Rectangle(Px(260), Px(455), Px(258), Px(54)),
                            TextAlign = ContentAlignment.MiddleLeft
                        });
                    }
                    return;
                }
            }
            if (!IsDisposed) Close();
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            // Escape dismisses the wizard without accepting the optional launch.
            if (Page == Step.Done && keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessDialogKey(keyData);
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
            if (!remove) acknowledged.Checked = false;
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

        // Reading the notice never opts the user in. No profile or registry writes.
        internal Form CreateNoticeDialog()
        {
            var dialog = new Form {
                Text = "马头输入法 · " + NoticeTitle, Icon = logoIcon, Font = regular,
                AutoScaleMode = AutoScaleMode.None, StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.FixedDialog, ShowInTaskbar = false,
                MinimizeBox = false, MaximizeBox = false, BackColor = Surface, ForeColor = Ivory,
                ClientSize = new Size(Px(620), Px(492))
            };
            var title = new Label {
                Text = NoticeTitle, Font = headline, ForeColor = Ivory,
                Bounds = new Rectangle(Px(26), Px(12), Px(568), Px(40)),
                TextAlign = ContentAlignment.MiddleLeft
            };
            var text = new Panel {
                AccessibleName = NoticeTitle + "全文", AutoScroll = true, BackColor = Surface,
                Bounds = new Rectangle(Px(26), Px(65), Px(568), Px(355))
            };
            int y = 0;
            Action<string> heading = name => {
                if (y != 0) y += Px(12);
                y = Caption(name, active, Gold, 0, y, text).Bottom + Px(5);
            };
            Action<string, string> section = (name, paragraph) => {
                heading(name);
                y = Caption(paragraph, regular, Ivory, 0, y, text).Bottom + Px(4);
            };
            Action<string> caution = paragraph => {
                y = Caption(paragraph, active, Warning, 0, y, text).Bottom + Px(4);
            };
            section("使用规范", "请遵守适用法律法规、游戏用户协议及社区规则。请勿利用替写或分段功能规避审核、刷屏、骚扰他人或传播违法违规内容。" +
                "请在发送前核对文字，并对自己发出的消息负责。");
            heading("责任限制");
            caution("因用户自行编辑、选择或发送的内容，或者违反相关法律法规、游戏用户协议及平台管理规则而导致的禁言、封号、账号限制、" +
                "虚拟财产损失、个人财产损失及其他相关后果，由用户依法自行承担。");
            caution("在适用法律允许的最大范围内，作者及贡献者不承担由上述行为引发的相关责任。法律规定不得免除或限制的责任，不受本声明影响。");
            section("兼容性与封号风险", "马头输入法通过 Windows 原生输入法框架和小狼毫（Rime）输入文字。" +
                "为定位候选窗，程序会识别前台进程名并获取窗口位置和大小。对局输入功能不读写游戏内存，不直接连接游戏服务器，" +
                "不使用键盘宏或鼠标宏。每条消息都需要你手动发送。作者已亲自测试并使用本输入法。系统或游戏更新可能影响兼容性。" +
                "账号处罚由游戏运营方依据《腾讯游戏许可及服务协议》及游戏规则判定。");
            caution("本项目无法保证不会被封号。");
            section("联网与分享", "日常输入在本机处理。使用词条广场时，搜索内容会发送给服务端。导入保存后会发送新增方案编号及本次随机编号，用于统计导入次数。" +
                "确认上传的词条会直接公开，请勿包含私人信息。词库名、快速输入、快捷键和拼音学习记录不会上传。" +
                "托盘程序默认定期向 GitHub 查询新版本，可在托盘菜单关闭自动检查。下载与安装需你确认。");
            section("用途与立场", "马头输入法最初由作者开发自用，现以开源形式发布，供日常文字输入、创意表达及技术交流使用。" +
                "本项目不表达特定立场，亦不支持利用本软件侮辱、攻击或骚扰他人。用户自行编写的词条及发送的消息均不代表作者或项目贡献者的观点。");
            section("项目归属", "马头输入法是个人独立开发的非官方项目，与 Riot Games、腾讯及《英雄联盟》运营团队无隶属或合作关系。" +
                "相关名称、商标和标识归各自权利人所有。");
            section("担保与责任", "本软件按现状提供。在适用法律允许的范围内，作者和贡献者不提供明示或默示担保。" +
                "有关担保和责任限制的完整条款见 GNU 通用公共许可证第 3 版（GPL-3.0）第 15 至 17 条。本须知不限制你依据该许可证享有的权利。");
            var paragraphs = new List<string>();
            foreach (Control part in text.Controls) paragraphs.Add(part.Text);
            text.AccessibleDescription = string.Join(Environment.NewLine, paragraphs);
            var hintLabel = new Label {
                Text = "滚动或按 Page Down 查看全文", Font = hint, ForeColor = Muted,
                Bounds = new Rectangle(Px(26), Px(437), Px(412), Px(38)),
                TextAlign = ContentAlignment.MiddleLeft
            };
            var close = new Button {
                Text = "返回向导", DialogResult = DialogResult.Cancel, TabIndex = 1,
                Font = active, BackColor = Raised, ForeColor = Gold, FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand, Bounds = new Rectangle(Px(486), Px(437), Px(108), Px(38))
            };
            close.FlatAppearance.BorderColor = Gold;
            dialog.Controls.AddRange(new Control[] { title, text, hintLabel, close });
            dialog.CancelButton = close;
            dialog.MouseWheel += delegate(object sender, MouseEventArgs e) {
                text.AutoScrollPosition = new Point(0, Math.Max(0, -text.AutoScrollPosition.Y - e.Delta * regular.Height / 40));
            };
            close.PreviewKeyDown += delegate(object sender, PreviewKeyDownEventArgs e) {
                if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) e.IsInputKey = true;
            };
            close.KeyDown += delegate(object sender, KeyEventArgs e) {
                int target = -text.AutoScrollPosition.Y;
                switch (e.KeyCode)
                {
                    case Keys.Up: target -= regular.Height; break;
                    case Keys.Down: target += regular.Height; break;
                    case Keys.PageUp: target -= text.Height - regular.Height; break;
                    case Keys.PageDown: target += text.Height - regular.Height; break;
                    case Keys.Home: target = 0; break;
                    case Keys.End: target = text.DisplayRectangle.Height; break;
                    default: return;
                }
                e.Handled = true;
                text.AutoScrollPosition = new Point(0, Math.Max(0, target));
            };
            dialog.ActiveControl = close;
            return dialog;
        }

        void UpdateWelcomeAction()
        {
            bool ready = acknowledged.Checked;
            next.Enabled = ready;
            AcceptButton = ready ? next : null;
            next.BackColor = ready ? ColorOf(0x143B44, SystemColors.Highlight) : Raised;
            next.FlatAppearance.BorderColor = ready ? Gold : Inner;
            next.Cursor = ready ? Cursors.Hand : Cursors.Default;
        }

        void ShowPage(Step page)
        {
            animation.Stop();
            if (page == Step.Welcome && !Contrast && (Visible || previewTime != null))
            {
                if (welcome == null) welcome = new WelcomeMotion(logo, Px(246));
                elapsed.Restart();
                animation.Interval = 16;
                if (previewTime == null) animation.Start();
            }
            Page = page;
            Text = "马头输入法 · " + Verb + "向导";
            AccessibleName = page == Step.Welcome ? "欢迎" + Verb + "马头输入法" :
                page == Step.Done ? Verb + "完成" : Text;
            AccessibleDescription = page == Step.Welcome ? WelcomeMotion.LeftLine + "，" + WelcomeMotion.RightLine :
                page == Step.Done && remove ? "期待你下次再次使用马头输入法" : "";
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
                Heading("正在" + Verb + "马头输入法", remove ? "请稍候，向导完成后会显示结果。" :
                    "如弹出权限请求，请核对程序名称后点击「确定」或「是」。");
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
            if (!remove) acknowledged.Visible = noticeLink.Visible = page == Step.Welcome;
            if (page == Step.Done && !remove) TutorialOption();
            next.Visible = page != Step.Working && page != Step.Checking;
            next.Enabled = true;
            next.Cursor = Cursors.Hand;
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
            if (page == Step.Welcome) UpdateWelcomeAction();
            CancelButton = page == Step.Working || page == Step.Checking || page == Step.Done ? null :
                page == Step.Error ? next : cancel;
            body.ResumeLayout(true);
            ResumeLayout(true);
            if (page == Step.Welcome) ActiveControl = acknowledged;
            else if (page == Step.Confirm && remove) ActiveControl = cancel;
            else if (page == Step.Options && !Upgrade) body.SelectNextControl(null, true, true, true, true);
            else if (page != Step.Working && page != Step.Checking) ActiveControl = next;
            Invalidate();
        }

        int BodyWidth { get { return body.Width - SystemInformation.VerticalScrollBarWidth; } }
        Label Caption(string text, Font face, Color color, int x, int y, Panel parent = null)
        {
            parent = parent ?? body;
            var caption = new Label {
                Text = text, AutoSize = true, UseMnemonic = false, Location = new Point(x, y),
                Font = face, ForeColor = color, MaximumSize = new Size(parent.Width - SystemInformation.VerticalScrollBarWidth - x, 0)
            };
            parent.Controls.Add(caption);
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
            internal Font RecommendationFont;

            void DrawRecommendation(Graphics g, int x)
            {
                x += Side / 3;
                Write(g, "推荐", RecommendationFont, ColorOf(0xFF6F67, SystemColors.WindowText),
                    new Rectangle(x, 0, Width - x, Height));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                if (Contrast)
                {
                    base.OnPaint(e);
                    if (RecommendationFont != null) DrawRecommendation(g, GetPreferredSize(Size.Empty).Width);
                    return;
                }
                int y = (Height - Side) / 2;
                g.Clear(BackColor);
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
                if (RecommendationFont != null)
                    DrawRecommendation(g, left + TextRenderer.MeasureText(g, Text, Font, Size.Empty,
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, rect, Ivory, Surface);
            }
        }

        void Option(string title, string note, bool value, bool enabled, Action<bool> set, bool recommended = false)
        {
            Divider();
            var choice = new Choice {
                Text = title, Side = Px(18), Font = option, ForeColor = Gold, Checked = value,
                Enabled = enabled, AccessibleDescription = recommended ? "推荐。" + note : note, UseMnemonic = false,
                RecommendationFont = recommended ? banner : null,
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
                Option("同时删除个人词库和设置", "默认保留。勾选后删除手动词库和设置，保留普通拼音学习记录。",
                    Choices.Erase, true, value => Choices.Erase = value);
                string note = canRemoveHost ? "" : !hasHost ? "未检测到小狼毫。" :
                    string.IsNullOrWhiteSpace(hostReason) ? "小狼毫可能仍由其他输入方案使用，将予以保留。" : hostReason;
                Option("同时卸载小狼毫", note, Choices.RemoveHost, canRemoveHost, value => Choices.RemoveHost = canRemoveHost && value);
            }
            else if (Upgrade)
            {
                Heading("发现已安装的马头输入法", "可以直接升级，无需先卸载旧版。");
                Line("版本", Versions);
                Line("个人词库", "保留已有词条、排序、分段和普通拼音学习记录");
                Line("推荐词库", "未改动的旧版推荐示例将更新，个人词条和已编辑的内容保留");
                Line("输入法设置", "保留已有配置和登录启动选项");
            }
            else
            {
                Heading("安装选项", hasHost ? "已安装小狼毫，向导会直接使用现有版本。" :
                    "未检测到小狼毫。将校验并安装内置的小狼毫 0.18.0，无需联网。");
                Option("安装推荐词库", hasData ? "检测到保留的个人词库，将继续使用，不重复导入。" :
                    "仅含 1 条示例「你家里人身体健康 → 你｜+｜里人｜身体健康」，可编辑或删除。",
                    Choices.Recommended, !hasData, value => Choices.Recommended = value);
                Option("登录 Windows 时启动对局候选窗", "取消勾选后，每次登录都需手动启动，否则会影响对局候选窗的正常使用。",
                    Choices.Startup, true, value => Choices.Startup = value, true);
            }
        }

        void ConfirmPage()
        {
            Heading("确认" + Verb + "马头输入法", remove && Choices.Erase ?
                "个人词库和设置将被永久删除，请再次确认。" : "请核对以下内容。Windows 可能会请求管理员授权。");
            if (remove) Line("移除内容", "马头输入法及对局候选窗");
            else Line("程序目录", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MatouInput"));
            Line("小狼毫", remove ? (Choices.RemoveHost ? "同时卸载" : hasHost ? "保留" : "未安装") :
                hasHost ? "复用现有版本" : "离线安装内置版本 0.18.0", remove && Choices.RemoveHost);
            if (remove || Upgrade)
            {
                Line("词库和设置", Choices.Erase ? "删除手动词库和设置，保留普通拼音学习记录" : "全部保留", Choices.Erase);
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
            Write(g, release + " 正式版", hint, Gold, new Rectangle(Px(500), 0, Px(140), head.Height), TextFormatFlags.Right);
            if (Page != Step.Checking && Page != Step.Error) PaintSteps(g);
            if (Page == Step.Welcome || Page == Step.Done) PaintPoster(g);
            using (var brush = new SolidBrush(Raised))
                g.FillRectangle(brush, 0, Px(FooterTop), Width, Height);
            using (var pen = new Pen(Rule))
            {
                g.DrawLine(pen, 0, head.Bottom, ClientSize.Width, head.Bottom);
                g.DrawLine(pen, 0, Px(FooterTop), ClientSize.Width, Px(FooterTop));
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
                var circle = new Rectangle(x, Px(StepTop), Px(StepDiameter), Px(StepDiameter));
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

        void PaintSlogan(Graphics g, long time, float centerY)
        {
            // Both columns stay upright and mirror each other. Only the fade
            // is staggered, independent of the horse's vertical movement.
            float slide = WelcomeMotion.SloganProgress(time, 0);
            if (slide <= 0) return;
            float x = Px(28) + Px(92) * slide;
            var saved = g.Save();
            try
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var format = new StringFormat { Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                for (int i = 0; i < WelcomeMotion.LeftLine.Length; ++i)
                {
                    int alpha = (int)Math.Round(255 * WelcomeMotion.SloganProgress(time, i));
                    if (alpha == 0) continue;
                    float y = centerY + (i - (WelcomeMotion.LeftLine.Length - 1) * .5f) * Px(50);
                    using (var ink = new LinearGradientBrush(new PointF(0, y - slogan.Size * .5f),
                        new PointF(0, y + slogan.Size * .5f),
                        Color.FromArgb(alpha, SloganLight), Color.FromArgb(alpha, SloganShade)))
                    {
                        g.DrawString(WelcomeMotion.LeftLine[i].ToString(), slogan, ink, x, y, format);
                        g.DrawString(WelcomeMotion.RightLine[i].ToString(), slogan, ink, ClientSize.Width - x, y, format);
                    }
                }
            }
            finally { g.Restore(saved); }
        }

        void PaintPoster(Graphics g)
        {
            bool opening = Page == Step.Welcome;
            bool farewell = Page == Step.Done && remove;
            // Center the badge and caption as a single block between the steps and footer.
            var area = WelcomeArea;
            int side = Px(farewell ? 218 : 246);
            int gap = Px(2), captionHeight = Px(38);
            int y = opening ? area.Top + (area.Height - side - gap - captionHeight) / 2 : Px(128);
            var bounds = new Rectangle((ClientSize.Width - side) / 2, y, side, side);
            if (!Contrast)
            {
                using (var path = new GraphicsPath())
                {
                    int glowTop = opening ? area.Top + (area.Height - Px(310)) / 2 : Px(114);
                    path.AddEllipse(Px(28), glowTop, Px(608), Px(310));
                    using (var glow = new PathGradientBrush(path))
                    {
                        glow.CenterColor = Color.FromArgb(16, 47, 61);
                        glow.SurroundColors = new[] { Surface };
                        g.FillPath(glow, path);
                    }
                }
            }
            if (opening)
            {
                long time = welcome == null ? WelcomeMotion.Duration :
                    previewTime == null ? elapsed.ElapsedMilliseconds : previewTime();
                if (welcome != null) welcome.Paint(g, bounds, time);
                else g.DrawImage(logo, bounds);
                PaintSlogan(g, time, bounds.Top + side * .5f);
            }
            else g.DrawImage(logo, bounds);
            string caption = opening ? "欢迎" + Verb + "马头输入法" : Verb + "完成";
            int captionTop = opening ? bounds.Bottom + gap : Px(138) + side;
            Write(g, caption, hero, ColorOf(0xF3DFB3, Ivory), new Rectangle(0, captionTop, ClientSize.Width, captionHeight),
                TextFormatFlags.HorizontalCenter);
            if (farewell)
                Write(g, "期待你下次再次使用马头输入法", option, Ivory, new Rectangle(0, Px(393), ClientSize.Width, Px(24)),
                    TextFormatFlags.HorizontalCenter);
        }
    }
}
