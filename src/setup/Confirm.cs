using System;
using System.Drawing;
using System.Windows.Forms;

namespace Mafu.Setup
{
    public static class Confirm
    {
        static readonly bool HighContrast = SystemInformation.HighContrast;
        static readonly Color Surface = HighContrast ? SystemColors.Window : Color.FromArgb(4, 20, 30);
        static readonly Color Inset = HighContrast ? SystemColors.Window : Color.FromArgb(10, 36, 48);
        static readonly Color Ink = HighContrast ? SystemColors.WindowText : Color.FromArgb(238, 232, 215);
        static readonly Color Muted = HighContrast ? Ink : Color.FromArgb(187, 197, 194);
        static readonly Color Gold = HighContrast ? Ink : Color.FromArgb(227, 194, 127);

        static Label Caption(Control parent, string text, Font font, Color color, int x, int y, int width)
        {
            var label = new Label {
                Text = text, Font = font, ForeColor = color, UseMnemonic = false,
                AutoSize = true, MaximumSize = new Size(Math.Max(1, width), 0),
                Location = new Point(x, y)
            };
            parent.Controls.Add(label);
            label.Size = label.GetPreferredSize(label.MaximumSize);
            return label;
        }

        static Button Command(string text, bool primary)
        {
            var button = new Button {
                Text = text, DialogResult = primary ? DialogResult.OK : DialogResult.Cancel,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, UseVisualStyleBackColor = false,
                BackColor = primary ? (HighContrast ? SystemColors.Highlight : Color.FromArgb(8, 64, 79)) : Inset,
                ForeColor = primary && HighContrast ? SystemColors.HighlightText : Ink
            };
            button.FlatAppearance.BorderColor = HighContrast ? Ink :
                (primary ? Color.FromArgb(8, 200, 203) : Color.FromArgb(169, 134, 70));
            if (!HighContrast)
            {
                button.FlatAppearance.MouseOverBackColor = Color.FromArgb(11, 81, 93);
                button.FlatAppearance.MouseDownBackColor = Color.FromArgb(7, 47, 61);
            }
            return button;
        }

        // Return 0 for dismissal, 1 for the Mafu profile, 2 for both components.
        public static int Ask(bool canRemoveHost, string reason)
        {
            using (var icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath))
            using (var logo = icon == null ? null : icon.ToBitmap())
            using (var normal = new Font("Microsoft YaHei UI", 10f))
            using (var bold = new Font(normal, FontStyle.Bold))
            using (var title = new Font(normal.FontFamily, 14f, FontStyle.Bold))
            using (var dialog = new Form {
                Text = "卸载马头输入法", Icon = icon, BackColor = Surface, Font = normal,
                FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterScreen,
                MinimizeBox = false, MaximizeBox = false, AutoScaleMode = AutoScaleMode.None
            })
            {
                float scale;
                using (Graphics g = dialog.CreateGraphics()) scale = g.DpiX / 96f;
                Func<int, int> px = n => (int)Math.Round(scale * n);
                var bounds = Screen.FromControl(dialog).WorkingArea;
                int pad = px(24), gap = px(10);
                int width = Math.Min(px(452), bounds.Width - px(32));
                var body = new Panel { Width = width };
                dialog.Controls.Add(body);
                int usable = width - pad * 2;
                int side = px(42);
                var badge = new PictureBox {
                    Image = logo, SizeMode = PictureBoxSizeMode.Zoom,
                    Bounds = new Rectangle(pad, pad, side, side)
                };
                body.Controls.Add(badge);
                int left = badge.Right + px(14);
                Label heading = Caption(body, "卸载马头输入法？", title, Gold, left, pad, width - left - pad);
                Label message = Caption(body, "将移除 Windows 输入法列表中的马头输入法入口和对应的输入方案。",
                    normal, Muted, left, heading.Bottom + px(5), width - left - pad);

                var option = new Panel {
                    BackColor = Inset,
                    Location = new Point(pad, Math.Max(message.Bottom, badge.Bottom) + px(20)),
                    Width = usable
                };
                body.Controls.Add(option);
                int inset = px(15);
                var alsoRemove = new CheckBox {
                    Text = "同时移除小狼毫", Font = bold, ForeColor = Ink, AutoSize = true,
                    Visible = canRemoveHost, Checked = canRemoveHost, Cursor = Cursors.Hand,
                    Location = new Point(inset, inset), TabIndex = 0
                };
                option.Controls.Add(alsoRemove);
                alsoRemove.Size = alsoRemove.GetPreferredSize(Size.Empty);
                Control action = alsoRemove;
                if (!canRemoveHost)
                    action = Caption(option, "保留小狼毫", bold, Ink, inset, inset, usable - inset * 2);
                string note = canRemoveHost ? "如果还要使用小狼毫，请取消勾选。" :
                    (string.IsNullOrWhiteSpace(reason) ? "其他输入方案可能仍在使用小狼毫。" : reason.Trim());
                int noteLeft = canRemoveHost ? inset + px(19) : inset;
                Label detail = Caption(option, note, normal, Muted, noteLeft, action.Bottom + px(5),
                    usable - noteLeft - inset);
                option.Height = detail.Bottom + inset;

                var remove = Command("卸载", true);
                var cancel = Command("取消", false);
                int buttonWidth = px(92), buttonHeight = Math.Max(px(36), normal.Height + px(12));
                int bottom = buttonHeight + pad * 2;
                int bodyHeight = Math.Min(option.Bottom, bounds.Height - bottom - SystemInformation.CaptionHeight - px(30));
                dialog.ClientSize = new Size(width, bodyHeight + bottom);
                body.Size = new Size(width, bodyHeight);
                body.AutoScroll = bodyHeight < option.Bottom;
                int row = bodyHeight + pad;
                cancel.Bounds = new Rectangle(width - pad - buttonWidth, row, buttonWidth, buttonHeight);
                remove.Bounds = new Rectangle(cancel.Left - gap - buttonWidth, row, buttonWidth, buttonHeight);
                dialog.Controls.AddRange(new Control[] { remove, cancel });
                dialog.CancelButton = cancel;
                dialog.ActiveControl = cancel;
                if (dialog.ShowDialog() != DialogResult.OK) return 0;
                return canRemoveHost && alsoRemove.Checked ? 2 : 1;
            }
        }
    }
}
