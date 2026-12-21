using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace DivoomUsbLog
{
    internal sealed class Viewer : Form
    {
        const int Limit = 1024 * 1024;
        readonly Adb adb;
        readonly Label status = new Label { AutoSize = true };
        readonly Label stats = new Label { AutoSize = true };
        readonly ListBox choices = new ListBox {
            BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, IntegralHeight = false
        };
        readonly Panel picker = new Panel { Dock = DockStyle.Top, Visible = false };
        readonly TextBox search = new TextBox { Width = 156 };
        readonly RichTextBox log = new RichTextBox {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, ReadOnly = true,
            BackColor = Color.FromArgb(15, 22, 32), ForeColor = Color.FromArgb(208, 226, 231),
            Font = new Font("Consolas", 11), DetectUrls = false, WordWrap = false,
            ScrollBars = RichTextBoxScrollBars.Both, HideSelection = false
        };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 80 };
        Board[] boards = new Board[0];
        Capture capture;
        Button pause, autoSave;
        SessionLog history = new SessionLog(null);
        readonly Label storage = new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft };
        string lastModel;
        bool paused, scanning, updating, greeted;
        string lastKey, candidate, selected;
        int scans;
        DateTime nextScan, retry;
        static readonly Color Teal = Color.FromArgb(0, 112, 102);
        static readonly Color Ink = Color.FromArgb(26, 47, 63);

        static Button ActionButton(string label, EventHandler click)
        {
            var b = new Button {
                Text = label, FlatStyle = FlatStyle.Flat, BackColor = Color.White, ForeColor = Ink,
                Size = new Size(82, 32), Margin = new Padding(6, 0, 0, 0), Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(194, 208, 218);
            b.Click += click;
            return b;
        }

        public Viewer(Adb bridge)
        {
            adb = bridge;
            Text = "Divoom USB Log  " + Updates.Current;
            Font = new Font("Microsoft YaHei UI", 9.5f);
            ForeColor = Ink;
            BackColor = Color.FromArgb(243, 247, 250);
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1024, 640);
            MinimumSize = new Size(900, 430);
            AutoScaleMode = AutoScaleMode.Dpi;
            var bar = new Panel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(16, 15, 16, 15) };
            bar.Controls.Add(new Label { Text = "Divoom  /  USB 日志", Font = new Font(Font.FontFamily, 13, FontStyle.Bold),
                AutoSize = true, Location = new Point(15, 18) });
            var actions = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 644, WrapContents = false };
            updateButton = ActionButton("检查更新", delegate { CheckUpdates(true); });
            updateButton.Width = 122;
            Shown += delegate {
                if (bridge != null) {
                    ChooseFolder();
                    timer.Start();
                }
                CheckUpdates(false);
            };
            search.Margin = new Padding(0, 3, 0, 0);
            pause = ActionButton("暂停显示", delegate { SetPaused(!paused); });
            actions.Controls.AddRange(new Control[] {
                search, ActionButton("查找", delegate { FindNext(); }), pause,
                ActionButton("清屏", delegate { if (capture != null) capture.Drain(); log.Clear(); }),
                ActionButton("手动保存", delegate { SaveLog(); }), updateButton
            });
            bar.Controls.Add(actions);

            picker.BackColor = Color.White;
            picker.Padding = new Padding(18, 8, 18, 8);
            picker.Controls.Add(choices);
            picker.Controls.Add(new Label { Dock = DockStyle.Top, Height = 26,
                Text = "发现多台 Divoom 设备，请点击选择要查看的设备", ForeColor = Teal });
            choices.SelectedIndexChanged += delegate {
                if (updating || choices.SelectedIndex < 0) return;
                Board board = (Board)choices.SelectedItem;
                selected = board.Key;
                retry = DateTime.MinValue;
                Connect(board);
            };

            var footer = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(16, 9, 16, 6) };
            status.Location = new Point(15, 10);
            stats.Dock = DockStyle.Right;
            footer.Controls.AddRange(new Control[] { status, stats });
            var saveBar = new Panel { Dock = DockStyle.Bottom, Height = 38, Padding = new Padding(16, 3, 16, 3) };
            autoSave = ActionButton("自动保存", delegate {
                if (history.Folder == null) ChooseFolder();
                else history.SetFolder(null);
                StorageStatus();
            });
            autoSave.Width = 120;
            autoSave.Dock = DockStyle.Right;
            saveBar.Controls.AddRange(new Control[] { storage, autoSave });
            StorageStatus();
            var terminal = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 10, 10), BackColor = log.BackColor };
            terminal.Controls.Add(log);
            Controls.AddRange(new Control[] { terminal, picker, bar, saveBar, footer });
            KeyPreview = true;
            KeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Control && e.KeyCode == Keys.F) { search.Focus(); search.SelectAll(); e.SuppressKeyPress = true; }
                if (search.Focused && e.KeyCode == Keys.Enter) { FindNext(); e.SuppressKeyPress = true; }
            };
            FormClosed += delegate { timer.Stop(); timer.Dispose(); Disconnect(); };
            Info(bridge == null ? "缺少 divoom-adb.exe，请重新安装 Divoom USB Log" : "正在查找 USB 设备…");
            if (bridge != null) {
                timer.Tick += delegate { RefreshLog(); StorageStatus(); };
            }
        }

        readonly Button updateButton;
        Asset offer;
        string verifiedPath;

        async void CheckUpdates(bool manual)
        {
            if (!updateButton.Enabled) return;
            updateButton.Enabled = false;
            try {
                if (offer == null) {
                    updateButton.Text = "检查中…";
                    offer = await Updates.Query(Updates.Current);
                    if (IsDisposed) return;
                    if (offer == null) {
                        if (manual) MessageBox.Show(this, "当前已是最新版本 " + Updates.Current, "检查更新");
                        return;
                    }
                }
                if (!manual) return;
                string version = offer.Version + (offer.Preview ? "（测试版）" : "");
                if (verifiedPath == null) {
                    if (MessageBox.Show(this, "从 Divoom 官方 GitHub 仓库下载 " + version + "？\n下载期间继续接收日志。",
                        "发现新版本", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                    updateButton.Text = "下载中…";
                    verifiedPath = await Updates.Download(offer);
                    if (IsDisposed) return;
                }
                if (MessageBox.Show(this, "已校验安装包 " + version + "。现在打开安装向导并退出日志工具？\n若未开启自动保存，请先取消并手动保存。",
                    "安装更新", MessageBoxButtons.OKCancel, MessageBoxIcon.Information,
                    MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
                using (var file = new FileStream(verifiedPath, FileMode.Open, FileAccess.Read, FileShare.Read)) {
                    Updates.Verify(file, offer);
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(verifiedPath) {
                        UseShellExecute = true, Verb = "open"
                    });
                }
                Close();
            } catch (Exception e) {
                if (manual && !IsDisposed) MessageBox.Show(this, "更新未完成，请稍后重试。\n" + e.Message, "检查更新");
                offer = null;
                verifiedPath = null;
            } finally {
                if (!IsDisposed) {
                    updateButton.Text = offer == null ? "检查更新" :
                        (verifiedPath == null ? "更新 " : "安装 ") + offer.Version;
                    updateButton.BackColor = offer == null ? Color.White : Color.Honeydew;
                    updateButton.Enabled = true;
                }
            }
        }

        void Info(string text)
        {
            status.ForeColor = capture != null && capture.Ready && !capture.Ended ? Teal : Ink;
            status.Text = text;
        }

        void SetPaused(bool value)
        {
            paused = value;
            pause.Text = value ? "继续显示" : "暂停显示";
            pause.ForeColor = value ? Color.White : Ink;
            pause.BackColor = value ? Teal : Color.White;
        }

        void FindNext()
        {
            if (search.Text.Length == 0) { search.Focus(); return; }
            SetPaused(true);
            int found = log.Find(search.Text, log.SelectionStart + log.SelectionLength, RichTextBoxFinds.None);
            if (found < 0) found = log.Find(search.Text, 0, RichTextBoxFinds.None);
            search.BackColor = found < 0 ? Color.MistyRose : Color.White;
            if (found >= 0) log.ScrollToCaret();
        }

        void ChooseFolder()
        {
            using (var picker = new FolderBrowserDialog {
                Description = "选择 USB 日志自动保存目录。取消后仅在内存中保留最近 10 MiB，可随时手动保存。",
                ShowNewFolderButton = true
            }) {
                const string key = @"HKEY_CURRENT_USER\Software\Divoom\USBLog";
                try { picker.SelectedPath = Microsoft.Win32.Registry.GetValue(key, "LogFolder", "") as string ?? ""; }
                catch (Exception) { /* Optional preference. */ }
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                history.SetFolder(picker.SelectedPath);
                try { Microsoft.Win32.Registry.SetValue(key, "LogFolder", picker.SelectedPath); }
                catch (Exception) { /* Logging works without preferences. */ }
                StorageStatus();
            }
        }

        void StorageStatus()
        {
            string folder = history.Folder, path = history.PathName, error = history.Error;
            autoSave.Text = folder == null ? "自动保存" : "停止自动保存";
            storage.ForeColor = error != null ? Color.Firebrick : folder == null ? Ink : Teal;
            storage.Text = (error != null ? "自动保存失败 · " + error :
                path != null ? "正在保存 · " + path :
                folder != null ? "等待连接 · 自动保存至 " + folder : "未开启自动保存 · 可手动保存最近 10 MiB")
                + (history.Truncated ? "  ·  缓冲已滚动" : "");
        }

        void SaveLog()
        {
            using (var dialog = new SaveFileDialog {
                Filter = "日志文件 (*.log)|*.log|文本文件 (*.txt)|*.txt",
                FileName = SessionLog.Name(lastModel, DateTime.Now),
                InitialDirectory = history.Folder ?? ""
            }) {
                byte[] snapshot = history.Snapshot();
                if (snapshot.Length == 0) { MessageBox.Show(this, "还没有可保存的日志。", "手动保存"); return; }
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllBytes(dialog.FileName, snapshot); }
                catch (Exception e) { MessageBox.Show(this, e.Message, "保存日志失败"); }
            }
        }

        void Append(string chunk)
        {
            if (chunk.Length == 0) return;
            if (log.TextLength + chunk.Length > Limit) {
                log.Select(0, Math.Min(log.TextLength, log.TextLength + chunk.Length - Limit + Limit / 4));
                log.SelectedText = "";
            }
            log.AppendText(chunk);
            log.Select(log.TextLength, 0);
            log.ScrollToCaret();
        }

        void Disconnect()
        {
            if (capture == null) return;
            Capture old = capture;
            capture = null;
            old.Dispose();
            if (!IsDisposed && !Disposing && !log.IsDisposed) Append(old.Drain());
        }

        void Connect(Board board)
        {
            if (capture != null && capture.Device.Key == board.Key) return;
            Disconnect();
            if (DateTime.UtcNow < retry) return;
            if (lastKey != board.Key) {
                log.Clear();
                history = new SessionLog(history.Folder);
            }
            lastModel = board.Model;
            lastKey = board.Key;
            greeted = false;
            SetPaused(false);
            try {
                capture = new Capture(adb, board, history);
                Info("正在连接  ·  " + board);
            } catch (Exception e) {
                Info("打开失败 · " + e.Message);
                retry = DateTime.UtcNow.AddSeconds(3);
            }
        }

        // Delay automatic selection by one scan so devices on a hub can enumerate together.
        internal void UpdateDevices(Board[] items, string hint)
        {
            string only = items.Length == 1 ? items[0].Key : null;
            scans = only == candidate ? Math.Min(scans + 1, 2) : 1;
            candidate = only;
            if (!items.Any(b => b.Key == selected)) selected = null;
            if (capture != null && !items.Any(b => b.Key == capture.Device.Key)) {
                Disconnect();
                Info("设备已断开");
            }
            if (!items.Select(b => b.Key).SequenceEqual(boards.Select(b => b.Key))) {
                boards = items;
                updating = true;
                choices.BeginUpdate();
                choices.Items.Clear();
                choices.Items.AddRange(items);
                choices.SelectedIndex = Array.FindIndex(items, b => b.Key == selected);
                choices.EndUpdate();
                updating = false;
            }
            if (items.Length == 0) {
                picker.Visible = false;
                Info(hint);
                return;
            }
            picker.Visible = items.Length > 1;
            if (picker.Visible) picker.Height = 46 + Math.Min(5, items.Length) * choices.ItemHeight;
            if (items.Length > 1 && selected == null) {
                Disconnect();
                Info("请选择设备");
                return;
            }
            Board target = selected == null ? null : items.First(b => b.Key == selected);
            if (target == null && items.Length == 1 && scans >= 2) target = items[0];
            if (target != null) Connect(target);
            else if (items.Length == 1) Info("已发现 Divoom 设备，正在确认连接…");
        }

        void RefreshLog()
        {
            if (capture != null) {
                if (!greeted && capture.Ready) {
                    greeted = true;
                    Append("\r\n── " + capture.Device + DateTime.Now.ToString("   HH:mm:ss") + " ──\r\n");
                }
                if (!paused) Append(capture.Drain());
                stats.Text = String.Format("{0:N0} B    {1}", Interlocked.Read(ref capture.Bytes), paused ? "显示已暂停" : "UTF-8");
                if (capture.Ended || (!capture.Ready && (DateTime.UtcNow - capture.Started).TotalSeconds > 5)) {
                    string lastError = capture.Ended ? capture.State : "日志握手超时";
                    Disconnect();
                    retry = DateTime.UtcNow.AddSeconds(3);
                    Info(lastError + "，正在重试");
                } else {
                    Info(capture.State + "  ·  " + capture.Device);
                }
            } else {
                stats.Text = "";
            }
            if (scanning || DateTime.UtcNow < nextScan) return;
            scanning = true;
            nextScan = DateTime.UtcNow.AddMilliseconds(1100);
            ThreadPool.QueueUserWorkItem(delegate {
                string hint;
                Board[] found = null;
                try { found = adb.Scan(out hint); }
                catch (Exception e) { hint = e.Message; }
                try {
                    BeginInvoke((Action)delegate {
                        scanning = false;
                        if (IsDisposed || Disposing) return;
                        if (found != null) UpdateDevices(found, hint);
                        else if (capture == null) Info(hint);
                    });
                } catch (InvalidOperationException) {}
            });
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string path = Adb.Locate();
            Application.Run(new Viewer(path == null ? null : new Adb(path)));
        }
    }
}
