using System;
using System.IO;
using System.Linq;
using System.Text;
using DivoomUsbLog;

class TestSessionLog
{
    static void Require(bool ok) { if (!ok) throw new Exception("Session log assertion failed"); }

    static int Main(string[] args)
    {
        try { Run(args); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + ": " + e.Message + "\n" + e.StackTrace); return 1; }
    }

    static void Run(string[] args)
    {
        string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "DivoomTest-" + Guid.NewGuid())).FullName;
        var now = new DateTime(2026, 12, 21, 9, 29, 59);
        Require(SessionLog.Name("Pixoo16", now) == "pixoo16_2026-12-21_9_29_59.log");
        Require(SessionLog.Name("../bad", now).StartsWith("divoom_"));
        var h = new SessionLog(null);
        byte[] data = Enumerable.Repeat((byte)'a', SessionLog.Limit).ToArray();
        Encoding.UTF8.GetBytes("中文").CopyTo(data, 0);
        h.Begin("AstroToo", now);
        h.Write(data, data.Length);
        Require(h.Snapshot().SequenceEqual(data) && !h.Truncated);
        h.Write(new byte[] { 98 }, 1);
        var expected = data.Skip(3).Concat(new byte[] { 98 }).ToArray();
        Require(h.Truncated && h.Snapshot().SequenceEqual(expected));
        Require(Directory.GetFiles(dir).Length == 0);
        h.SetFolder(dir);
        var file = h.PathName;
        using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new BinaryReader(f))
            Require(reader.ReadBytes(expected.Length).SequenceEqual(expected));
        h.Write(data, data.Length);
        Require(new FileInfo(file).Length == expected.Length + data.Length);
        h.SetFolder(null);
        h.Write(data, 7);
        Require(new FileInfo(file).Length == expected.Length + data.Length);
        h.End();
        Require(h.Snapshot().Length == SessionLog.Limit);
        h.SetFolder(dir);
        foreach (string suffix in new[] {"", "_1"}) {
            h.Begin("Pixoo16", now);
            Require(Path.GetFileName(h.PathName) == "pixoo16_2026-12-21_9_29_59" + suffix + ".log");
            h.Write(data, 9);
            h.End();
        }
        h.SetFolder(Path.Combine(dir, "missing"));
        h.Begin("Pixoo16", now);
        Require(h.Error != null && h.Folder == null);
        h.Write(data, 23);
        h.End();
        Require(h.Snapshot().Length == SessionLog.Limit);
        if (args.Length == 1 && args[0] == "--live") {
            var adb = new Adb(Adb.Locate());
            string hint;
            var board = adb.Scan(out hint).Single();
            h = new SessionLog(null);
            string path;
            using (var c = new Capture(adb, board, h)) {
                System.Threading.Thread.Sleep(3500);
                Require(c.Ready && !c.Ended && h.Snapshot().Length > 0);
                c.Drain();
                h.SetFolder(dir);
                path = h.PathName;
                System.Threading.Thread.Sleep(3500);
            }
            byte[] saved = File.ReadAllBytes(path);
            Require(saved.Length > 0 && saved.SequenceEqual(h.Snapshot()));
            Console.WriteLine("Live {0}, saved {1} bytes, automatic file matches manual snapshot", board.Model, saved.Length);
        }
        foreach (string path in Directory.GetFiles(dir,"*.log")) File.Delete(path);
        Directory.Delete(dir);
        Console.WriteLine("PASS 10 MiB rollover, UTF-8, backfill, streaming, stop, reconnect, collision and failure");
    }
}
