using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace TipBotInstaller
{
    internal sealed class HintPage
    {
        internal HintPage(Image image, string caption) { Image = image; Caption = caption; }
        internal Image Image { get; private set; }
        internal string Caption { get; private set; }
    }

    internal sealed class CollapsibleFieldHelp : Panel
    {
        private readonly Panel _details = new Panel();
        private readonly Button _toggle = new Button();
        private readonly HintPage[] _pages;
        private readonly PictureBox _picture = new PictureBox();
        private readonly Label _caption = new Label();
        private readonly Button _previous = new Button();
        private readonly Button _next = new Button();
        private readonly int _expandedHeight;
        private int _index;
        private bool _expanded;

        internal CollapsibleFieldHelp(string title, string text, Image image)
            : this(title, text, new[] { new HintPage(image, "") }, 112) { }

        internal CollapsibleFieldHelp(string title, string text, HintPage[] pages, int pictureHeight)
        {
            if (pages == null || pages.Length == 0 || pictureHeight < 80) throw new ArgumentException("Help pages are invalid.");
            _pages = pages;
            _expandedHeight = pictureHeight + 130;
            Width = 570;
            Height = 32;
            Margin = new Padding(0);
            var header = new Panel { Height = 32, Dock = DockStyle.Top };
            var label = new Label
            {
                Text = title,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI Semibold", 10F),
                ForeColor = Color.FromArgb(45, 57, 69)
            };
            _toggle.Text = "Где взять?";
            _toggle.Width = 112;
            _toggle.Dock = DockStyle.Right;
            _toggle.FlatStyle = FlatStyle.System;
            _toggle.Click += delegate { Toggle(); };
            header.Controls.Add(label);
            header.Controls.Add(_toggle);
            _details.SetBounds(0, 34, 570, pictureHeight + 94);
            _details.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _details.Visible = false;
            var description = new Label
            {
                Text = text,
                ForeColor = Color.FromArgb(55, 67, 79),
                AutoEllipsis = true
            };
            description.SetBounds(0, 0, 570, 60);
            description.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _picture.SetBounds(0, 62, 570, pictureHeight);
            _picture.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _picture.SizeMode = PictureBoxSizeMode.Zoom;
            _picture.BorderStyle = BorderStyle.FixedSingle;
            _picture.BackColor = Color.White;
            var navigation = new Panel();
            navigation.SetBounds(0, pictureHeight + 64, 570, 30);
            navigation.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _caption.Dock = DockStyle.Fill;
            _caption.TextAlign = ContentAlignment.MiddleLeft;
            _previous.Text = "<";
            _previous.Width = 36;
            _previous.Dock = DockStyle.Right;
            _previous.Click += delegate { MovePage(-1); };
            _next.Text = ">";
            _next.Width = 36;
            _next.Dock = DockStyle.Right;
            _next.Click += delegate { MovePage(1); };
            navigation.Controls.Add(_caption);
            navigation.Controls.Add(_previous);
            navigation.Controls.Add(_next);
            navigation.Visible = pages.Length > 1;
            _details.Controls.Add(description);
            _details.Controls.Add(_picture);
            _details.Controls.Add(navigation);
            Controls.Add(_details);
            Controls.Add(header);
            ShowPage();
        }

        private void Toggle()
        {
            _expanded = !_expanded;
            _details.Visible = _expanded;
            Height = _expanded ? _expandedHeight : 32;
            _toggle.Text = _expanded ? "Скрыть" : "Где взять?";
        }

        private void MovePage(int delta)
        {
            int next = _index + delta;
            if (next < 0 || next >= _pages.Length) return;
            _index = next;
            ShowPage();
        }

        private void ShowPage()
        {
            _picture.Image = _pages[_index].Image;
            _caption.Text = _pages[_index].Caption;
            _previous.Enabled = _index > 0;
            _next.Enabled = _index + 1 < _pages.Length;
        }
    }

    internal static class HintImages
    {
        internal static HintPage[] ObsPasswordPages()
        {
            return new[]
            {
                new HintPage(Load("obs-websocket-plugin-settings.png"), "Шаг 1 из 3: включите Enable WebSocket Server"),
                new HintPage(Load("obs-websocket-server-settings.png"), "Шаг 2 из 3: проверьте порт, authentication и пароль"),
                new HintPage(Load("obs-websocket-connect-info.png"), "Шаг 3 из 3: Show Connect Info; пароль и QR скрыты")
            };
        }

        internal static Image ObsPassword()
        {
            return Create("OBS: где взять WebSocket password", new[]
            {
                "OBS", "Tools", "WebSocket Server\nSettings", "Show Connect Info\nPassword"
            });
        }

        internal static Image DonationAlertsUrl()
        {
            return Create("DonationAlerts: ссылка для OBS", new[]
            {
                "DonationAlerts", "Alerts /\nОповещения", "Group 1", "Copy URL"
            });
        }

        private static Image Load(string name)
        {
            using (Stream input = Assembly.GetExecutingAssembly().GetManifestResourceStream("TipBotInstaller.HelpImages." + name))
            {
                if (input == null) throw new InstallerException("Embedded OBS help image is missing: " + name);
                using (var memory = new MemoryStream())
                {
                    input.CopyTo(memory);
                    memory.Position = 0;
                    using (var image = Image.FromStream(memory)) return new Bitmap(image);
                }
            }
        }

        private static Image Create(string title, string[] steps)
        {
            var bitmap = new Bitmap(700, 150);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var titleFont = new Font("Segoe UI Semibold", 11F))
            using (var font = new Font("Segoe UI", 9F))
            using (var brush = new SolidBrush(Color.FromArgb(38, 52, 66)))
            using (var boxBrush = new SolidBrush(Color.FromArgb(232, 241, 247)))
            using (var pen = new Pen(Color.FromArgb(76, 135, 171), 2F))
            {
                graphics.Clear(Color.FromArgb(248, 250, 252));
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.DrawString(title, titleFont, brush, 14, 8);
                const int top = 48;
                const int width = 150;
                const int height = 72;
                const int gap = 25;
                var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                for (int i = 0; i < steps.Length; i++)
                {
                    int x = 14 + i * (width + gap);
                    var rectangle = new Rectangle(x, top, width, height);
                    graphics.FillRectangle(boxBrush, rectangle);
                    graphics.DrawRectangle(pen, rectangle);
                    graphics.DrawString(steps[i], font, brush, rectangle, format);
                    if (i + 1 < steps.Length)
                    {
                        int arrowX = x + width + 5;
                        int arrowY = top + height / 2;
                        graphics.DrawLine(pen, arrowX, arrowY, arrowX + gap - 12, arrowY);
                        graphics.DrawLine(pen, arrowX + gap - 12, arrowY, arrowX + gap - 19, arrowY - 5);
                        graphics.DrawLine(pen, arrowX + gap - 12, arrowY, arrowX + gap - 19, arrowY + 5);
                    }
                }
            }
            return bitmap;
        }
    }
}
