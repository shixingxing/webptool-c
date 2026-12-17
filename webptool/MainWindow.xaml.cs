using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace webptool
{
    /// <summary>主窗口：UI 事件、列表数据、命令行编排与进程调用。</summary>
    public partial class MainWindow : Window
    {
        // ===== 常量与只读字段 =====
#pragma warning disable CA1802
        // 这三个值不能用 const：const 会被编译器内联进所有使用处，
        // 于是"改常量"对已编译代码完全无效（从 DLL 反编译恢复时就踩过这个坑）。
        // CA1802 会建议把它们改回 const —— 在这里是有害建议，故显式抑制。
        private static readonly string InternalDragFormat = "webptool/ImageItemPath";
        private static readonly int ThumbnailBatchSize = 24;
        private static readonly int ToolTimeoutMilliseconds = 10 * 60 * 1000;
#pragma warning restore CA1802

        private static readonly HashSet<string> SupportedExtensions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };

        private readonly RangeObservableCollection<ImageItem> items = new RangeObservableCollection<ImageItem>();

        // ===== 运行状态 =====
        private bool isBusy;
        private bool isClosing;
        private bool isStarting;
        private bool cancelRequested;
        private bool manualOrder;

        // ===== 拖拽排序 =====
        private Point dragStartPoint;
        private ImageItem dragCandidate;
        private AdornerLayer adornerLayer;
        private InsertionAdorner insertionAdorner;
        private DispatcherTimer autoScrollTimer;
        private ScrollViewer listScrollViewer;
        private ItemsPresenter itemsPresenter;
        private bool scrollViewerHooked;
        private bool isInternalDrag;
        private double autoScrollDelta;
        private Point lastDragPoint;

        // ===== 布局 / 缩略图 / 进程 / 对话框 =====
        private GridViewColumn dirColumn;
        private CancellationTokenSource thumbnailCts;
        private Process activeProcess;
        private string lastDialogDirectory;
        // 已打开的大图预览窗，按文件路径索引：同一张图重复点击（如双击）只激活已有窗口，不再开第二个
        private readonly Dictionary<string, PreviewWindow> openPreviews =
            new Dictionary<string, PreviewWindow>(StringComparer.OrdinalIgnoreCase);
        private string lastWebpPreviewPath;
        private long lastWebpPreviewTick;

        public MainWindow()
        {
            InitializeComponent();
            file_list.ItemsSource = items;
            SetBusy(false);
        }

        #region 列表数据与排序
        private async void Select_File_Click(object sender, RoutedEventArgs e)
        {
            string[] files = PickImages("选择要合成的图片序列");
            if (files != null)
            {
                // 清空与添加放在同一把门里：否则上一次拖入的 await 续体
                // 可能在这次 Clear 之后把旧文件填回来。
                await AddPaths(files, clearFirst: true);
            }
        }

        private async void Add_File_Click(object sender, RoutedEventArgs e)
        {
            string[] files = PickImages("选择要追加的图片");
            if (files != null)
            {
                await AddPaths(files);
            }
        }

        /// <summary>
        /// 弹出多选图片对话框，并记住本次浏览的目录。
        /// </summary>
        private string[] PickImages(string title)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog();
            openFileDialog.InitialDirectory = DialogStartDirectory();
            openFileDialog.Title = title;
            openFileDialog.Multiselect = true;
            openFileDialog.Filter = "图片文件(png,jpg,bmp,webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|所有文件|*.*";
            openFileDialog.RestoreDirectory = true;
            if (openFileDialog.ShowDialog() != true)
            {
                return null;
            }
            RememberDirectory(openFileDialog.FileNames);
            return openFileDialog.FileNames;
        }

        /// <summary>
        /// 对话框起始目录：上次用过的 → 图片库 → 程序目录（不用 CurrentDirectory）。
        /// </summary>
        private string DialogStartDirectory()
        {
            if (!string.IsNullOrEmpty(lastDialogDirectory) && Directory.Exists(lastDialogDirectory))
            {
                return lastDialogDirectory;
            }
            string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            return Directory.Exists(folderPath) ? folderPath : AppDomain.CurrentDomain.BaseDirectory;
        }

        /// <summary>
        /// 记住本次选择所在的目录。
        /// </summary>
        private void RememberDirectory(string[] files)
        {
            if (files != null && files.Length != 0)
            {
                string directoryName = Path.GetDirectoryName(files[0]);
                if (!string.IsNullOrEmpty(directoryName) && Directory.Exists(directoryName))
                {
                    lastDialogDirectory = directoryName;
                }
            }
        }

        /// <summary>
        /// 添加图片的串行门：Select_File 会先 Clear 再 AddPaths，若两次 AddPaths 并发，
        /// 各自的 await 续体可能交错，导致同一文件被加入两次或清空后又被旧任务填回。
        /// 用 SemaphoreSlim 把整段流程串行化（不用 lock，因为有 await）。
        /// </summary>
        private readonly SemaphoreSlim addPathsGate = new SemaphoreSlim(1, 1);

        /// <summary>
        /// 把一批路径加入列表：文件直接收，文件夹取顶层图片；重复路径（忽略大小写）跳过。返回新增数量。
        /// </summary>
        private async Task<int> AddPaths(IEnumerable<string> paths, bool clearFirst = false)
        {
            await addPathsGate.WaitAsync();
            try
            {
                if (clearFirst)
                {
                    thumbnailCts?.Cancel();
                    items.Clear();
                    manualOrder = false;
                    SetStatus("就绪");
                }
                return await AddPathsCore(paths);
            }
            finally
            {
                addPathsGate.Release();
            }
        }

        private async Task<int> AddPathsCore(IEnumerable<string> paths)
        {
            List<string> candidates = await Task.Run(() => ExpandPaths(paths));
            if (isBusy)
            {
                SetStatus("正在转换，暂不能添加图片");
                return 0;
            }
            HashSet<string> known = new HashSet<string>(items.Select((ImageItem i) => i.FilePath), StringComparer.OrdinalIgnoreCase);
            List<string> accepted = new List<string>();
            int unsupported = 0;
            int duplicated = 0;
            foreach (string path in candidates)
            {
                if (!SupportedExtensions.Contains(Path.GetExtension(path)))
                {
                    unsupported++;
                }
                else if (!known.Add(path))
                {
                    duplicated++;
                }
                else
                {
                    accepted.Add(path);
                }
            }
            // 读文件大小也是 IO，和目录枚举一起放后台
            List<ImageItem> incoming = new List<ImageItem>();
            if (accepted.Count > 0)
            {
                incoming = await Task.Run(() => accepted.Select(p => new ImageItem(p)).ToList());
            }

            if (isClosing)
            {
                return 0;
            }
            if (isBusy)
            {
                SetStatus("正在转换，暂不能添加图片");
                return 0;
            }
            if (incoming.Count > 0)
            {
                // 上面两次 await 期间用户可能又拖入同一批文件；
                // 按此刻最新的 items 再过滤一次，否则会混进重复帧。
                List<ImageItem> fresh = PathFilter.SelectNew(
                    incoming, items.Select((ImageItem i) => i.FilePath), (ImageItem i) => i.FilePath,
                    out int addedDuplicates);
                duplicated += addedDuplicates;
                incoming = fresh;
            }

            if (incoming.Count > 0)
            {
                if (manualOrder)
                {
                    // 手动排过序：新图只排到末尾；逐个 Add 不发 Reset，已有行与滚动位置不动
                    foreach (ImageItem item in incoming)
                    {
                        items.Add(item);
                    }
                    Renumber();
                }
                else
                {
                    ApplyOrder(items.Concat(incoming).ToList());
                }
                RequestThumbnails();
            }
            SetStatus(BuildAddStatus(incoming.Count, duplicated, unsupported));
            return incoming.Count;
        }

        /// <summary>
        /// 展开路径：目录取其顶层文件。纯函数，可放到后台线程。
        /// </summary>
        private static List<string> ExpandPaths(IEnumerable<string> paths)
        {
            List<string> list = new List<string>();
            foreach (string path in paths)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        list.AddRange(Directory.GetFiles(path, "*", SearchOption.TopDirectoryOnly));
                    }
                    else if (File.Exists(path))
                    {
                        list.Add(path);
                    }
                }
                catch
                {
                    // 单个路径无权访问/已失效就跳过它，其余照常加入；
                    // 全部失败时 BuildAddStatus 会给出"没有新增"的明确提示。
                }
            }
            return list;
        }

        /// <summary>
        /// 把「新增了几张 / 为什么没新增」说清楚。
        /// </summary>
        private string BuildAddStatus(int added, int duplicated, int unsupported)
        {
            if (added > 0)
            {
                return "共 " + items.Count + " 张图片，本次新增 " + added + " 张";
            }
            if (duplicated == 0 && unsupported == 0)
            {
                return "没有新增：拖入的文件夹里可能没有图片文件";
            }
            if (duplicated == 0)
            {
                return "没有新增：这些文件不是支持的图片格式（png / jpg / bmp / webp）";
            }
            if (unsupported == 0)
            {
                return "没有新增：这些图片已经在列表里了";
            }
            return "没有新增：部分图片已在列表里，部分不是支持的图片格式";
        }

        /// <summary>
        /// 按 ImageItemComparer 排序并刷新列表，列表顺序即生成时的帧顺序。
        /// 如果排序后原有项的顺序没变（新增的图恰好都排在末尾，如继续追加编号更大的帧），
        /// 就只把新增项逐个 Add，不发 Reset——已有行不重建、滚动位置与选中都保留。
        /// </summary>
        private void ApplyOrder(List<ImageItem> ordered)
        {
            ordered.Sort(ImageItemComparer.Instance);
            if (ordered.Count > items.Count && HasSamePrefix(items, ordered))
            {
                for (int i = items.Count; i < ordered.Count; i++)
                {
                    items.Add(ordered[i]);
                }
                Renumber();
                return;
            }
            items.ReplaceAll(ordered);
            Renumber();
        }

        /// <summary>
        /// ordered 的前 items.Count 项是否和当前列表逐个是同一对象（排序只把新项排到了末尾）。
        /// </summary>
        private bool HasSamePrefix(IList<ImageItem> current, IList<ImageItem> ordered)
        {
            for (int i = 0; i < current.Count; i++)
            {
                if (!ReferenceEquals(current[i], ordered[i]))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 按当前列表顺序重排 1..N 的帧序号。
        /// </summary>
        private void Renumber()
        {
            for (int i = 0; i < items.Count; i++)
            {
                items[i].Index = i + 1;
            }
        }

        private async void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (IsLocked)
            {
                return;
            }
            await addPathsGate.WaitAsync();
            try
            {
                if (!isBusy)
                {
                    thumbnailCts?.Cancel();
                    items.Clear();
                    manualOrder = false;
                    SetStatus("列表已清空");
                }
            }
            finally
            {
                addPathsGate.Release();
            }
        }

        private void Remove_Selected_Click(object sender, RoutedEventArgs e)
        {
            if (!IsLocked)
            {
                RemoveSelected();
            }
        }

        private void file_list_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Delete && !IsLocked)
            {
                RemoveSelected();
                e.Handled = true;
            }
        }

        /// <summary>
        /// 单击缩略图查看大图。挂在 MouseLeftButtonUp 上：内部拖拽会吃掉鼠标捕获，
        /// 只有真正的"按下并原地松开"才会走到这里，不会和拖拽排序冲突。
        /// </summary>
        private void thumb_Click(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is ImageItem imageItem)
            {
                OpenPreview(imageItem);
                e.Handled = true;
            }
        }

        /// <summary>
        /// 右键菜单「查看大图」。
        /// </summary>
        private void Preview_Item_Click(object sender, RoutedEventArgs e)
        {
            if (file_list.SelectedItem is ImageItem imageItem)
            {
                OpenPreview(imageItem);
            }
        }

        private void OpenPreview(ImageItem item)
        {
            // 同一张图已有预览窗（双击的第二次抬起、或反复点同一张）就激活它，不重复开窗
            if (openPreviews.TryGetValue(item.FilePath, out PreviewWindow existing))
            {
                if (existing.WindowState == WindowState.Minimized)
                {
                    existing.WindowState = WindowState.Normal; // Activate 不会还原最小化窗口
                }
                existing.Activate();
                return;
            }

            // WPF 解不了 webp：直接交给 vwebp，不先创建空预览窗口再关掉（避免闪一下）。
            // 双击会触发两次 MouseLeftButtonUp，而 webp 没有窗口可复用，
            // 所以在系统双击间隔内对同一路径只拉一次 vwebp，避免连开两个进程。
            if (string.Equals(Path.GetExtension(item.FilePath), ".webp", StringComparison.OrdinalIgnoreCase))
            {
                long now = Environment.TickCount64;
                bool duplicatedClick = string.Equals(lastWebpPreviewPath, item.FilePath, StringComparison.OrdinalIgnoreCase)
                    && now - lastWebpPreviewTick <= SystemDoubleClickMilliseconds();
                if (!duplicatedClick)
                {
                    lastWebpPreviewPath = item.FilePath;
                    lastWebpPreviewTick = now;
                    LaunchTool("vwebp.exe", "\"" + item.FilePath + "\"");
                }
                return;
            }

            PreviewWindow previewWindow = new PreviewWindow(item.FilePath) { Owner = this };
            previewWindow.Closed += (sender, e) => openPreviews.Remove(item.FilePath);
            openPreviews[item.FilePath] = previewWindow;
            previewWindow.Show();
        }

        [DllImport("user32.dll")]
        private static extern uint GetDoubleClickTime();

        /// <summary>
        /// 系统设置的双击间隔（毫秒），跟随控制面板的鼠标双击速度；取不到时退回 500ms。
        /// </summary>
        private static int SystemDoubleClickMilliseconds()
        {
            try
            {
                uint value = GetDoubleClickTime();
                if (value > 0 && value <= 5000)
                {
                    return (int)value;
                }
            }
            catch
            {
                // 极罕见（user32 不可用）；兜底返回默认值
            }
            return 500;
        }

        /// <summary>
        /// 移除选中项并重排名次。
        /// </summary>
        private void RemoveSelected()
        {
            List<ImageItem> list = file_list.SelectedItems.Cast<ImageItem>().ToList();
            if (list.Count == 0)
            {
                SetStatus("请先在列表里选中要移除的图片");
                return;
            }
            int count = items.Count;
            foreach (ImageItem item in list)
            {
                items.Remove(item);
            }
            Renumber();
            if (items.Count == 0)
            {
                manualOrder = false;
            }
            SetStatus("已移除 " + (count - items.Count) + " 张，剩余 " + items.Count + " 张");
        }

        private void Move_Up_Click(object sender, RoutedEventArgs e)
        {
            MoveSelected(-1);
        }

        private void Move_Down_Click(object sender, RoutedEventArgs e)
        {
            MoveSelected(1);
        }

        /// <summary>
        /// 上移 / 下移一格，走 ObservableCollection.Move（只发一次通知）。
        /// </summary>
        private void MoveSelected(int direction)
        {
            if (IsLocked || items.Count < 2)
            {
                return;
            }

            int index = file_list.SelectedIndex;
            if (index < 0)
            {
                SetStatus("请先选中一张图片，再上移 / 下移");
                return;
            }
            if (direction < 0 && index == 0)
            {
                return; // 已经在最前
            }
            if (direction > 0 && index == items.Count - 1)
            {
                return; // 已经在最后
            }

            int target = index + direction;
            items.Move(index, target);
            Renumber();

            manualOrder = true;
            file_list.SelectedIndex = target;
            file_list.ScrollIntoView(items[target]);
            SetStatus("已手动调整顺序；之后追加的图片会排到末尾");
        }

        /// <summary>
        /// 恢复按文件名自动排序。
        /// </summary>
        private void ReSort_Click(object sender, RoutedEventArgs e)
        {
            if (!IsLocked && items.Count != 0)
            {
                manualOrder = false;
                ApplyOrder(items.ToList());
                SetStatus("已按文件名重新排序");
            }
        }

        #endregion
        #region 缩略图
        /// <summary>
        /// 为还没有缩略图的图片安排后台解码；会取消上一轮未完成的任务。
        /// </summary>
        private void RequestThumbnails()
        {
            List<ImageItem> list = items.Where((ImageItem i) => i.Thumbnail == null && !i.ThumbnailFailed).ToList();
            if (list.Count != 0)
            {
                // 只 Cancel，把 CTS 交给任务自己：旧任务仍持有旧 token，
                // 这里立刻 Dispose 会让它后续读 IsCancellationRequested 时抛异常。
                // LoadThumbnailsAsync 的 finally 会负责释放它自己的 CTS。
                thumbnailCts?.Cancel();
                CancellationTokenSource cts = new CancellationTokenSource();
                thumbnailCts = cts;
                _ = LoadThumbnailsAsync(list, cts);
            }
        }

        /// <summary>
        /// 分批解码缩略图，每批之间让出 UI 线程；被取消时直接放弃本轮。
        /// CTS 由本方法持有并在结束时释放——发起方不能提前 Dispose。
        /// </summary>
        private async Task LoadThumbnailsAsync(List<ImageItem> targets, CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;
            try
            {
                for (int offset = 0; offset < targets.Count; offset += ThumbnailBatchSize)
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }
                    List<ImageItem> batch = targets.GetRange(offset, Math.Min(ThumbnailBatchSize, targets.Count - offset));
                    List<(ImageItem Item, BitmapSource Image)> loaded = await Task.Run(() =>
                    {
                        List<(ImageItem, BitmapSource)> list = new List<(ImageItem, BitmapSource)>(batch.Count);
                        foreach (ImageItem item in batch)
                        {
                            if (token.IsCancellationRequested)
                            {
                                break;
                            }
                            list.Add((item, LoadThumbnail(item.FilePath)));
                        }
                        return list;
                    }, token);
                    // 即使本轮随后被取消，已经解出来的这批也写回：否则清空/追加引起的取消
                    // 会让前面解好的缩略图白解一遍，下次还得重解。已不在列表里的项写回也无害。
                    // 循环顶部的取消检查会让下一批不再开始。
                    foreach (var pair in loaded)
                    {
                        if (pair.Image == null)
                        {
                            pair.Item.ThumbnailFailed = true;
                        }
                        pair.Item.Thumbnail = pair.Image;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 新一轮添加或关窗取消了本轮解码，正常退出
            }
            catch
            {
                // 缩略图只是装饰，解码失败不能影响主流程；坏图由 LoadThumbnail 返回 null 标记
            }
            finally
            {
                // 本轮任务结束，它持有的 CTS 可以安全释放了。
                // 若 thumbnailCts 仍指向它，清掉引用，避免下一轮 Cancel 到已释放的实例。
                if (ReferenceEquals(thumbnailCts, cts))
                {
                    thumbnailCts = null;
                }
                cts.Dispose();
            }
        }

        /// <summary>
        /// 解码小尺寸缩略图：DecodePixelWidth 让解码器直接缩放，Freeze 后可跨线程使用。
        /// </summary>
        private static BitmapSource LoadThumbnail(string path)
        {
            try
            {
                BitmapImage bitmapImage = new BitmapImage();
                bitmapImage.BeginInit();
                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                bitmapImage.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmapImage.DecodePixelWidth = 96;
                bitmapImage.UriSource = new Uri(path, UriKind.Absolute);
                bitmapImage.EndInit();
                ((Freezable)bitmapImage).Freeze();
                return bitmapImage;
            }
            catch
            {
                // 坏图 / 不支持的格式：返回 null 让调用方标记 ThumbnailFailed，避免每次追加都重试
                return null;
            }
        }

        #endregion
    }
}
