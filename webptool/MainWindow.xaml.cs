using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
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
        private bool scrollViewerHooked;
        private bool isInternalDrag;
        private double autoScrollDelta;
        private Point lastDragPoint;

        // ===== 布局 / 缩略图 / 进程 / 对话框 =====
        private GridViewColumn dirColumn;
        private CancellationTokenSource thumbnailCts;
        private Process activeProcess;
        private string lastDialogDirectory;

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
                items.Clear();
                manualOrder = false;
                thumbnailCts?.Cancel();
                await AddPaths(files);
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
        /// 把一批路径加入列表：文件直接收，文件夹取顶层图片；重复路径（忽略大小写）跳过。返回新增数量。
        /// </summary>
        private async Task<int> AddPaths(IEnumerable<string> paths)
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
            List<ImageItem> list = ((accepted.Count <= 0) ? new List<ImageItem>() : (await Task.Run(() => accepted.Select((string p) => new ImageItem(p)).ToList())));
            List<ImageItem> incoming = list;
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
                List<ImageItem> merged = items.Concat(incoming).ToList();
                if (manualOrder)
                {
                    items.ReplaceAll(merged);
                    Renumber();
                }
                else
                {
                    ApplyOrder(merged);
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
        /// 按 ImageItemComparer 排序并整体替换列表内容，列表顺序即生成时的帧顺序。
        /// </summary>
        private void ApplyOrder(List<ImageItem> ordered)
        {
            ordered.Sort(ImageItemComparer.Instance);
            items.ReplaceAll(ordered);
            Renumber();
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

        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            if (!isBusy)
            {
                thumbnailCts?.Cancel();
                items.Clear();
                manualOrder = false;
                SetStatus("列表已清空");
            }
        }

        private void Remove_Selected_Click(object sender, RoutedEventArgs e)
        {
            if (!isBusy)
            {
                RemoveSelected();
            }
        }

        private void file_list_KeyDown(object sender, KeyEventArgs e)
        {
            if ((int)e.Key == 32 && !isBusy)
            {
                RemoveSelected();
                e.Handled = true;
            }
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
            if (!isBusy && items.Count >= 2)
            {
                int selectedIndex = file_list.SelectedIndex;
                if (selectedIndex < 0)
                {
                    SetStatus("请先选中一张图片，再上移 / 下移");
                }
                else if ((direction >= 0 || selectedIndex != 0) && (direction <= 0 || selectedIndex != items.Count - 1))
                {
                    int target = selectedIndex + direction; // 上移/下移就是把当前项换到相邻位置
                    items.Move(selectedIndex, target);
                    Renumber();
                    manualOrder = true;
                    file_list.SelectedIndex = target;
                    file_list.ScrollIntoView(items[target]);
                    SetStatus("已手动调整顺序；之后追加的图片会排到末尾");
                }
            }
        }

        /// <summary>
        /// 恢复按文件名自动排序。
        /// </summary>
        private void ReSort_Click(object sender, RoutedEventArgs e)
        {
            if (!isBusy && items.Count != 0)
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
                thumbnailCts?.Cancel();
                thumbnailCts?.Dispose();
                thumbnailCts = new CancellationTokenSource();
                _ = LoadThumbnailsAsync(list, thumbnailCts.Token);
            }
        }

        /// <summary>
        /// 分批解码缩略图，每批之间让出 UI 线程；被取消时直接放弃本轮。
        /// </summary>
        private async Task LoadThumbnailsAsync(List<ImageItem> targets, CancellationToken token)
        {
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
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }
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
            }
            catch
            {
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
                return null;
            }
        }

        #endregion
    }
}
