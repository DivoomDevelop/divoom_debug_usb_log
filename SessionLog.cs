using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace DivoomUsbLog
{
    // The reader owns the incoming bytes. Painting, searching and clearing never drain history.
    internal sealed class SessionLog
    {
        public const int Limit = 10 * 1024 * 1024;
        readonly byte[] ring = new byte[Limit];
        readonly object gate = new object();
        int next, used;
        FileStream file;
        string model;
        public volatile string Folder, PathName, Error;
        public volatile bool Truncated;

        public SessionLog(string folder) { Folder = folder; }

        public static string Name(string model, DateTime now)
        {
            string prefix = Regex.IsMatch(model ?? "", @"\A[A-Za-z0-9_]{1,64}\z") ?
                model.ToLowerInvariant() : "divoom";
            return prefix + now.ToString("_yyyy-MM-dd_H_mm_ss", CultureInfo.InvariantCulture) + ".log";
        }

        public byte[] Snapshot()
        {
            lock (gate) {
                int start = (next + Limit - used) % Limit;
                int n = used;
                // The oldest character may straddle the eviction boundary.
                while (n > 0 && (ring[start] & 0xc0) == 0x80) { start = (start + 1) % Limit; n--; }
                var bytes = new byte[n];
                int first = Math.Min(n, Limit - start);
                Buffer.BlockCopy(ring, start, bytes, 0, first);
                Buffer.BlockCopy(ring, 0, bytes, first, n - first);
                return bytes;
            }
        }

        void CloseFile()
        {
            var old = file;
            file = null;
            PathName = null;
            if (old != null) {
                try { old.Dispose(); }
                catch (Exception e) { Error = e.Message; Folder = null; }
            }
        }

        void OpenFile(bool backfill, DateTime now)
        {
            Error = null;
            if (Folder == null || model == null) return;
            try {
                string stem = Path.GetFileNameWithoutExtension(Name(model, now));
                for (int i = 0; ; i++) {
                    string path = Path.Combine(Folder, stem + (i == 0 ? "" : "_" + i) + ".log");
                    try {
                        file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                        PathName = path;
                        break;
                    } catch (IOException) { if (i >= 9999 || !File.Exists(path)) throw; }
                }
                if (backfill) {
                    byte[] data = Snapshot();
                    file.Write(data, 0, data.Length);
                    file.Flush();
                }
            } catch (Exception e) { Failed(e); }
        }

        void Failed(Exception e)
        {
            CloseFile();
            Error = e.Message;
            Folder = null;
        }

        public void Begin(string name, DateTime now)
        {
            lock (gate) {
                model = name;
                if (Folder != null) OpenFile(false, now);
            }
        }

        public void End()
        {
            lock (gate) { CloseFile(); model = null; }
        }

        public void SetFolder(string folder)
        {
            lock (gate) {
                CloseFile();
                Folder = folder;
                OpenFile(true, DateTime.Now);
            }
        }

        public void Write(byte[] bytes, int count)
        {
            lock (gate) {
                if (count > Limit - used) Truncated = true;
                int n = Math.Min(count, Limit);
                int first = Math.Min(n, Limit - next);
                Buffer.BlockCopy(bytes, count - n, ring, next, first);
                Buffer.BlockCopy(bytes, count - n + first, ring, 0, n - first);
                next = (next + n) % Limit;
                used = Math.Min(used + n, Limit);
                if (file == null) return;
                try { file.Write(bytes, 0, count); file.Flush(); }
                catch (Exception e) { Failed(e); }
            }
        }
    }
}
