using System.Diagnostics;
using System.Text;
using System.Windows.Forms;
using Bot.Core;
using Bot.Core.Config;
using Bot.Core.Memory;
using Bot.Core.Vision;

namespace Bot.App;

internal static class Program
{
    private const string MutexName = "Local\\ChatBot.SingleInstance.v12";

    [STAThread]
    private static void Main(string[] args)
    {
        // 运维：清空全部事件记忆（先备份 data\bot.db*），不启动机器人。
        if (args.Any(a => string.Equals(a, "--clear-events", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(a, "/clear-events", StringComparison.OrdinalIgnoreCase)))
        {
            ClearEvents();
            return;
        }

        // 生成《设置说明》后直接退出，不启动机器人。
        var dumpIndex = Array.FindIndex(args, a => string.Equals(a, "--dump-params", StringComparison.OrdinalIgnoreCase));
        if (dumpIndex >= 0)
        {
            var target = args.Length > dumpIndex + 1 ? args[dumpIndex + 1] : "设置说明.md";
            ParamDoc.Write(target);
            return;
        }

        // 运维诊断：用本机 Windows OCR 读一张图并写结果文件（不启动机器人、不联网）。
        // 用法：Bot.App.exe --ocr <图片路径> [结果文件]；结果文件默认 ocr-result.txt。
        var ocrIndex = Array.FindIndex(args, a => string.Equals(a, "--ocr", StringComparison.OrdinalIgnoreCase));
        if (ocrIndex >= 0)
        {
            var imagePath = args.Length > ocrIndex + 1 ? args[ocrIndex + 1] : string.Empty;
            var outputPath = args.Length > ocrIndex + 2
                ? args[ocrIndex + 2]
                : Path.Combine(Environment.CurrentDirectory, "ocr-result.txt");
#if NO_OCR
            var report = new StringBuilder();
            report.AppendLine("engine=未包含 OCR");
            report.AppendLine("status=" + UnavailableOcrEngine.Reason);
            report.AppendLine("ok=false");
            report.AppendLine("error=" + UnavailableOcrEngine.Reason);
            WriteReport(outputPath, report);
            Environment.ExitCode = 2;
#else
            Environment.ExitCode = RunOcrProbe(imagePath, outputPath);
#endif
            return;
        }

        var headless = args.Any(a => string.Equals(a, "--headless", StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(a, "/headless", StringComparison.OrdinalIgnoreCase));

        using var mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew && !headless)
        {
            MessageBox.Show("聊天机器人已经在运行了，请查看系统托盘。", "聊天机器人",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var host = new BotHost();

        try
        {
            host.StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            if (headless)
            {
                Console.Error.WriteLine("启动失败：" + ex);
            }
            else
            {
                MessageBox.Show("启动失败：\n" + ex.Message + "\n\n日志目录：" + host.LogDirectory,
                    "聊天机器人", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            return;
        }

        var url = $"http://{host.Settings.Server.Host}:{host.Settings.Server.Port}";

        if (headless)
        {
            // 无界面模式：给 Windows 服务 / Linux 服务器 / 自动化验证用。
            Console.WriteLine($"机器人已启动（headless）：{url}");
            Thread.Sleep(Timeout.Infinite);
            return;
        }

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var tray = new TrayContext(host, url);

        if (host.Settings.Server.OpenBrowserOnStart)
        {
            tray.OpenWeb();
        }

        Application.Run(tray);

        try
        {
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            // 退出路径不再打扰用户
        }
    }

#if !NO_OCR
    /// <summary>运维诊断：用本机 Windows OCR 读一张图，把引擎状态、原始结果与规范化结果写到文件。</summary>
    private static int RunOcrProbe(string imagePath, string outputPath)
    {
        var report = new StringBuilder();
        try
        {
            var engine = new WindowsOcrEngine();
            report.AppendLine("engine=" + engine.Name);
            report.AppendLine("status=" + engine.Status);
            if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            {
                report.AppendLine("ok=false");
                report.AppendLine("error=图片文件不存在");
                WriteReport(outputPath, report);
                return 2;
            }

            var bytes = File.ReadAllBytes(imagePath);
            var result = engine.ReadTextAsync(bytes, CancellationToken.None).GetAwaiter().GetResult();
            report.AppendLine("image=" + Path.GetFileName(imagePath));
            report.AppendLine("bytes=" + bytes.Length);
            report.AppendLine("ok=" + (result.Ok ? "true" : "false"));
            if (!result.Ok)
            {
                report.AppendLine("error=" + result.Error);
                WriteReport(outputPath, report);
                return 1;
            }

            var normalized = ImageTextProcessor.NormalizeAndTruncate(result.Text, 300);
            report.AppendLine("[raw]");
            report.AppendLine(result.Text ?? string.Empty);
            report.AppendLine("[/raw]");
            report.AppendLine("[normalized]");
            report.AppendLine(normalized.Text);
            report.AppendLine("[/normalized]");
            report.AppendLine("truncated=" + (normalized.Truncated ? "true" : "false"));
            WriteReport(outputPath, report);
            return normalized.IsEmpty ? 1 : 0;
        }
        catch (Exception ex)
        {
            report.AppendLine("ok=false");
            report.AppendLine("error=" + ex.Message);
            WriteReport(outputPath, report);
            return 1;
        }
    }
#endif

    private static void WriteReport(string outputPath, StringBuilder report)
    {
        var full = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(full, report.ToString(), new UTF8Encoding(false));
    }

    /// <summary>一次性清空事件记忆：按当前连接（合并开启时含另一边）备份对应库，再清事件与待重放总结。</summary>
    private static void ClearEvents()
    {
        var trace = Path.Combine(AppContext.BaseDirectory, "clear-events.log");
        try
        {
            using var running = new Mutex(true, MutexName, out var createdNew);
            if (!createdNew)
            {
                throw new InvalidOperationException("机器人仍在运行，请先退出托盘程序再清空事件记忆。");
            }

            var settings = SettingsStore.Load(AppPaths.SettingsFile, out _);
            var active = AppPaths.ResolveConnectionType(settings);
            var targets = new List<ProfileStorage> { AppPaths.ResolveProfile(active) };
            if (settings.CrossSourceMemory.Enabled && active is "qq" or "snowluma")
            {
                var other = AppPaths.ResolveProfile(active == "qq" ? "snowluma" : "qq");
                if (File.Exists(other.DbFile))
                {
                    targets.Add(other);
                }
            }

            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            foreach (var target in targets)
            {
                if (!File.Exists(target.DbFile))
                {
                    File.AppendAllText(trace, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} skip source={target.Source} db={target.DbFile} (不存在){Environment.NewLine}");
                    continue;
                }

                Directory.CreateDirectory(target.Root);
                var backupDir = Path.Combine(target.Root, "backup-before-clear-" + stamp);
                Directory.CreateDirectory(backupDir);
                foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
                {
                    var source = target.DbFile + suffix;
                    if (File.Exists(source))
                    {
                        File.Copy(source, Path.Combine(backupDir, Path.GetFileName(source)));
                    }
                }

                using var db = new Db(target.DbFile);
                db.Initialize();
                var cleared = new EventStore(db, SystemClock.Instance, new MemoryOpLog(db)).ClearAll();
                // 启动恢复会把 summary_raw 重放成事件；只删当前目标库里的待重放原文。
                db.Exec("DELETE FROM wal_pending WHERE kind='summary_raw'");
                File.AppendAllText(trace, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} cleared={cleared} source={target.Source} db={target.DbFile} backup={backupDir}{Environment.NewLine}");
                Console.WriteLine($"已清空 {target.Source} 的 {cleared} 条事件记忆；备份目录：{backupDir}");
            }
        }
        catch (Exception ex)
        {
            File.AppendAllText(trace, "ERROR " + ex + Environment.NewLine);
            Console.Error.WriteLine(ex);
        }
    }
}
