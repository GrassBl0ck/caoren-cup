using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

internal static class IncrementalUpdate
{
    const string UpgradeCode = "{90E789CA-230D-5CA2-80E8-A4BC7C42D42D}";
    const string Exe = "草台杯客户端.exe";
    const string Title = "草台杯客户端增量更新";

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    static extern uint MsiGetProductInfo(string product, string property, StringBuilder value, ref uint length);

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, StringBuilder product);

    static string ExistingRoot()
    {
        var product = new StringBuilder(39);
        for (uint i = 0; MsiEnumRelatedProducts(UpgradeCode, 0, i, product) == 0; i++)
        {
            uint length = 2048;
            var location = new StringBuilder((int)length);
            if (MsiGetProductInfo(product.ToString(), "InstallLocation", location, ref length) == 0 &&
                location.Length != 0 && File.Exists(Path.Combine(location.ToString(), Exe))) return location.ToString();
        }
        foreach (var baseDir in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Apps") })
            foreach (var name in new[] { "草台杯客户端", "caoren-cup-desktop-client" })
            {
                string candidate = Path.Combine(baseDir, name);
                if (File.Exists(Path.Combine(candidate, Exe))) return candidate;
            }
        using (var choose = new OpenFileDialog { Title = "选择现有的草台杯客户端程序", Filter = Exe + "|" + Exe })
            return choose.ShowDialog() == DialogResult.OK ? Path.GetDirectoryName(choose.FileName) : null;
    }

    static string Hex(byte[] bytes) { return BitConverter.ToString(bytes); }

    static string Hash(string file)
    {
        using (var hash = SHA256.Create())
        using (var input = File.OpenRead(file)) return Hex(hash.ComputeHash(input));
    }

    static byte[] ReadExact(BinaryReader reader, int length)
    {
        byte[] data = reader.ReadBytes(length);
        if (data.Length != length) throw new IOException("更新数据不完整。");
        return data;
    }

    static string PrepareExecutable(BinaryReader reader, int count, string exe, string nextExe,
                                    string actualExe, string actualAsar, string newAsar)
    {
        for (int i = 0; i < count; i++)
        {
            string oldExe = Hex(ReadExact(reader, 32)), newExe = Hex(ReadExact(reader, 32));
            string oldAsar = Hex(ReadExact(reader, 32));
            long size = reader.ReadInt64();
            int blocks = reader.ReadInt32();
            if (size <= 0 || blocks < 0 || blocks > 128) throw new IOException("增量包格式无效。");
            bool match = (actualExe == oldExe || actualExe == newExe) &&
                         (actualAsar == oldAsar || actualAsar == newAsar);
            bool patch = match && actualExe != newExe;
            if (patch) File.Copy(exe, nextExe);
            using (var output = patch ? File.Open(nextExe, FileMode.Open, FileAccess.Write) : null)
            {
                for (int j = 0; j < blocks; j++)
                {
                    long offset = reader.ReadInt64();
                    int length = reader.ReadInt32();
                    if (length <= 0 || length > 65536 || offset < 0 || offset > size - length)
                        throw new IOException("增量区块无效。");
                    byte[] block = ReadExact(reader, length);
                    if (patch) { output.Position = offset; output.Write(block, 0, length); }
                }
            }
            if (!match) continue;
            if (new FileInfo(exe).Length != size || (patch && Hash(nextExe) != newExe))
                throw new IOException("客户端程序校验失败，未替换原文件。");
            return newExe;
        }
        throw new IOException("当前客户端与增量包不匹配，未修改原文件。请到官网下载新版 MSI 安装包。");
    }

    static void Apply(string root)
    {
        var exe = Path.Combine(root, Exe);
        var asar = Path.Combine(root, "resources", "app.asar");
        var suffix = ".caoren-" + Guid.NewGuid().ToString("N");
        string nextExe = exe + suffix, nextAsar = asar + suffix;
        var backups = new List<Tuple<string, string>>();
        try
        {
            using (var raw = Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkshopUpdate"))
            using (var reader = new BinaryReader(new GZipStream(raw, CompressionMode.Decompress)))
            {
                if (Encoding.ASCII.GetString(ReadExact(reader, 6)) != "CCUPD2") throw new IOException("增量包无效。");
                string newAsar = Hex(ReadExact(reader, 32));
                int appSize = reader.ReadInt32(), count = reader.ReadInt32();
                if (appSize <= 0 || appSize > 16 * 1024 * 1024 || count <= 0 || count > 32)
                    throw new IOException("增量包格式无效。");
                var app = ReadExact(reader, appSize);
                string actualExe = Hash(exe), actualAsar = Hash(asar);
                string newExe = PrepareExecutable(reader, count, exe, nextExe, actualExe, actualAsar, newAsar);
                if (actualExe == newExe && actualAsar == newAsar) return;
                File.WriteAllBytes(nextAsar, app);
                if (Hash(nextAsar) != newAsar || Hash(exe) != actualExe || Hash(asar) != actualAsar)
                    throw new IOException("更新文件校验失败，未替换原文件。");
                if (actualExe != newExe) Replace(nextExe, exe, suffix, backups);
                if (actualAsar != newAsar) Replace(nextAsar, asar, suffix, backups);
            }
        }
        catch
        {
            for (int i = backups.Count - 1; i >= 0; i--)
                File.Replace(backups[i].Item2, backups[i].Item1, null);
            throw;
        }
        finally
        {
            TryDelete(nextExe);
            TryDelete(nextAsar);
        }
        foreach (var backup in backups) TryDelete(backup.Item2);
    }

    static void Replace(string source, string target, string suffix, List<Tuple<string, string>> backups)
    {
        string saved = target + suffix + ".bak";
        File.Replace(source, target, saved);
        backups.Add(Tuple.Create(target, saved));
    }

    static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (IOException) {} catch (UnauthorizedAccessException) {}
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool test = args.Length == 2 && args[0] == "--verify-install";
        bool elevated = args.Length == 2 && args[0] == "--apply-to";
        try
        {
            string root = test || elevated ? Path.GetFullPath(args[1]) : ExistingRoot();
            if (root == null) return 0;
            try { Apply(root); }
            catch (UnauthorizedAccessException)
            {
                if (test || elevated) throw;
                Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    "--apply-to \"" + root.TrimEnd(Path.DirectorySeparatorChar) + "\"") { UseShellExecute = true, Verb = "runas" });
                return 0;
            }
            if (!test) MessageBox.Show("更新完成。请重新打开草台杯客户端。", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 0;
        }
        catch (Exception error)
        {
            if (!test) MessageBox.Show(error.Message + "\n如果旧客户端仍在运行，请先完全退出后再重试。", Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }
}
