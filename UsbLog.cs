using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace DivoomUsbLog
{
    internal sealed class Board
    {
        public string Model, Serial, Transport;
        public string Key { get { return Model + "/" + Transport; } }
        public override string ToString()
        {
            return Model + "      USB #" + Transport + "      " + Serial;
        }

        public static Board[] Parse(string output)
        {
            var result = new List<Board>();
            foreach (string line in output.Split('\n'))
            {
                string[] fields = Regex.Split(line.Trim(), @"\s+");
                // Model is metadata, serial is display-only. ADB transport_id routes this session.
                if (fields.Length < 6 || fields[1] != "device" ||
                    !fields.Contains("product:Divoom", StringComparer.OrdinalIgnoreCase) ||
                    !fields.Contains("device:divoom_log_v1")) continue;
                string model = fields.FirstOrDefault(s => s.StartsWith("model:") && s.Length > 6);
                string transport = fields.FirstOrDefault(s => Regex.IsMatch(s, @"^transport_id:[1-9][0-9]*$"));
                if (model != null && transport != null)
                    result.Add(new Board { Model = model.Substring(6), Serial = fields[0],
                                           Transport = transport.Substring(13) });
            }
            return result.OrderBy(b => b.Model).ThenBy(b => b.Transport).ToArray();
        }
    }

    internal sealed class Adb
    {
        readonly string exe;
        public Adb(string path) { exe = path; }

        public static string Locate()
        {
            string bundled = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "divoom-adb.exe");
            if (File.Exists(bundled)) return bundled;
            var paths = new [] {
                AppDomain.CurrentDomain.BaseDirectory,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                             @"Android\Sdk\platform-tools")
            }.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
            foreach (string dir in paths)
            {
                string root = dir.Trim().Trim('"');
                if (!Path.IsPathRooted(root)) continue;
                string path = Path.Combine(root, "adb.exe");
                if (File.Exists(path)) return path;
            }
            return null;
        }

        Process Start(string args)
        {
            var info = new ProcessStartInfo(exe, args) {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
            };
            var p = Process.Start(info);
            p.BeginErrorReadLine();
            return p;
        }

        public Board[] Scan(out string hint)
        {
            using (var p = Start("devices -l"))
            {
                var read = p.StandardOutput.ReadToEndAsync();
                if (!p.WaitForExit(4500)) {
                    Stop(p);
                    throw new IOException("ADB 响应超时，正在重试");
                }
                string text = read.GetAwaiter().GetResult();
                if (p.ExitCode != 0) throw new IOException("ADB 枚举失败，正在重试");
                hint = "等待 Divoom 设备，请使用 USB 数据线、退出 U 盘模式并确认固件支持 USB 日志";
                return Board.Parse(text);
            }
        }

        public Process Open(Board board)
        {
            // Target the exact transport even when two boards report the same serial.
            return Start("-t " + board.Transport + " shell -n divoom_log");
        }

        public static void Stop(Process p)
        {
            if (p == null) return;
            try { if (!p.HasExited) p.Kill(); }
            catch (InvalidOperationException) {}
            catch (System.ComponentModel.Win32Exception) {}
        }
    }

    // The UI drains the reader in batches. Do not wait for painting on the USB path.
    internal sealed class Capture : IDisposable
    {
        const int Limit = 512 * 1024;
        readonly StringBuilder pending = new StringBuilder();
        readonly Process process;
        public readonly Board Device;
        public readonly DateTime Started = DateTime.UtcNow;
        public volatile string State = "正在连接";
        public volatile bool Ended;
        public volatile bool Ready;
        public long Bytes;
        bool escaped, csi, cr;

        readonly Thread reader;
        readonly SessionLog history;

        public Capture(Adb adb, Board board, SessionLog history)
        {
            Device = board;
            process = adb.Open(board);
            this.history = history;
            reader = new Thread(Read) { IsBackground = true };
            reader.Start();
        }

        void Read()
        {
            try {
                var input = process.StandardOutput.BaseStream;
                var header = new StringBuilder();
                int b;
                while ((b = input.ReadByte()) >= 0 && b != '\n' && header.Length <= 128)
                    header.Append((char)b);
                string hello = b == '\n' ? header.ToString().TrimEnd('\r') : "";
                if (hello != "DIVOOM_LOG/1 " + Device.Model) {
                    State = hello == "DIVOOM_LOG/1 BUSY" ? "日志通道已占用，请关闭其他接收窗口" :
                            "日志握手失败，请检查固件和 ADB 连接";
                    return;
                }
                State = "已连接";
                history.Begin(Device.Model, DateTime.Now);
                Ready = true;
                var bytes = new byte[8192];
                var decoder = Encoding.UTF8.GetDecoder();
                var data = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
                int count;
                while ((count = input.Read(bytes, 0, bytes.Length)) > 0) {
                    history.Write(bytes, count);
                    Interlocked.Add(ref Bytes, count);
                    int n = decoder.GetChars(bytes, 0, count, data, 0);
                    lock (pending) {
                        if (pending.Length + n > Limit) {
                            pending.Clear();
                            pending.AppendLine("[USB LOG] 显示缓冲区已满，略过部分日志");
                        }
                        for (int i = 0; i < n; i++) {
                            char c = data[i];
                            if (escaped) { escaped = false; csi = c == '['; continue; }
                            if (csi) { if (c >= '@' && c <= '~') csi = false; continue; }
                            if (c == '\x1b') { escaped = true; continue; }
                            if ((c == '\r' || c == '\n') && !cr) pending.AppendLine();
                            else if (c == '\t' || c >= ' ') pending.Append(c);
                            cr = c == '\r';
                        }
                    }
                }
                State = "连接已断开";
            } catch (Exception e) {
                State = "接收中断 · " + e.Message;
            } finally {
                history.End();
                Ended = true;
            }
        }

        public string Drain()
        {
            lock (pending) {
                string text = pending.ToString();
                pending.Clear();
                return text;
            }
        }

        public void Dispose()
        {
            try {
                process.StandardInput.Close();
                if (!process.WaitForExit(400)) Adb.Stop(process);
            } catch (IOException) { Adb.Stop(process); }
            finally {
                reader.Join();
                process.Dispose();
            }
        }
    }
}
