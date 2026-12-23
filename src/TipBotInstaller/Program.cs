using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TipBotInstaller
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            if (args.Length == 1 && args[0] == "--verify-payload")
            {
                try
                {
                    using (PayloadPackage payload = PayloadPackage.Open())
                        SbImport.Data(SbImport.Decode(Path.Combine(payload.PackageRoot, "streamerbot", "tipbot.sb")),
                            ProductVersion.Value);
                    return;
                }
                catch { Environment.ExitCode = 1; return; }
            }
            if (args.Length == 1 && args[0] == "--verify-host-download")
            {
                try
                {
                    string work = Path.Combine(Path.GetTempPath(), "TipStreamersSetup", Guid.NewGuid().ToString("N"));
                    HostDownloader.DownloadAndExtract(work, Path.Combine(work, "app"));
                    Directory.Delete(work, true);
                    return;
                }
                catch { Environment.ExitCode = 1; return; }
            }
            if (!Environment.Is64BitOperatingSystem)
            {
                MessageBox.Show("TipStreamers.bot requires 64-bit Windows.", "TipStreamers Setup",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new InstallerForm());
        }
    }

    internal sealed class InstallerForm : Form
    {
        private InstallPaths _paths = InstallPaths.CreateDefault();
        private HostController _host;
        private readonly Label _heading = new Label();
        private readonly Label _description = new Label();
        private readonly Panel _content = new Panel();
        private readonly Button _primary = new Button();
        private readonly Button _close = new Button();
        private readonly Label _status = new Label();
        private Func<Task> _primaryAction;
        private PayloadPackage _payload;
        private TwitchAccounts _accounts;
        private ObsConnectionSettings _obs;
        private string _donationUrl = "";
        private string _installedVersion;
        private bool _daStarted;
        private DateTime _daStartedAtUtc;
        private bool _installed;
        private bool _ownsInstallRoot;
        private bool _profileApplied;

        internal InstallerForm()
        {
            _host = new HostController(_paths);
            Text = "TipStreamers.bot Setup";
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(640, 560);
            MinimumSize = new Size(660, 600);
            Font = new Font("Segoe UI", 9F);
            BackColor = Color.FromArgb(245, 247, 250);

            _heading.SetBounds(28, 22, 580, 38);
            _heading.Font = new Font("Segoe UI Semibold", 19F);
            _heading.ForeColor = Color.FromArgb(27, 39, 52);
            _description.SetBounds(30, 66, 575, 60);
            _description.Font = new Font("Segoe UI", 10F);
            _description.ForeColor = Color.FromArgb(70, 82, 94);
            _content.SetBounds(30, 132, 580, 300);
            _content.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _status.SetBounds(30, 442, 580, 46);
            _status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _status.ForeColor = Color.FromArgb(70, 82, 94);
            _primary.SetBounds(390, 502, 220, 38);
            _primary.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            _primary.BackColor = Color.FromArgb(40, 139, 93);
            _primary.ForeColor = Color.White;
            _primary.FlatStyle = FlatStyle.Flat;
            _primary.Click += PrimaryClick;
            _close.SetBounds(30, 502, 110, 38);
            _close.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            _close.Text = "Закрыть";
            _close.Click += delegate { Close(); };
            Controls.AddRange(new Control[] { _heading, _description, _content, _status, _primary, _close });
            ShowWelcome();
        }

        private void SetPage(string heading, string description, string primaryText, Func<Task> action)
        {
            _heading.Text = heading;
            _description.Text = description;
            _primary.Text = primaryText;
            _primaryAction = action;
            _primary.Enabled = true;
            _status.Text = "";
            _content.AutoScroll = false;
            _content.Controls.Clear();
        }

        private Control AddControl(Control control, int y, int height)
        {
            control.SetBounds(0, y, 570, height);
            control.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _content.Controls.Add(control);
            return control;
        }

        private Label AddText(string text, int y, int height = 44, bool bold = false)
        {
            var label = new Label { Text = text, ForeColor = Color.FromArgb(45, 57, 69) };
            if (bold) label.Font = new Font("Segoe UI Semibold", 10F);
            return (Label)AddControl(label, y, height);
        }

        private TextBox AddInput(string label, int y, string value = "", bool password = false)
        {
            AddText(label, y, 24, true);
            var input = new TextBox { Text = value, UseSystemPasswordChar = password };
            AddControl(input, y + 27, 30);
            return input;
        }

        private Button AddButton(string text, int y, Action action)
        {
            var button = new Button { Text = text, Width = 250, Height = 34 };
            button.Click += delegate { action(); };
            AddControl(button, y, 36);
            return button;
        }

        private void ShowWelcome()
        {
            SetPage("Установка TipStreamers.bot",
                "Мастер установит Streamer.bot 1.0.7 и TipBot, настроит команды, донаты и OBS. На шаге Twitch откроется официальная кнопка Login в Streamer.bot.",
                "Установить", InstallFiles);
            AddText("Имя Twitch-канала для уведомлений (просто ник, без @ и ссылки)", 0, 24, true);
            TextBox channel = new TextBox { MaxLength = 100 };
            AddControl(channel, 27, 30);
            AddText("Диск для установки", 65, 24, true);
            var drives = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (DriveInfo drive in DriveInfo.GetDrives())
                if (drive.IsReady && drive.DriveType == DriveType.Fixed) drives.Items.Add(drive.RootDirectory.FullName);
            if (drives.Items.Count == 0) drives.Items.Add(@"C:\");
            drives.SelectedIndex = 0;
            for (int i = 0; i < drives.Items.Count; i++)
                if (string.Equals(drives.Items[i].ToString(), @"C:\", StringComparison.OrdinalIgnoreCase)) drives.SelectedIndex = i;
            AddControl(drives, 92, 30);
            Label installPath = AddText("", 130, 28);
            Action updatePath = () => installPath.Text = "Папка установки: " + drives.SelectedItem + "TipStreamers.bot";
            drives.SelectedIndexChanged += delegate { updatePath(); };
            updatePath();
            AddText("Перед установкой подготовьте:\n• основной Twitch-аккаунт (для теста он может быть и Bot Account);\n• отдельный аккаунт бота рекомендуется для постоянной работы;\n• аккаунт бота должен уметь писать в чат и быть модератором;\n• DonationAlerts с валютой RUB;\n• запущенный OBS с включённым WebSocket Server.", 164, 100);
            AddText("Для чистой установки выбранная папка должна отсутствовать.", 270, 30);
            _primary.Tag = new object[] { channel, drives };
        }

        private async Task InstallFiles()
        {
            var form = _primary.Tag as object[];
            var channel = form == null ? null : form[0] as TextBox;
            var drives = form == null ? null : form[1] as ComboBox;
            string channelName = SetupValidation.ChannelName(channel == null ? "" : channel.Text);
            if (drives == null || drives.SelectedItem == null) throw new InstallerException("Select an installation drive.");
            _paths = InstallPaths.ForDriveRoot(drives.SelectedItem.ToString());
            _host = new HostController(_paths);
            if (Directory.Exists(_paths.InstallRoot) || File.Exists(_paths.InstallRoot))
                throw new InstallerException(_paths.InstallRoot + " already exists. Use the existing installation's updater instead.");
            PreflightCheck();
            string staging = Path.Combine(Path.GetTempPath(), "TipStreamersSetup", Guid.NewGuid().ToString("N"));
            _status.Text = "Скачивание официального Streamer.bot 1.0.7…";
            await Task.Run(() =>
            {
                try
                {
                    _payload = PayloadPackage.Open();
                    HostDownloader.DownloadAndExtract(Path.Combine(staging, "download"), Path.Combine(staging, "app"));
                    Directory.CreateDirectory(_paths.InstallRoot);
                    _ownsInstallRoot = true;
                    Directory.Move(Path.Combine(staging, "app"), _paths.AppRoot);
                    _payload.Deploy(_paths, channelName);
                }
                finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { } }
            });
            _installed = true;
            _status.Text = "Первый запуск Streamer.bot и подготовка локального API…";
            await Task.Run(() =>
            {
                _host.Start();
                WaitForInitialProfile();
                _host.StopGracefully();
                ProfileInstaller.EnableLoopbackWebSocket(_paths);
                _host.Start();
            });
            ShowTwitch();
        }

        private void WaitForInitialProfile()
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 90000)
            {
                if (new[] { "actions.json", "commands.json", "settings.json", "obs.json" }
                    .All(name => File.Exists(Path.Combine(_paths.DataRoot, name))))
                {
                    Thread.Sleep(3000);
                    return;
                }
                Thread.Sleep(500);
            }
            throw new InstallerException("Streamer.bot did not generate its initial profile within 90 seconds.");
        }

        private void ShowTwitch()
        {
            SetPage("Подключение Twitch",
                "В открывшемся Streamer.bot перейдите в Platforms → Twitch → Accounts. Нажмите Login для Broadcaster Account, затем для Bot Account и подтвердите доступ в браузере.",
                "Проверить подключение к Twitch", CheckTwitch);
            AddText("1. Broadcaster Account — основной аккаунт канала.\n2. Bot Account — отдельный аккаунт бота; для теста можно тот же.\n3. После обоих входов вернитесь сюда и нажмите «Проверить подключение к Twitch».", 0, 92);
            AddButton("Открыть Streamer.bot", 108, () => _host.Start());
            AddText("Бот должен быть модератором канала. Если Twitch просит подтвердить телефон, сделайте это и проверьте отправку сообщения вручную.", 162, 76);
        }

        private async Task CheckTwitch()
        {
            _status.Text = "Проверка подключения к Streamer.bot…";
            using (var client = new StreamerBotClient())
            {
                using (var cancellation = new CancellationTokenSource(20000))
                {
                    await client.ConnectAsync(cancellation.Token);
                    Dictionary<string, object> response = await client.GetBroadcasterAsync(cancellation.Token);
                    _accounts = TwitchAccounts.Parse(response);
                }
            }
            if (!_accounts.BroadcasterConnected || !_accounts.BotConnected)
            {
                _status.Text = "Канал: " + NameOrWaiting(_accounts.BroadcasterConnected, _accounts.BroadcasterName)
                    + "\nБот: " + NameOrWaiting(_accounts.BotConnected, _accounts.BotName);
                return;
            }
            ShowObs();
        }

        private void ShowObs()
        {
            SetPage("OBS и DonationAlerts",
                "Заполните порт и пароль OBS WebSocket. Group 1 URL нужна только для автоматического создания источника «Донат»; поле можно оставить пустым и добавить источник позже.",
                "Проверить и настроить", ConfigureProfile);
            _content.AutoScroll = true;
            var form = new TableLayoutPanel
            {
                ColumnCount = 1,
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _content.Controls.Add(form);
            AddFormRow(form, new Label { Text = "OBS WebSocket port (обычно 4455)", Dock = DockStyle.Fill,
                Font = new Font("Segoe UI Semibold", 10F) }, 26);
            var port = new TextBox { Text = "4455", Dock = DockStyle.Fill };
            AddFormRow(form, port, 30);
            var passwordHelp = new CollapsibleFieldHelp("OBS WebSocket password",
                "В OBS откройте Tools → WebSocket Server Settings. Обязательно включите Enable WebSocket Server. Проверьте порт 4455 и Enable Authentication, затем откройте Show Connect Info для просмотра пароля.", HintImages.ObsPasswordPages(), 360);
            AddFormRow(form, passwordHelp, 0, true);
            var password = new TextBox { UseSystemPasswordChar = true, Dock = DockStyle.Fill };
            AddFormRow(form, password, 30);
            var donationHelp = new CollapsibleFieldHelp("DonationAlerts Group 1 URL — необязательно",
                "В DonationAlerts откройте Alerts / Оповещения, выберите Group 1 и скопируйте ссылку для OBS. Если оставить поле пустым, типы и OAuth всё равно настроятся, но источник «Донат» мастер не создаст. Его можно добавить позже.", HintImages.DonationAlertsUrl());
            AddFormRow(form, donationHelp, 0, true);
            var donation = new TextBox { Dock = DockStyle.Fill };
            AddFormRow(form, donation, 30);
            AddFormRow(form, new Label { Text = "После проверки мастер закроет Streamer.bot, запишет профиль и запустит его снова.",
                Dock = DockStyle.Fill }, 48);
            _primary.Tag = new object[] { port, password, donation };
        }

        private static void AddFormRow(TableLayoutPanel form, Control control, int height, bool autoSize = false)
        {
            control.Margin = new Padding(0, 0, 0, 5);
            form.RowStyles.Add(autoSize ? new RowStyle(SizeType.AutoSize) : new RowStyle(SizeType.Absolute, height));
            form.Controls.Add(control);
        }

        private async Task ConfigureProfile()
        {
            var values = _primary.Tag as object[];
            if (values == null || values.Length != 3) throw new InstallerException("OBS form state is unavailable.");
            var port = values[0] as TextBox;
            if (port == null) throw new InstallerException("OBS form state is unavailable.");
            int portNumber;
            if (!int.TryParse(port.Text, out portNumber)) throw new InstallerException("OBS port must be a number.");
            _obs = new ObsConnectionSettings("127.0.0.1", portNumber, ((TextBox)values[1]).Text);
            _donationUrl = SetupValidation.DonationAlertsUrl(((TextBox)values[2]).Text);
            _status.Text = "Проверка OBS WebSocket…";
            using (var obs = new ObsClient())
            using (var cancellation = new CancellationTokenSource(20000))
            {
                await obs.ConnectAsync(_obs, cancellation.Token);
            }
            _status.Text = "Запись Actions, команд, триггеров и таймеров…";
            await Task.Run(() =>
            {
                if (!_profileApplied)
                {
                    _host.StopGracefully();
                    ProfileInstaller.Apply(_paths, _payload.PackageRoot, TipBotInstaller.ProductVersion.Value, _obs);
                    _profileApplied = true;
                }
                _host.Start();
            });
            await WaitForHealth();
            ShowDonationAlerts();
        }

        private async Task WaitForHealth()
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 120000)
            {
                try
                {
                    using (var cancellation = new CancellationTokenSource(7000))
                    {
                        _installedVersion = await HealthChecker.GetInstalledVersionAsync(cancellation.Token);
                        await HealthChecker.CheckOverlayAsync(cancellation.Token);
                        return;
                    }
                }
                catch
                {
                    await Task.Delay(2000);
                }
            }
            throw new InstallerException("TipBot local overlay did not become healthy within 120 seconds. Check Streamer.bot logs.");
        }

        private void ShowDonationAlerts()
        {
            SetPage("Авторизация DonationAlerts",
                "Этот шаг разрешает Streamer.bot получать донаты и начислять типы. Group 1 URL на него не влияет. В браузере подтвердите OAuth в течение 120 секунд.",
                "Открыть авторизацию", ConnectDonationAlerts);
            AddText("TipBot " + _installedVersion + " запущен. Локальные overlay и admin отвечают.", 0, 42);
            AddText("Страница «Код авторизации получен» подтверждает callback. Затем Streamer.bot подключается к DonationAlerts; мастер проверяет готовность по безопасному статусу истории, не читая токены.", 48, 78);
            AddButton("Открыть папку логов Streamer.bot", 138, () => Process.Start(Path.Combine(_paths.AppRoot, "logs")));
            AddButton("Получить новую OAuth-ссылку", 184, RetryDonationAlerts);
            AddText("Если закрыли браузер до подтверждения, дождитесь окончания текущей попытки и получите новую ссылку. Повторный OAuth не меняет Group 1 URL.", 232, 58);
        }

        private async Task StartDonationAlertsAuthorization()
        {
            using (var client = new StreamerBotClient())
            using (var cancellation = new CancellationTokenSource(20000))
            {
                await client.ConnectAsync(cancellation.Token);
                await client.DoActionAsync("-- DonationAlerts Autorization", cancellation.Token);
            }
            _daStarted = true;
            _daStartedAtUtc = DateTime.UtcNow;
            _primary.Text = "Проверить и создать источники";
            _status.Text = "Подтвердите доступ в браузере, затем нажмите «Проверить и создать источники».";
        }

        private async void RetryDonationAlerts()
        {
            if (_daStarted)
            {
                TimeSpan remaining = TimeSpan.FromSeconds(125) - (DateTime.UtcNow - _daStartedAtUtc);
                if (remaining > TimeSpan.Zero)
                {
                    _status.Text = "Текущая OAuth-попытка ещё активна. Новую ссылку можно получить через "
                        + Math.Ceiling(remaining.TotalSeconds) + " сек.";
                    return;
                }
                _daStarted = false;
            }
            try { await StartDonationAlertsAuthorization(); }
            catch (Exception ex) { _status.Text = SafeMessage(ex); }
        }

        private async Task ConnectDonationAlerts()
        {
            if (!_daStarted)
            {
                await StartDonationAlertsAuthorization();
                return;
            }
            bool ready;
            using (var client = new StreamerBotClient())
            using (var cancellation = new CancellationTokenSource(20000))
            {
                await client.ConnectAsync(cancellation.Token);
                ready = await client.IsDonationAlertsReadyAsync(cancellation.Token);
            }
            if (!ready)
            {
                if (DateTime.UtcNow - _daStartedAtUtc >= TimeSpan.FromSeconds(125))
                {
                    _daStarted = false;
                    _primary.Text = "Повторить авторизацию";
                    _status.Text = "OAuth ещё не подтверждён. Получите новую ссылку или проверьте логи Streamer.bot.";
                }
                else _status.Text = "Код мог быть получен, но подключение ещё не готово. Повторите проверку или откройте логи Streamer.bot.";
                return;
            }
            _status.Text = "Создание Browser Source «Типы» и «Донат»…";
            using (var obs = new ObsClient())
            using (var cancellation = new CancellationTokenSource(30000))
            {
                await obs.ConnectAsync(_obs, cancellation.Token);
                await obs.CreateSourcesAsync("http://127.0.0.1:18765/overlay", _donationUrl, cancellation.Token);
            }
            ShowFinish();
        }

        private void ShowFinish()
        {
            SetPage("Установка завершена",
                "TipStreamers.bot настроен. Запускайте Streamer.bot перед OBS. В админке можно загрузить аватарку, настроить звук, команды и балансы.",
                "Завершить", () => { Close(); return Task.CompletedTask; });
            AddText("Twitch канал: " + _accounts.BroadcasterName + "\nTwitch бот: " + _accounts.BotName
                + "\nTipBot: " + _installedVersion + "\nDonationAlerts: подключён"
                + "\nOBS: источник «Типы» создан" + (_donationUrl.Length == 0 ? "" : ", «Донат» создан"), 0, 118, true);
            AddButton("Открыть настройки TipBot", 138, () => Process.Start("http://127.0.0.1:18765/admin"));
            AddButton("Проверить один тип", 184, () => BeginTestTip());
            AddText("Контрольный тип списывает один тип с баланса Broadcaster и создаёт настоящее уведомление в OBS.", 232, 56);
        }

        private void BeginTestTip()
        {
            Task.Run(async () =>
            {
                using (var client = new StreamerBotClient())
                using (var cancellation = new CancellationTokenSource(20000))
                {
                    await client.ConnectAsync(cancellation.Token);
                    await client.TestTipAsync(_accounts, cancellation.Token);
                }
            }).ContinueWith(task =>
            {
                _status.Text = task.IsFaulted
                    ? "Контрольный тип не выполнен: " + SafeMessage(task.Exception.InnerException)
                    : "Контрольный тип отправлен. Проверьте уведомление и звук в OBS.";
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private async void PrimaryClick(object sender, EventArgs args)
        {
            if (_primaryAction == null || !_primary.Enabled) return;
            _primary.Enabled = false;
            try { await _primaryAction(); }
            catch (Exception ex)
            {
                if (!_installed && _ownsInstallRoot)
                {
                    try
                    {
                        if (Directory.Exists(_paths.InstallRoot)) Directory.Delete(_paths.InstallRoot, true);
                        _ownsInstallRoot = false;
                    }
                    catch { Log("CLEANUP FAILED: incomplete InstallRoot could not be removed."); }
                }
                if (!_installed && _payload != null) { _payload.Dispose(); _payload = null; }
                _status.Text = SafeMessage(ex);
                Log("ERROR " + _heading.Text + ": " + SafeMessage(ex));
            }
            finally { if (!IsDisposed) _primary.Enabled = true; }
        }

        private void Log(string message)
        {
            if (!_ownsInstallRoot && !_installed) return;
            try
            {
                Directory.CreateDirectory(_paths.LogsRoot);
                File.AppendAllText(Path.Combine(_paths.LogsRoot, "TipStreamersSetup.log"),
                    DateTime.UtcNow.ToString("O") + " " + message.Replace('\r', ' ').Replace('\n', ' ') + Environment.NewLine);
            }
            catch { }
        }

        private static string SafeMessage(Exception ex)
        {
            InstallerException safe = ex as InstallerException;
            return safe != null ? safe.Message : "Setup failed with " + ex.GetType().Name + ".";
        }

        private static string NameOrWaiting(bool connected, string name) { return connected ? name : "ожидание Login"; }

        private static void PreflightCheck()
        {
            if (Process.GetProcessesByName("Streamer.bot").Length != 0)
                throw new InstallerException("Close every running Streamer.bot instance before clean installation.");
            foreach (int port in new[] { 8080, 18765 })
            {
                TcpListener listener = null;
                try
                {
                    listener = new TcpListener(IPAddress.Loopback, port);
                    listener.Start();
                }
                catch { throw new InstallerException("Required local port " + port + " is already in use. Close the application using it and retry."); }
                finally { if (listener != null) listener.Stop(); }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_installed && _installedVersion == null
                && MessageBox.Show("Настройка не завершена. Закрыть мастер? Установленные файлы останутся для диагностики.",
                    "TipStreamers Setup", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            if (_payload != null) _payload.Dispose();
            base.OnFormClosing(e);
        }
    }

    internal static class ProductVersion
    {
        internal static readonly string Value = FileVersionInfo.GetVersionInfo(
            System.Reflection.Assembly.GetExecutingAssembly().Location).ProductVersion;
    }
}
