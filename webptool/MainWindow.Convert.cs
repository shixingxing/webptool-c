using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace webptool
{
    /// <summary>参数读取、输出路径、生成、查看与外部进程调用。</summary>
    public partial class MainWindow : Window
    {
        #region 参数读取
        private void Lossless_Changed(object sender, RoutedEventArgs e)
        {
            if (zip != null && lossless != null)
            {
                zip.IsEnabled = !IsLocked && lossless.IsChecked != true;
            }
        }

        /// <summary>
        /// 读取并校验整数输入，越界时提示范围。
        /// </summary>
        private bool TryReadInt(string text, string name, int min, int max, out int value)
        {
            if (!int.TryParse((text ?? string.Empty).Trim(), out value) || value < min || value > max)
            {
                MessageBox.Show(name + "请填写 " + min + "~" + max + " 之间的整数。", "输入有误", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        /// <summary>
        /// 读取并校验动图参数；帧率换算成每帧毫秒。
        /// </summary>
        private bool TryReadAnimationParams(out int frameDuration, out int loopTimes, out int quality, out bool isLossless)
        {
            frameDuration = 0;
            loopTimes = 0;
            quality = 0;
            isLossless = lossless.IsChecked == true;
            if (!TryReadInt(frame.Text, "帧率", 1, 240, out int fps))
            {
                return false;
            }
            if (!TryReadInt(loopCount.Text, "循环次数", 0, 10000, out loopTimes))
            {
                return false;
            }
            if (!isLossless && !TryReadInt(zip.Text, "压缩质量", 0, 100, out quality))
            {
                return false;
            }
            if (isLossless)
            {
                quality = 100;
            }
            frameDuration = WebpArgs.FrameDurationFromFps(fps);
            return true;
        }

        /// <summary>
        /// 读取压缩质量；无损时固定 100。
        /// </summary>
        private bool TryReadQuality(out int quality, out bool isLossless)
        {
            quality = 0;
            isLossless = lossless.IsChecked == true;
            if (isLossless)
            {
                quality = 100;
                return true;
            }
            return TryReadInt(zip.Text, "压缩质量", 0, 100, out quality);
        }


        #endregion

        #region 输出路径
        /// <summary>
        /// 选择输出目录。
        /// </summary>
        private void Browse_Out_Click(object sender, RoutedEventArgs e)
        {
            OpenFolderDialog openFolderDialog = new OpenFolderDialog();
            openFolderDialog.Title = "选择输出目录";
            string text = (outDir.Text ?? string.Empty).Trim();
            if (text.Length > 0 && Directory.Exists(text))
            {
                openFolderDialog.InitialDirectory = text;
            }
            else
            {
                openFolderDialog.InitialDirectory = DialogStartDirectory();
            }
            if (openFolderDialog.ShowDialog() == true)
            {
                outDir.Text = openFolderDialog.FolderName;
            }
        }

        /// <summary>
        /// 解析输出目录，只校验路径不创建目录（避免用户取消后留下空文件夹）。
        /// </summary>
        private string ResolveOutputDir(string fallbackFile)
        {
            string text = (outDir.Text ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                text = (string.IsNullOrEmpty(fallbackFile) ? null : Path.GetDirectoryName(fallbackFile));
                if (string.IsNullOrEmpty(text))
                {
                    // 没有第一张图可推断、用户也没填时不要用 CurrentDirectory：
                    // 它会随进程启动方式变化，结果不可预期，直接要求用户显式指定。
                    MessageBox.Show("请先在「输出到」里填写一个目录。", "输出目录不可用",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return null;
                }
            }
            if (text.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                MessageBox.Show("输出目录路径里含有非法字符：\n" + text, "输出目录不可用", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            return text;
        }

        /// <summary>
        /// 真正开始转换前才创建输出目录。
        /// </summary>
        private static bool EnsureOutputDir(string dir)
        {
            try
            {
                Directory.CreateDirectory(dir);
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                MessageBox.Show("输出目录不可用：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>
        /// 转换前的公共步骤：解析输出目录、拼文件名、确认覆盖。
        /// 返回 false 表示用户放弃或校验没通过——序列和 GIF 两个入口共用这一套顺序。
        /// </summary>
        private bool TryPrepareTarget(string fallbackFile, string defaultName, IEnumerable<string> inputs,
            out string dir, out string outPath)
        {
            dir = ResolveOutputDir(fallbackFile);
            if (dir == null)
            {
                outPath = null;
                return false;
            }

            outPath = ResolveOutputPath(dir, defaultName);
            if (outPath == null)
            {
                return false;
            }

            return ConfirmOverwrite(outPath, inputs);
        }

        /// <summary>
        /// 组装命令行。参数非法时弹窗并返回 false：
        /// 调用链是 async void，异常跑到外面会直接崩掉进程。
        /// </summary>
        private static bool TryBuildArgs(Func<string> build, out string arguments)
        {
            try
            {
                arguments = build();
                return true;
            }
            catch (ArgumentException ex)
            {
                arguments = null;
                MessageBox.Show("命令行组装失败：" + ex.Message, "内部错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>
        /// 拼出输出文件路径：留空自动命名，补 .webp 后缀，并做文件名合法性校验。
        /// </summary>
        private string ResolveOutputPath(string dir, string defaultName)
        {
            string text = (outName.Text ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                text = defaultName;
            }
            if (!text.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            {
                text += ".webp";
            }
            string error = OutputName.Validate(text);
            if (error != null)
            {
                MessageBox.Show(error + "\n\n当前值：" + text, "文件名不合法", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
            string fullPath = Path.Combine(dir, text);

            // Windows 传统路径上限 260：留点余量提前拦住，否则只能看到工具抛的晦涩错误
            if (fullPath.Length > 240)
            {
                MessageBox.Show("完整路径太长（" + fullPath.Length + " 个字符，建议不超过 240）：\n" + fullPath +
                                "\n\n请换一个更短的输出目录或文件名。", "路径过长",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            return fullPath;
        }


        #endregion

        #region 生成
        /// <summary>
        /// 预检所有帧尺寸是否一致；判断逻辑在 FrameSizeCheck（可单测），这里只接 IO 并放后台。
        /// </summary>
        private static async Task<string> FindSizeMismatchAsync(IReadOnlyList<string> frames)
        {
            if (frames == null || frames.Count < 2)
            {
                return null;
            }
            return await Task.Run(() => FrameSizeCheck.FindMismatch(frames, ProbePixelSize));
        }

        /// <summary>
        /// 只读图片头拿像素尺寸；WPF 解不了的格式（如 webp）返回 null。
        /// </summary>
        private static (int Width, int Height)? ProbePixelSize(string path)
        {
            try
            {
                using FileStream bitmapStream = File.OpenRead(path);
                BitmapFrame bitmapFrame = BitmapFrame.Create(bitmapStream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                return (bitmapFrame.PixelWidth, bitmapFrame.PixelHeight);
            }
            catch
            {
                // 坏图或 WPF 解不了的格式（如 webp）：返回 null，由 FrameSizeCheck 跳过该帧
                return null;
            }
        }

        /// <summary>
        /// 图片序列 → 动图 WebP。一次取快照，预检与命令行都用它，避免中途改列表导致校验与生成不一致。
        /// </summary>
        private async void Save_File_Click(object sender, RoutedEventArgs e)
        {
            if (!TryBeginOperation())
            {
                return;
            }

            // 与添加/清空共用同一把门：若有添加流程还没落定，先等它完成再取快照；
            // 门一直持有到本次操作结束（Release 在 finally，必然执行），
            // 这样快照、预检、生成期间列表不会再被改动，追加的文件也不会丢。
            await addPathsGate.WaitAsync();
            try
            {
                if (items.Count == 0)
                {
                    MessageBox.Show("请先添加要合成的图片（选择文件，或直接把图片/文件夹拖进窗口）。", "提示",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                if (!TryReadAnimationParams(out int frameDuration, out int loopTimes, out int quality, out bool isLossless))
                {
                    return;
                }

                // 取一份快照：预检、覆盖判断、命令行都用它，
                // 这样预检期间用户改列表也不会出现"校验 A 组、生成 B 组"
                List<string> frames = items.Select(i => i.FilePath).ToList();

                if (!TryPrepareTarget(frames[0], "output.webp", frames, out string dir, out string outPath))
                {
                    return;
                }

                // 预检要挨个读文件头，给个状态提示，免得像卡住
                SetStatus("正在检查 " + frames.Count + " 帧的尺寸…");
                string mismatch = await FindSizeMismatchAsync(frames);
                if (isClosing)
                {
                    return; // 预检期间用户关窗了，别再往已关闭的窗口上弹框
                }
                if (mismatch != null)
                {
                    SetStatus("帧尺寸不一致，已中止");
                    MessageBox.Show(mismatch, "帧尺寸不一致", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (!EnsureOutputDir(dir))
                {
                    return;
                }

                if (!TryBuildArgs(
                        () => WebpArgs.BuildAnimation(frames, frameDuration, loopTimes, quality, isLossless, outPath),
                        out string arguments))
                {
                    return;
                }

                await RunConvertAsync("img2webp.exe", arguments, "生成 WebP", outPath);
            }
            finally
            {
                addPathsGate.Release();
                EndOperation();
            }
        }

        /// <summary>GIF → WebP，默认沿用源文件名。</summary>
        private async void Gif2Webp_Click(object sender, RoutedEventArgs e)
        {
            if (!TryBeginOperation())
            {
                return;
            }

            try
            {
                OpenFileDialog ofd = new OpenFileDialog
                {
                    InitialDirectory = DialogStartDirectory(),
                    Title = "请选择要转换的 GIF",
                    Multiselect = false,
                    Filter = "动图文件(gif)|*.gif",
                    RestoreDirectory = true
                };

                if (ofd.ShowDialog() != true)
                {
                    return; // 取消
                }

                if (!TryReadQuality(out int quality, out bool isLossless))
                {
                    return;
                }

                string input = ofd.FileNames[0];
                RememberDirectory(ofd.FileNames);

                // 默认沿用 gif 的文件名（GetFileNameWithoutExtension：文件名里有多个点也不丢信息）
                if (!TryPrepareTarget(input, Path.GetFileNameWithoutExtension(input) + ".webp", new[] { input },
                        out string dir, out string outPath))
                {
                    return;
                }

                if (!EnsureOutputDir(dir))
                {
                    return;
                }

                if (!TryBuildArgs(() => WebpArgs.BuildGif(input, quality, isLossless, outPath), out string arguments))
                {
                    return;
                }

                await RunConvertAsync("gif2webp.exe", arguments, "转换 GIF", outPath);
            }
            finally
            {
                EndOperation();
            }
        }

        /// <summary>
        /// 统一的转换执行：忙碌状态、已用时提示、完成/取消/失败三种收尾。
        /// </summary>
        private async Task RunConvertAsync(string exeName, string arguments, string action, string outPath)
        {
            cancelRequested = false;
            SetBusy(true);
            SetStatus(action + "中，请稍候…");
            Stopwatch watch = Stopwatch.StartNew();
            DispatcherTimer ticker = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(500.0)
            };
            ticker.Tick += (s, e) =>
            {
                SetStatus(action + "中… 已用 " + (int)watch.Elapsed.TotalSeconds + " 秒");
            };
            ticker.Start();
            bool success = false;
            try
            {
                success = await RunToolAsync(exeName, arguments, action);
            }
            finally
            {
                ticker.Stop();
                SetBusy(false);
            }
            if (!isClosing)
            {
                if (success)
                {
                    SetStatus(action + "完成：" + Path.GetFileName(outPath));
                    NotifyDone(outPath);
                }
                else if (cancelRequested)
                {
                    SetStatus(action + "已取消（输出文件如果已生成，可能不完整）");
                }
                else
                {
                    SetStatus(action + "失败");
                }
            }
        }

        /// <summary>
        /// 取消正在运行的转换：杀掉工具进程，等待流程自然收尾。
        /// </summary>
        private void Cancel_Convert_Click(object sender, RoutedEventArgs e)
        {
            if (!isBusy || cancelRequested)
            {
                return;
            }
            cancelRequested = true;
            cancel_convert.IsEnabled = false;
            SetStatus("正在取消…");
            try
            {
                if (activeProcess != null && !activeProcess.HasExited)
                {
                    activeProcess.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // 进程可能刚好自行退出；取消流程继续走到 RunToolAsync 的正常收尾
            }
        }


        #endregion

        #region 查看
        /// <summary>
        /// 用 vwebp 预览 webp。
        /// </summary>
        private void check_file_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.InitialDirectory = DialogStartDirectory();
            openFileDialog.Title = "选择要预览的 webp";
            openFileDialog.Multiselect = false;
            openFileDialog.Filter = "图片文件(webp)|*.webp";
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() == true)
            {
                RememberDirectory(openFileDialog.FileNames);
                LaunchTool("vwebp.exe", "\"" + openFileDialog.FileNames[0] + "\"");
            }
        }


        #endregion

        #region 外部进程
        /// <summary>
        /// 定位工具：程序目录优先，其次程序目录下的 tools 子目录；不依赖进程工作目录。
        /// </summary>
        internal static string ToolPath(string exeName)
        {
            string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            string[] array = new string[2]
            {
                Path.Combine(baseDirectory, exeName),
                Path.Combine(baseDirectory, "tools", exeName)
            };
            string[] array2 = array;
            foreach (string text in array2)
            {
                if (File.Exists(text))
                {
                    return text;
                }
            }
            MessageBox.Show("找不到 " + exeName + "。\n请确认它和本程序放在同一目录下（或同一目录的 tools 子目录里）：\n" + baseDirectory, "缺少工具", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }

        /// <summary>
        /// 超时收尾：杀掉工具进程、等它真正退出、把残留输出读完，再提示用户。
        /// 抽出来是为了让 RunToolAsync 的主流程保持线性、一眼能读完。
        /// </summary>
        private async Task ReportTimeoutAsync(Process process,
            Task<string> stdoutTask, Task<string> stderrTask, string action)
        {
            try
            {
                process.Kill(entireProcessTree: true); // 连同子进程一起结束
            }
            catch
            {
                // 超时杀进程时它可能刚好自己退出了，属正常竞态
            }

            // 等它真正退出、等读流收尾，都加 5 秒上限：收尾本身不能把流程重新卡住
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // 5 秒内没退出属极罕见，不再无界等待；进程对象随后由 RunToolAsync 释放
            }

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // 进程是被杀掉的，读到一半失败/超时都很正常，输出不再使用
            }

            if (!isClosing && !cancelRequested)
            {
                MessageBox.Show(
                    action + "超时（超过 " + ToolTimeoutMilliseconds / 60000 +
                    " 分钟没有结束），已强制终止工具进程。\n\n" +
                    "图片数量太多或单帧过大时，可以分几次生成。",
                    "超时", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// 执行工具并等待结束。异步等进程退出、带 10 分钟超时，并回显工具的错误输出。
        /// 用 WaitForExitAsync(token) 而不是 Task.Run(WaitForExit) + WhenAny(Delay)：
        /// 后者在进程退出与超时几乎同时发生时会误判超时，且超时后还有一个可能仍阻塞在
        /// WaitForExit() 上的任务，进程释放时会把 ObjectDisposedException 变成未观察异常。
        /// </summary>
        private async Task<bool> RunToolAsync(string exeName, string arguments, string action)
        {
            string exe = ToolPath(exeName);
            if (exe == null)
            {
                return false;
            }
            try
            {
                ProcessStartInfo startInfo = new ProcessStartInfo(exe, arguments)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                Process process = new Process();
                try
                {
                    process.StartInfo = startInfo;
                    process.Start();
                    activeProcess = process;
                    Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
                    Task<string> stderrTask = process.StandardError.ReadToEndAsync();
                    using (CancellationTokenSource timeout = new CancellationTokenSource(ToolTimeoutMilliseconds))
                    {
                        try
                        {
                            await process.WaitForExitAsync(timeout.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            await ReportTimeoutAsync(process, stdoutTask, stderrTask, action);
                            return false;
                        }
                    }
                    string error = (await stderrTask).Trim();
                    string output = (await stdoutTask).Trim();
                    if (process.ExitCode == 0)
                    {
                        return true;
                    }
                    if (error.Length == 0)
                    {
                        error = output;
                    }
                    if (error.Length == 0)
                    {
                        error = "（工具没有输出信息）";
                    }
                    if (!isClosing && !cancelRequested)
                    {
                        MessageBox.Show(action + "失败，退出码 " + process.ExitCode + "。\n\n" + error, "失败", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    return false;
                }
                finally
                {
                    if (process != null)
                    {
                        process.Dispose();
                    }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法启动 " + exeName + "：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            finally
            {
                activeProcess = null;
            }
        }

        /// <summary>
        /// 启动窗口类工具（vwebp），不等待其退出。
        /// </summary>
        internal static void LaunchTool(string exeName, string arguments)
        {
            string text = ToolPath(exeName);
            if (text == null)
            {
                // ToolPath 已经弹过「缺少工具」，这里不能再弹一次
                return;
            }
            try
            {
                ProcessStartInfo processStartInfo = new ProcessStartInfo(text, arguments);
                processStartInfo.CreateNoWindow = true;
                processStartInfo.UseShellExecute = false;
                // 只负责拉起，不等它退出；释放 Process 句柄不影响已启动的进程
                using (Process.Start(processStartInfo))
                {
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法启动 " + exeName + "：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        #endregion

    }
}
