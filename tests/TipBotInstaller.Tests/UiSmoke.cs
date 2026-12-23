using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace TipBotInstaller.Tests
{
    internal static class UiSmoke
    {
        internal static int Run()
        {
            InstallerForm form = null;
            try
            {
                string output = Path.Combine(Directory.GetCurrentDirectory(), "tools", "obj");
                Directory.CreateDirectory(output);
                form = new InstallerForm();
                Assert.True(FindLabels(form).Any(label => label.Text.Contains("просто ник, без @ и ссылки")),
                    "Twitch channel nickname clarification is missing.");
                var primary = (Button)typeof(InstallerForm).GetField("_primary", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(form);
                typeof(InstallerForm).GetMethod("ShowTwitch", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(form, null);
                Assert.Equal("Проверить подключение к Twitch", primary.Text);
                typeof(InstallerForm).GetMethod("ShowObs", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(form, null);
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(0, 0);
                form.Show();
                Application.DoEvents();
                Thread.Sleep(500);
                Application.DoEvents();
                FieldInfo contentField = typeof(InstallerForm).GetField("_content", BindingFlags.Instance | BindingFlags.NonPublic);
                var content = (Panel)contentField.GetValue(form);
                Assert.True(content.AutoScroll, "OBS help page is not scrollable.");
                var table = content.Controls.OfType<TableLayoutPanel>().Single();
                var helps = table.Controls.OfType<CollapsibleFieldHelp>().ToArray();
                Assert.Equal(2, helps.Length);
                Capture(form.Handle, 660, 600, Path.Combine(output, "setup-obs-help-collapsed.png"));
                foreach (CollapsibleFieldHelp help in helps)
                {
                    Button toggle = FindButtons(help).Single(button => button.Text == "Где взять?");
                    toggle.PerformClick();
                    Application.DoEvents();
                    Assert.True(help.Height >= 240, "Expanded help height did not update.");
                    Assert.True(FindPictures(help).Single().Image != null, "Visual help image is missing.");
                }
                Application.DoEvents();
                Capture(form.Handle, 660, 600, Path.Combine(output, "setup-obs-help-expanded.png"));
                PictureBox obsPicture = FindPictures(helps[0]).Single();
                Button next = FindButtons(helps[0]).Single(button => button.Text == ">");
                for (int page = 1; page <= 3; page++)
                {
                    DrawControl(helps[0], Path.Combine(output, "setup-obs-help-step" + page + ".png"));
                    if (page < 3)
                    {
                        Image previous = obsPicture.Image;
                        next.PerformClick();
                        Application.DoEvents();
                        Assert.True(!ReferenceEquals(previous, obsPicture.Image), "OBS help gallery did not advance.");
                    }
                }
                DrawControl(helps[0], Path.Combine(output, "setup-obs-password-card.png"));
                DrawControl(helps[1], Path.Combine(output, "setup-da-help-card.png"));
                typeof(InstallerForm).GetField("_installedVersion", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(form, "2.0.35");
                typeof(InstallerForm).GetMethod("ShowDonationAlerts", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(form, null);
                Application.DoEvents();
                var oauthButtons = FindButtons(form).Select(button => button.Text).ToArray();
                Assert.True(oauthButtons.Contains("Получить новую OAuth-ссылку"), "OAuth retry button is missing.");
                Assert.True(oauthButtons.Contains("Открыть папку логов Streamer.bot"), "OAuth log button is missing.");
                Capture(form.Handle, 660, 600, Path.Combine(output, "setup-da-oauth-page.png"));
                form.Close();
                Console.WriteLine("PASS OBS/DA collapsed and expanded visual help, images and scrolling");
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL UI smoke: " + ex.GetType().Name + ": " + ex.Message);
                if (form != null) form.Close();
                return 1;
            }
        }

        private static System.Collections.Generic.List<Label> FindLabels(Control root)
        {
            var result = new System.Collections.Generic.List<Label>();
            foreach (Control control in root.Controls)
            {
                if (control is Label) result.Add((Label)control);
                result.AddRange(FindLabels(control));
            }
            return result;
        }

        private static System.Collections.Generic.List<Button> FindButtons(Control root)
        {
            var result = new System.Collections.Generic.List<Button>();
            foreach (Control control in root.Controls)
            {
                if (control is Button) result.Add((Button)control);
                result.AddRange(FindButtons(control));
            }
            return result;
        }

        private static System.Collections.Generic.List<PictureBox> FindPictures(Control root)
        {
            var result = new System.Collections.Generic.List<PictureBox>();
            foreach (Control control in root.Controls)
            {
                if (control is PictureBox) result.Add((PictureBox)control);
                result.AddRange(FindPictures(control));
            }
            return result;
        }

        private static void Capture(IntPtr window, int width, int height, string path)
        {
            using (var bitmap = new Bitmap(width, height))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                IntPtr hdc = graphics.GetHdc();
                PrintWindow(window, hdc, 0);
                graphics.ReleaseHdc(hdc);
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        private static void DrawControl(Control control, string path)
        {
            using (var bitmap = new Bitmap(control.Width, control.Height))
            {
                control.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr hdc, uint flags);
    }
}
