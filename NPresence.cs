using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using Microsoft.Win32;

[assembly: AssemblyTitle("N-Presence")]
[assembly: AssemblyDescription("Lightweight custom Discord presence")]
[assembly: AssemblyCompany("N-Presence Contributors")]
[assembly: AssemblyProduct("N-Presence")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

namespace NPresence
{
    internal sealed class PresenceConfig
    {
        public string ApplicationId { get; set; }
        public string Details { get; set; }
        public string State { get; set; }
        public string ButtonLabel { get; set; }
        public string ButtonUrl { get; set; }
        public string Button2Label { get; set; }
        public string Button2Url { get; set; }
        public string LargeImageKey { get; set; }
        public string LargeImageText { get; set; }
        public string SmallImageKey { get; set; }
        public string SmallImageText { get; set; }
        public int ActivityType { get; set; }
        public bool StartWithWindows { get; set; }

        public static PresenceConfig CreateDefault()
        {
            return new PresenceConfig
            {
                ApplicationId = "PASTE_YOUR_APPLICATION_ID",
                Details = "Building N-Presence",
                State = "C# \u00B7 Windows tools",
                ButtonLabel = "",
                ButtonUrl = "",
                Button2Label = "",
                Button2Url = "",
                LargeImageKey = "",
                LargeImageText = "",
                SmallImageKey = "",
                SmallImageText = "",
                ActivityType = 0,
                StartWithWindows = false
            };
        }
    }

    internal static class ConfigStore
    {
        internal static readonly string FilePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "config.json");
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

        internal static PresenceConfig Load()
        {
            if (!File.Exists(FilePath))
            {
                PresenceConfig defaults = PresenceConfig.CreateDefault();
                Save(defaults);
                return defaults;
            }

            try
            {
                PresenceConfig value = Json.Deserialize<PresenceConfig>(File.ReadAllText(FilePath));
                return value ?? PresenceConfig.CreateDefault();
            }
            catch
            {
                return PresenceConfig.CreateDefault();
            }
        }

        internal static void Save(PresenceConfig config)
        {
            File.WriteAllText(FilePath, Json.Serialize(config));
        }
    }

    internal sealed class DiscordIpcClient : IDisposable
    {
        private readonly object gate = new object();
        private readonly AutoResetEvent changed = new AutoResetEvent(false);
        private Thread worker;
        private volatile bool running;
        private volatile bool enabled;
        private PresenceConfig config;
        private NamedPipeClientStream pipe;
        private string status = "Stopped";
        private readonly long sessionStartUnixSeconds = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        internal string Status { get { return status; } }

        internal DiscordIpcClient(PresenceConfig initialConfig)
        {
            config = initialConfig;
            enabled = true;
        }

        internal void Start()
        {
            if (running) return;
            running = true;
            worker = new Thread(Work) { IsBackground = true, Name = "Discord IPC" };
            worker.Start();
        }

        internal void SetEnabled(bool value)
        {
            enabled = value;
            changed.Set();
        }

        internal void Update(PresenceConfig value)
        {
            lock (gate) config = value;
            enabled = true;
            changed.Set();
        }

        private void Work()
        {
            while (running)
            {
                if (!enabled)
                {
                    SetStatus("Stopped");
                    changed.WaitOne(1000);
                    continue;
                }

                PresenceConfig current;
                lock (gate) current = config;
                if (string.IsNullOrWhiteSpace(current.ApplicationId) || current.ApplicationId.Contains("PASTE_"))
                {
                    SetStatus("Setup required");
                    changed.WaitOne(2000);
                    continue;
                }

                try
                {
                    SetStatus("Connecting to Discord");
                    pipe = Connect();
                    SetStatus("Sending handshake");
                    Send(0, Serialize(new Dictionary<string, object>
                    {
                        { "v", 1 },
                        { "client_id", current.ApplicationId }
                    }));
                    SetStatus("Waiting for Discord READY");
                    string ready = ReadFrame();
                    if (ready.IndexOf("\"evt\":\"READY\"", StringComparison.Ordinal) < 0)
                        throw new IOException("Discord did not return READY: " + ready);
                    SendActivity(current, false);
                    SetStatus("Publishing presence");
                    string activityResult = ReadFrame();
                    try
                    {
                        File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "last-response.json"), activityResult);
                    }
                    catch { }
                    if (activityResult.IndexOf("\"evt\":\"ERROR\"", StringComparison.Ordinal) >= 0)
                        throw new IOException("Discord rejected the activity: " + activityResult);
                    SetStatus("Connected");

                    while (running && enabled && pipe.IsConnected)
                    {
                        if (changed.WaitOne(15000)) break;
                    }
                }
                catch (Exception ex)
                {
                    SetStatus("Waiting for Discord: " + ex.Message);
                    changed.WaitOne(5000);
                }
                finally
                {
                    ClosePipe();
                }
            }
        }

        private static NamedPipeClientStream Connect()
        {
            Exception lastError = null;
            for (int i = 0; i < 10; i++)
            {
                NamedPipeClientStream candidate = new NamedPipeClientStream(".", "discord-ipc-" + i,
                    PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    candidate.Connect(250);
                    return candidate;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                    candidate.Dispose();
                }
            }
            throw lastError ?? new IOException("Discord IPC was not found.");
        }

        private void SetStatus(string value)
        {
            status = value;
            try
            {
                File.WriteAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "status.txt"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + value);
            }
            catch { }
        }

        private void SendActivity(PresenceConfig current, bool clear)
        {
            Dictionary<string, object> args = new Dictionary<string, object>();
            args["pid"] = Process.GetCurrentProcess().Id;

            if (clear)
            {
                args["activity"] = null;
            }
            else
            {
                Dictionary<string, object> activity = new Dictionary<string, object>();
                activity["type"] = current.ActivityType;
                if (!string.IsNullOrWhiteSpace(current.Details)) activity["details"] = current.Details;
                if (!string.IsNullOrWhiteSpace(current.State)) activity["state"] = current.State;
                activity["timestamps"] = new Dictionary<string, object>
                {
                    { "start", sessionStartUnixSeconds }
                };

                if (!string.IsNullOrWhiteSpace(current.LargeImageKey) || !string.IsNullOrWhiteSpace(current.SmallImageKey))
                {
                    Dictionary<string, object> assets = new Dictionary<string, object>();
                    if (!string.IsNullOrWhiteSpace(current.LargeImageKey))
                    {
                        assets["large_image"] = current.LargeImageKey;
                        if (!string.IsNullOrWhiteSpace(current.LargeImageText))
                            assets["large_text"] = current.LargeImageText;
                    }
                    if (!string.IsNullOrWhiteSpace(current.SmallImageKey))
                    {
                        assets["small_image"] = current.SmallImageKey;
                        if (!string.IsNullOrWhiteSpace(current.SmallImageText))
                            assets["small_text"] = current.SmallImageText;
                    }
                    activity["assets"] = assets;
                }

                List<object> buttons = new List<object>();
                if (!string.IsNullOrWhiteSpace(current.ButtonLabel) && !string.IsNullOrWhiteSpace(current.ButtonUrl))
                {
                    buttons.Add(new Dictionary<string, object>
                    {
                        { "label", current.ButtonLabel },
                        { "url", current.ButtonUrl }
                    });
                }
                if (!string.IsNullOrWhiteSpace(current.Button2Label) && !string.IsNullOrWhiteSpace(current.Button2Url))
                {
                    buttons.Add(new Dictionary<string, object>
                    {
                        { "label", current.Button2Label },
                        { "url", current.Button2Url }
                    });
                }
                if (buttons.Count > 0) activity["buttons"] = buttons.ToArray();
                activity["instance"] = false;
                args["activity"] = activity;
            }

            Send(1, Serialize(new Dictionary<string, object>
            {
                { "cmd", "SET_ACTIVITY" },
                { "args", args },
                { "nonce", Guid.NewGuid().ToString() }
            }));
        }

        private static string Serialize(object value)
        {
            return new JavaScriptSerializer().Serialize(value);
        }

        private void Send(int opcode, string json)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            byte[] header = new byte[8];
            Buffer.BlockCopy(BitConverter.GetBytes(opcode), 0, header, 0, 4);
            Buffer.BlockCopy(BitConverter.GetBytes(payload.Length), 0, header, 4, 4);
            pipe.Write(header, 0, header.Length);
            pipe.Write(payload, 0, payload.Length);
            pipe.Flush();
        }

        private string ReadFrame()
        {
            byte[] header = ReadExactly(8);
            int opcode = BitConverter.ToInt32(header, 0);
            int length = BitConverter.ToInt32(header, 4);
            if (opcode == 2) throw new IOException("Discord closed the RPC connection.");
            if (length < 0 || length > 1024 * 1024) throw new IOException("Invalid Discord RPC frame.");
            return Encoding.UTF8.GetString(ReadExactly(length));
        }

        private byte[] ReadExactly(int length)
        {
            byte[] result = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int count = pipe.Read(result, offset, length - offset);
                if (count <= 0) throw new EndOfStreamException("Discord closed the RPC pipe.");
                offset += count;
            }
            return result;
        }

        private void ClosePipe()
        {
            NamedPipeClientStream old = pipe;
            pipe = null;
            if (old == null) return;
            try { old.Dispose(); } catch { }
        }

        public void Dispose()
        {
            running = false;
            changed.Set();
            if (worker != null && !worker.Join(1500)) worker.Interrupt();
            ClosePipe();
            changed.Dispose();
        }
    }

    internal sealed class SettingsForm : Form
    {
        private readonly TextBox applicationId = NewTextBox();
        private readonly TextBox details = NewTextBox();
        private readonly TextBox state = NewTextBox();
        private readonly TextBox buttonLabel = NewTextBox();
        private readonly TextBox buttonUrl = NewTextBox();
        private readonly TextBox button2Label = NewTextBox();
        private readonly TextBox button2Url = NewTextBox();
        private readonly TextBox imageKey = NewTextBox();
        private readonly TextBox imageText = NewTextBox();
        private readonly CheckBox startWithWindows = new CheckBox { Text = "Start with Windows", AutoSize = true };

        internal PresenceConfig Result { get; private set; }

        internal SettingsForm(PresenceConfig config)
        {
            Text = "N-Presence Settings";
            Icon = SystemIcons.Information;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(540, 535);
            BackColor = Color.FromArgb(30, 31, 36);
            ForeColor = Color.FromArgb(232, 234, 237);
            Font = new Font("Segoe UI", 9F);

            Label title = new Label
            {
                Text = "N-PRESENCE",
                Font = new Font("Segoe UI Semibold", 20F),
                ForeColor = Color.FromArgb(139, 158, 255),
                AutoSize = true,
                Location = new Point(24, 18)
            };
            Label subtitle = new Label
            {
                Text = "Your activity, at a glance.",
                ForeColor = Color.FromArgb(166, 170, 179),
                AutoSize = true,
                Location = new Point(27, 56)
            };
            Controls.Add(title);
            Controls.Add(subtitle);

            AddSection("DISCORD", 91);
            AddField("Application ID", applicationId, 112);
            AddSection("ACTIVITY", 163);
            AddField("Details", details, 184);
            AddField("State", state, 231);
            AddSection("PROFILE BUTTONS", 278);
            AddField("Button 1 label", buttonLabel, 299, 150);
            Controls.Add(new Label { Text = "Button 1 URL", AutoSize = true, Location = new Point(190, 299), ForeColor = Color.FromArgb(166, 170, 179) });
            buttonUrl.Location = new Point(190, 317);
            buttonUrl.Size = new Size(322, 25);
            Controls.Add(buttonUrl);
            AddField("Button 2 label", button2Label, 346, 150);
            Controls.Add(new Label { Text = "Button 2 URL", AutoSize = true, Location = new Point(190, 346), ForeColor = Color.FromArgb(166, 170, 179) });
            button2Url.Location = new Point(190, 364);
            button2Url.Size = new Size(322, 25);
            Controls.Add(button2Url);
            AddSection("ARTWORK", 393);
            AddField("Large image asset key", imageKey, 414, 220);
            Controls.Add(new Label { Text = "Hover text", AutoSize = true, Location = new Point(272, 414), ForeColor = Color.FromArgb(166, 170, 179) });
            imageText.Location = new Point(272, 432);
            imageText.Size = new Size(240, 25);
            Controls.Add(imageText);

            startWithWindows.Location = new Point(28, 470);
            Controls.Add(startWithWindows);

            Button portal = NewButton("Developer Portal", 220, 489, 132);
            portal.Click += delegate { Process.Start("https://discord.com/developers/applications"); };
            Button save = NewButton("Save & Start", 360, 489, 152);
            save.BackColor = Color.FromArgb(88, 101, 242);
            save.Click += SaveClicked;
            Controls.Add(portal);
            Controls.Add(save);
            AcceptButton = save;

            applicationId.Text = config.ApplicationId;
            details.Text = config.Details;
            state.Text = config.State;
            buttonLabel.Text = config.ButtonLabel;
            buttonUrl.Text = config.ButtonUrl;
            button2Label.Text = config.Button2Label;
            button2Url.Text = config.Button2Url;
            imageKey.Text = config.LargeImageKey;
            imageText.Text = config.LargeImageText;
            startWithWindows.Checked = config.StartWithWindows;
        }

        private static TextBox NewTextBox()
        {
            return new TextBox
            {
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(43, 45, 51),
                ForeColor = Color.White
            };
        }

        private void AddSection(string text, int y)
        {
            Controls.Add(new Label
            {
                Text = text,
                AutoSize = true,
                Location = new Point(28, y),
                ForeColor = Color.FromArgb(139, 158, 255),
                Font = new Font("Segoe UI Semibold", 8.5F)
            });
        }

        private void AddField(string label, TextBox box, int y, int width)
        {
            Controls.Add(new Label { Text = label, AutoSize = true, Location = new Point(28, y), ForeColor = Color.FromArgb(166, 170, 179) });
            box.Location = new Point(28, y + 18);
            box.Size = new Size(width, 25);
            Controls.Add(box);
        }

        private void AddField(string label, TextBox box, int y)
        {
            AddField(label, box, y, 444);
        }

        private static Button NewButton(string text, int x, int y, int width)
        {
            return new Button
            {
                Text = text,
                Location = new Point(x, y),
                Size = new Size(width, 32),
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(54, 57, 63),
                ForeColor = Color.White,
                UseVisualStyleBackColor = false
            };
        }

        private void SaveClicked(object sender, EventArgs e)
        {
            ulong id;
            if (!ulong.TryParse(applicationId.Text.Trim(), out id))
            {
                MessageBox.Show("Enter the numeric Application ID from Discord's Developer Portal.", "N-Presence",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!ValidateButton(buttonLabel, buttonUrl, "Button 1") ||
                !ValidateButton(button2Label, button2Url, "Button 2")) return;

            Result = new PresenceConfig
            {
                ApplicationId = applicationId.Text.Trim(),
                Details = details.Text.Trim(),
                State = state.Text.Trim(),
                ButtonLabel = buttonLabel.Text.Trim(),
                ButtonUrl = buttonUrl.Text.Trim(),
                Button2Label = button2Label.Text.Trim(),
                Button2Url = button2Url.Text.Trim(),
                LargeImageKey = imageKey.Text.Trim(),
                LargeImageText = imageText.Text.Trim(),
                SmallImageKey = "",
                SmallImageText = "",
                ActivityType = 0,
                StartWithWindows = startWithWindows.Checked
            };
            DialogResult = DialogResult.OK;
            Close();
        }

        private static bool ValidateButton(TextBox label, TextBox urlBox, string name)
        {
            bool hasLabel = !string.IsNullOrWhiteSpace(label.Text);
            bool hasUrl = !string.IsNullOrWhiteSpace(urlBox.Text);
            if (hasLabel != hasUrl)
            {
                MessageBox.Show("Enter both the label and URL for " + name + ", or leave both blank.", "N-Presence",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            Uri url;
            if (hasUrl && (!Uri.TryCreate(urlBox.Text.Trim(), UriKind.Absolute, out url) ||
                (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)))
            {
                MessageBox.Show("Enter a valid http or https URL for " + name + ".", "N-Presence",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            return true;
        }
    }

    internal sealed class TrayContext : ApplicationContext
    {
        private PresenceConfig config;
        private readonly DiscordIpcClient client;
        private readonly NotifyIcon tray;
        private readonly ToolStripMenuItem statusItem;
        private readonly ToolStripMenuItem toggleItem;
        private readonly System.Windows.Forms.Timer timer;

        internal TrayContext()
        {
            config = ConfigStore.Load();
            client = new DiscordIpcClient(config);
            statusItem = new ToolStripMenuItem("Status: starting...") { Enabled = false };
            toggleItem = new ToolStripMenuItem("Stop presence");
            toggleItem.Click += Toggle;

            ContextMenuStrip menu = new ContextMenuStrip();
            menu.Items.Add(statusItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(toggleItem);
            menu.Items.Add("Edit settings", null, delegate { ShowSettings(); });
            menu.Items.Add("Open presence link", null, delegate
            {
                string link = !string.IsNullOrWhiteSpace(config.ButtonUrl) ? config.ButtonUrl : config.Button2Url;
                if (!string.IsNullOrWhiteSpace(link)) Process.Start(link);
            });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quit", null, delegate { ExitThread(); });

            tray = new NotifyIcon
            {
                Icon = SystemIcons.Information,
                Text = "N-Presence",
                Visible = true,
                ContextMenuStrip = menu
            };
            tray.DoubleClick += delegate { ShowSettings(); };

            timer = new System.Windows.Forms.Timer { Interval = 5000 };
            timer.Tick += delegate { statusItem.Text = "Status: " + client.Status; };
            timer.Start();
            client.Start();

            if (config.ApplicationId.Contains("PASTE_")) ShowSettings();
        }

        private void Toggle(object sender, EventArgs e)
        {
            bool stopping = toggleItem.Text.StartsWith("Stop");
            client.SetEnabled(!stopping);
            toggleItem.Text = stopping ? "Start presence" : "Stop presence";
        }

        private void ShowSettings()
        {
            using (SettingsForm form = new SettingsForm(config))
            {
                if (form.ShowDialog() != DialogResult.OK) return;
                config = form.Result;
                ConfigStore.Save(config);
                SetStartup(config.StartWithWindows);
                client.Update(config);
                toggleItem.Text = "Stop presence";
            }
        }

        private static void SetStartup(bool enabled)
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            {
                if (enabled)
                    key.SetValue("N-Presence", "\"" + Application.ExecutablePath + "\"");
                else
                    key.DeleteValue("N-Presence", false);
            }
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            client.Dispose();
            tray.Visible = false;
            tray.Dispose();
            base.ExitThreadCore();
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool created;
            using (Mutex mutex = new Mutex(true, "N-Presence-SingleInstance", out created))
            {
                if (!created) return;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayContext());
            }
        }
    }
}
