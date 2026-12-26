using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LiteLX;

internal static class EmbeddedLogoSelfTest
{
    private static int TestStartup(string input)
    {
        int checks = 0;
        foreach (string mode in new[] { "custom", "default", "missing", "corrupt", "failure" })
        {
            string operation = null;
            int calls = 0;
            var model = new ModernWindow(() => OriginalModules.ReadLogo(delegate(ProcessStartInfo start) {
                calls++;
                operation = start.WorkingDirectory;
                if (!start.Arguments.StartsWith("--read ") || File.Exists(Path.Combine(operation, "input.bmp")) ||
                    !File.ReadAllText(Path.Combine(operation, "request.json")).Contains("\"read\""))
                    throw new Exception("启动时必须使用只读请求。");
                var state = new LogoFirmwareState { Enabled = (byte)(mode == "default" ? 0 : 1), Width = 320, Height = 180, Formats = 16 };
                string preview = Path.Combine(operation, LogoInstallation.PreviewFile);
                if (mode == "custom" || mode == "default") File.Copy(input, preview);
                if (mode == "corrupt") File.WriteAllText(preview, "无效图片");
                LogoInstallation.WriteJson(Path.Combine(operation, "result.json"), new LogoOperationResult {
                    Success = mode != "failure", Message = mode == "failure" ? "模拟读取失败" : "模拟读取成功", State = state
                });
                return mode == "failure" ? 1 : 0;
            }));
            var window = model.Window;
            window.Opacity = 0;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            try
            {
                window.Show();
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
                var elapsed = Stopwatch.StartNew();
                timer.Tick += delegate {
                    if ((window.IsLoaded && !model.Busy) || elapsed.ElapsedMilliseconds > 10000) frame.Continue = false;
                };
                timer.Start();
                Dispatcher.PushFrame(frame);
                timer.Stop();
                if (calls != 1 || model.Busy || Directory.Exists(operation)) throw new Exception("启动读取次数或临时目录清理异常。");
                var image = (Image)window.FindName("LogoPreview");
                var placeholder = (TextBlock)window.FindName("LogoPlaceholder");
                var status = ((TextBlock)window.FindName("Status")).Text;
                if (mode == "custom" || mode == "default")
                {
                    if (((TextBlock)window.FindName("LogoResolution")).Text != "320 × 180") throw new Exception("未显示固件分辨率。" + status);
                    if (mode == "custom")
                    {
                        var initial = image.Source as BitmapSource;
                        if (initial == null || !initial.IsFrozen || initial.PixelWidth != 80 || placeholder.IsVisible) throw new Exception("启动预览错误。");
                        model.PreviewLogo(input);
                        ((Button)window.FindName("CancelLogo")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        if (image.Source != initial) throw new Exception("取消选择没有恢复启动预览。");
                    }
                    else if (image.Source != null || !placeholder.Text.Contains("默认")) throw new Exception("默认状态不应显示残留图片。");
                }
                else if (image.Source != null || !placeholder.Text.Contains("读取失败") || !status.Contains("读取失败") ||
                    (mode == "failure" && !status.Contains("模拟读取失败"))) throw new Exception("读取失败时应显示明确原因。" + status);
                if (!((Button)window.FindName("UploadLogo")).IsEnabled || !((FrameworkElement)window.FindName("Navigation")).IsEnabled)
                    throw new Exception("启动读取完成后未恢复窗口交互。");
                checks++;
            }
            finally { window.Close(); }
        }
        return checks;
    }

    [STAThread]
    private static int Main()
    {
        string input = Path.GetTempFileName();
        string operation = null;
        int checks = 0;
        try
        {
            using (var bitmap = new System.Drawing.Bitmap(80, 60)) bitmap.Save(input, System.Drawing.Imaging.ImageFormat.Bmp);
            checks += TestStartup(input);
            foreach (string mode in new[] { "success", "failure", "exit", "missing", "malformed", "cancel" })
            {
                bool failed = false;
                try
                {
                    string message = OriginalModules.ApplyLogo(input, delegate(ProcessStartInfo start) {
                        operation = start.WorkingDirectory;
                        if (!File.Exists(start.FileName) || !File.Exists(Path.Combine(operation, "AIToolAPI.dll")))
                            throw new Exception("依赖释放失败");
                        if (!File.Exists(Path.Combine(operation, "request.json"))) throw new Exception("请求缺失");
                        checks++;
                        if (mode == "success")
                        {
                            // 空参数只验证真实 x86 执行器能启动，不进入硬件操作。
                            using (var helper = Process.Start(new ProcessStartInfo(start.FileName) {
                                WorkingDirectory = operation, UseShellExecute = false, CreateNoWindow = true
                            }))
                            {
                                if (!helper.WaitForExit(10000)) { helper.Kill(); throw new Exception("执行器启动超时"); }
                                if (helper.ExitCode != 2) throw new Exception("执行器参数检查异常");
                            }
                            checks++;
                        }
                        if (mode == "cancel") throw new Win32Exception(1223);
                        if (mode == "missing") return 0;
                        string result = Path.Combine(operation, "result.json");
                        if (mode == "malformed") File.WriteAllText(result, "{");
                        else LogoInstallation.WriteJson(result, new {
                            Success = mode != "failure", Message = "模拟执行结果"
                        });
                        return mode == "exit" ? 1 : 0;
                    });
                    if (message != "模拟执行结果") throw new Exception("执行结果未读取");
                    checks++;
                }
                catch (Exception error)
                {
                    if (mode == "success") throw;
                    if (!(error is IOException || error is ArgumentException || error is OperationCanceledException)) throw;
                    failed = true;
                }
                if (failed != (mode != "success")) throw new Exception("执行结果判定错误 " + mode);
                if (Directory.Exists(operation)) throw new Exception("本次操作文件未清理 " + mode);
                checks++;
            }
            // 在释放依赖后模拟输入文件缺失，检查部分失败的清理路径。
            var before = Directory.GetDirectories(Path.GetTempPath(), "LiteLX-Logo-*");
            try { OriginalModules.ApplyLogo(input + ".missing", delegate { throw new Exception("不应启动执行器"); }); }
            catch (FileNotFoundException) { checks++; }
            if (Directory.GetDirectories(Path.GetTempPath(), "LiteLX-Logo-*").Length != before.Length)
                throw new Exception("输入失败后临时目录残留");
            checks++;
            Console.WriteLine("PASS " + checks + " embedded logo assertions. Simulated executor only.");
            return 0;
        }
        finally
        {
            File.Delete(input);
        }
    }
}
