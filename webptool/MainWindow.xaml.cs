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
        private static readonly HashSet<string> SupportedExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".bmp", ".webp" };

        private readonly RangeObservableCollection<ImageItem> items = new RangeObservableCollection<ImageItem>();

        private bool isBusy;

        private bool isClosing;

        private bool isStarting;

        private bool cancelRequested;

        private static readonly string InternalDragFormat = "webptool/ImageItemPath";

        private Point dragStartPoint;

        private ImageItem dragCandidate;

        private AdornerLayer adornerLayer;

        private InsertionAdorner insertionAdorner;

        private GridViewColumn dirColumn;

        private DispatcherTimer autoScrollTimer;

        private ScrollViewer listScrollViewer;

        private bool scrollViewerHooked;

        private bool isInternalDrag;

        private double autoScrollDelta;

        private Point lastDragPoint;

        private CancellationTokenSource thumbnailCts;

        private Process activeProcess;

        private bool manualOrder;

        private string lastDialogDirectory;

        private static readonly int ThumbnailBatchSize = 24;

        private static readonly int ToolTimeoutMilliseconds = 10 * 60 * 1000;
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

        #region 拖拽排序
        /// <summary>
        /// 右键时先选中指针所在行，否则「移除选中」会删掉上一次选的行。
        /// </summary>
        private void file_list_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            object originalSource = e.OriginalSource;
            ListViewItem listViewItem = FindAncestor<ListViewItem>((DependencyObject)((originalSource is DependencyObject) ? originalSource : null));
            if (listViewItem == null)
            {
                return;
            }
            if (!listViewItem.IsSelected)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
                {
                    file_list.SelectedItems.Clear();
                }
                listViewItem.IsSelected = true;
            }
            listViewItem.Focus();
        }

        /// <summary>
        /// 记录拖拽起点与候选行。
        /// </summary>
        private void file_list_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            dragStartPoint = e.GetPosition(null);
            object originalSource = e.OriginalSource;
            ListViewItem listViewItem = FindAncestor<ListViewItem>((DependencyObject)((originalSource is DependencyObject) ? originalSource : null));
            dragCandidate = ((listViewItem == null) ? null : (listViewItem.DataContext as ImageItem));
        }

        /// <summary>
        /// 超过系统拖拽阈值才开始内部拖拽。
        /// </summary>
        private void file_list_MouseMove(object sender, MouseEventArgs e)
        {
            if (isBusy || e.LeftButton != MouseButtonState.Pressed || dragCandidate == null)
            {
                return;
            }
            Point position = e.GetPosition(null);
            if (!(Math.Abs(position.X - dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance) || !(Math.Abs(position.Y - dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance))
            {
                ImageItem imageItem = dragCandidate;
                dragCandidate = null;
                isInternalDrag = true;
                try
                {
                    DragDrop.DoDragDrop(file_list, new DataObject(InternalDragFormat, imageItem.FilePath), DragDropEffects.Move);
                }
                finally
                {
                    isInternalDrag = false;
                }
                HideInsertionLine();
                StopAutoScroll();
            }
        }

        /// <summary>
        /// 内部拖拽显示 Move 效果并更新插入线 / 自动滚动；外部文件拖放交给窗口。
        /// </summary>
        private void file_list_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(InternalDragFormat))
            {
                e.Effects = ((!isBusy) ? DragDropEffects.Move : DragDropEffects.None);
                e.Handled = true;
                if (isBusy)
                {
                    HideInsertionLine();
                    StopAutoScroll();
                }
                else
                {
                    Point position = e.GetPosition(file_list);
                    ShowInsertionLine(InsertIndexFromPoint(position));
                    UpdateAutoScroll(position);
                }
            }
            else
            {
                HideInsertionLine();
                StopAutoScroll();
                e.Handled = false;
            }
        }

        /// <summary>
        /// 离开列表时收起插入线并停止自动滚动。
        /// </summary>
        private void file_list_DragLeave(object sender, DragEventArgs e)
        {
            HideInsertionLine();
            StopAutoScroll();
        }

        /// <summary>
        /// 内部拖拽落下：算出目标下标并 Move；外部文件拖放交回窗口处理。
        /// </summary>
        private void file_list_Drop(object sender, DragEventArgs e)
        {
            HideInsertionLine();
            StopAutoScroll();
            if (!e.Data.GetDataPresent(InternalDragFormat))
            {
                e.Handled = false;
                return;
            }
            if (isBusy)
            {
                e.Handled = true;
                return;
            }
            string path = (string)e.Data.GetData(InternalDragFormat);
            ImageItem imageItem = items.FirstOrDefault((ImageItem i) => string.Equals(i.FilePath, path, StringComparison.OrdinalIgnoreCase));
            if (imageItem != null)
            {
                int from = items.IndexOf(imageItem);
                int to = ListReorder.ComputeTargetIndex(from, InsertIndexFromPoint(e.GetPosition(file_list)), items.Count);
                if (to == from)
                {
                    e.Handled = true;
                    return;
                }
                items.Move(from, to);
                Renumber();
                manualOrder = true;
                file_list.SelectedItem = imageItem;
                file_list.ScrollIntoView(imageItem);
                SetStatus("已拖动调整顺序；之后追加的图片会排到末尾");
                e.Handled = true;
            }
        }

        /// <summary>
        /// 把鼠标位置换算成“应插入到第几项之前”；虚拟化下只命中真实存在的行。
        /// </summary>
        private int InsertIndexFromPoint(Point point)
        {
            IInputElement inputElement = file_list.InputHitTest(point);
            ListViewItem listViewItem = FindAncestor<ListViewItem>((DependencyObject)((inputElement is DependencyObject) ? inputElement : null));
            if (listViewItem == null)
            {
                return items.Count;
            }
            int index = file_list.ItemContainerGenerator.IndexFromContainer(listViewItem);
            if (index < 0)
            {
                return items.Count;
            }
            Point rowTop = listViewItem.TranslatePoint(new Point(0.0, 0.0), file_list);
            // 落在行的上半部分就插到它前面，否则插到后面
            return (point.Y < rowTop.Y + listViewItem.ActualHeight / 2.0) ? index : (index + 1);
        }

        /// <summary>
        /// 向上查找指定类型的祖先元素。
        /// </summary>
        private static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null && !(node is T))
            {
                node = VisualTreeHelper.GetParent(node);
            }
            return (T)(object)((node is T) ? node : null);
        }

        /// <summary>
        /// 在指定插入位置画出蓝色横线。
        /// </summary>
        private void ShowInsertionLine(int index)
        {
            if (adornerLayer == null)
            {
                adornerLayer = AdornerLayer.GetAdornerLayer(file_list);
                if (adornerLayer == null)
                {
                    return;
                }
            }
            double rowBoundaryY = GetRowBoundaryY(index);
            if (double.IsNaN(rowBoundaryY))
            {
                HideInsertionLine();
                return;
            }
            if (insertionAdorner == null)
            {
                insertionAdorner = new InsertionAdorner(file_list);
                adornerLayer.Add(insertionAdorner);
            }
            insertionAdorner.MoveTo(rowBoundaryY);
        }

        /// <summary>
        /// 移除插入线。
        /// </summary>
        private void HideInsertionLine()
        {
            if (insertionAdorner != null)
            {
                adornerLayer?.Remove(insertionAdorner);
                insertionAdorner = null;
            }
        }

        /// <summary>
        /// 第 index 项上边界的 Y 坐标；index 等于总数时取最后一项下边界。
        /// </summary>
        private double GetRowBoundaryY(int index)
        {
            if (items.Count == 0)
            {
                return double.NaN;
            }
            Point val;
            if (index < items.Count && file_list.ItemContainerGenerator.ContainerFromIndex(index) is ListViewItem { IsVisible: not false } listViewItem)
            {
                val = listViewItem.TranslatePoint(new Point(0.0, 0.0), file_list);
                return val.Y;
            }
            if (file_list.ItemContainerGenerator.ContainerFromIndex(items.Count - 1) is ListViewItem { IsVisible: not false } listViewItem2)
            {
                val = listViewItem2.TranslatePoint(new Point(0.0, listViewItem2.ActualHeight), file_list);
                return val.Y;
            }
            return double.NaN;
        }

        /// <summary>
        /// 拖到列表上下边缘时按距离启动自动滚动，离开边缘即停止。
        /// </summary>
        private void UpdateAutoScroll(Point position)
        {
            lastDragPoint = position;
            EnsureListScrollViewer();
            if (listScrollViewer == null)
            {
                StopAutoScroll();
                return;
            }
            double actualHeight = file_list.ActualHeight;
            double delta = 0.0;
            if (position.Y < 28.0)
            {
                delta = (0.0 - (1.0 - position.Y / 28.0)) * 26.0 - 6.0;
            }
            else if (position.Y > actualHeight - 28.0)
            {
                delta = (1.0 - (actualHeight - position.Y) / 28.0) * 26.0 + 6.0;
            }
            autoScrollDelta = delta;
            if (Math.Abs(delta) < 0.01)
            {
                StopAutoScroll();
            }
            else
            {
                StartAutoScroll();
            }
        }

        /// <summary>
        /// 启动自动滚动定时器（幂等）。
        /// </summary>
        private void StartAutoScroll()
        {
            if (autoScrollTimer == null)
            {
                autoScrollTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(60.0)
                };
                autoScrollTimer.Tick += AutoScrollTick;
            }
            if (!autoScrollTimer.IsEnabled)
            {
                autoScrollTimer.Start();
            }
        }

        /// <summary>
        /// 停止自动滚动。
        /// </summary>
        private void StopAutoScroll()
        {
            autoScrollDelta = 0.0;
            if (autoScrollTimer != null && autoScrollTimer.IsEnabled)
            {
                autoScrollTimer.Stop();
            }
        }

        /// <summary>
        /// 自动滚动一步；内容滚动后重算插入线。
        /// </summary>
        private void AutoScrollTick(object sender, EventArgs e)
        {
            if (isBusy || listScrollViewer == null || Math.Abs(autoScrollDelta) < 0.01)
            {
                StopAutoScroll();
                return;
            }
            double val = listScrollViewer.VerticalOffset + autoScrollDelta;
            val = Math.Max(0.0, Math.Min(listScrollViewer.ScrollableHeight, val));
            if (Math.Abs(val - listScrollViewer.VerticalOffset) < 0.01)
            {
                StopAutoScroll();
                return;
            }
            listScrollViewer.ScrollToVerticalOffset(val);
            file_list.UpdateLayout();
            ShowInsertionLine(InsertIndexFromPoint(lastDragPoint));
        }

        /// <summary>
        /// 懒取内部 ScrollViewer，并挂上 ScrollChanged（列宽 + 拖拽插入线）。
        /// </summary>
        private void EnsureListScrollViewer()
        {
            if (listScrollViewer == null)
            {
                listScrollViewer = FindDescendant<ScrollViewer>((DependencyObject)(object)file_list);
            }
            if (listScrollViewer == null || scrollViewerHooked)
            {
                return;
            }
            listScrollViewer.ScrollChanged += (object s, ScrollChangedEventArgs e) =>
            {
                UpdateDirColumnWidth();
                if (isInternalDrag && Math.Abs(autoScrollDelta) < 0.01)
                {
                    ShowInsertionLine(InsertIndexFromPoint(lastDragPoint));
                }
            };
            scrollViewerHooked = true;
        }

        /// <summary>
        /// 向下查找指定类型的后代元素。
        /// </summary>
        private static T FindDescendant<T>(DependencyObject node) where T : DependencyObject
        {
            if (node == null)
            {
                return default;
            }
            int childrenCount = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < childrenCount; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(node, i);
                T val = (T)(object)((child is T) ? child : null);
                if (val != null)
                {
                    return val;
                }
                T val2 = FindDescendant<T>(child);
                if (val2 != null)
                {
                    return val2;
                }
            }
            return default;
        }

        #endregion

        #region 布局与菜单
        /// <summary>
        /// 列表尺寸变化时重算「目录」列宽。
        /// </summary>
        private void file_list_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            EnsureListScrollViewer();
            UpdateDirColumnWidth();
        }

        /// <summary>
        /// 让“目录”列吃掉剩余宽度；用 ViewportWidth 而非 ActualWidth，滚动条出现时也算得准。
        /// </summary>
        private void UpdateDirColumnWidth()
        {
            if (dirColumn == null)
            {
                if (!(file_list.View is GridView gridView) || gridView.Columns.Count == 0)
                {
                    return;
                }
                foreach (GridViewColumn column in gridView.Columns)
                {
                    if (column.Header as string == "目录")
                    {
                        dirColumn = column;
                        break;
                    }
                }
                if (dirColumn == null)
                {
                    dirColumn = gridView.Columns[gridView.Columns.Count - 1];
                }
            }
            // #44 + 预览 68 + 文件 220 + 大小 80，剩下全给目录列
double available = ((listScrollViewer != null && listScrollViewer.ViewportWidth > 0.0) ? listScrollViewer.ViewportWidth : Math.Max(0.0, file_list.ActualWidth - 20.0));
            double targetWidth = Math.Max(120.0, available - (44.0 + 68.0 + 220.0 + 80.0));
            // 同值不再赋值，避免每次滚动都触发列宽变更
            if (double.IsNaN(dirColumn.Width) || !(Math.Abs(dirColumn.Width - targetWidth) < 0.5))
            {
                dirColumn.Width = targetWidth;
            }
        }

        /// <summary>
        /// 转换中禁用编辑类菜单项，避免点了没反应。
        /// </summary>
        private void file_list_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            ContextMenu contextMenu = file_list.ContextMenu;
            if (contextMenu == null)
            {
                return;
            }
            foreach (object item in (IEnumerable)contextMenu.Items)
            {
                if (item is MenuItem menuItem)
                {
                    menuItem.IsEnabled = !isBusy;
                }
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

        #region 窗口级拖放
        private void Window_DragOver(object sender, DragEventArgs e)
        {
            bool accept = !isBusy && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = (accept ? DragDropEffects.Copy : DragDropEffects.None);
            e.Handled = true;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (isBusy)
            {
                SetStatus("正在转换，完成后再拖入文件");
            }
            else if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] paths = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (paths != null && paths.Length != 0)
                {
                    await AddPaths(paths);
                }
            }
        }

        #endregion

        #region 参数读取
        private void Lossless_Changed(object sender, RoutedEventArgs e)
        {
            if (zip != null && lossless != null)
            {
                zip.IsEnabled = !isBusy && lossless.IsChecked != true;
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
                    text = Environment.CurrentDirectory;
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
            return Path.Combine(dir, text);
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
            try
            {
                if (items.Count == 0)
                {
                    MessageBox.Show("请先添加要合成的图片（选择文件，或直接把图片/文件夹拖进窗口）。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    if (!TryReadAnimationParams(out var frameDuration, out var loopTimes, out var quality, out var isLossless))
                    {
                        return;
                    }
                    List<string> frames = items.Select((ImageItem i) => i.FilePath).ToList();
                    string dir = ResolveOutputDir(frames[0]);
                    if (dir == null)
                    {
                        return;
                    }
                    string outPath = ResolveOutputPath(dir, "output.webp");
                    if (outPath == null || !ConfirmOverwrite(outPath, frames))
                    {
                        return;
                    }
                    string mismatch = await FindSizeMismatchAsync(frames);
                    if (isClosing)
                    {
                        return;
                    }
                    if (mismatch != null)
                    {
                        MessageBox.Show(mismatch, "帧尺寸不一致", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                    else if (EnsureOutputDir(dir))
                    {
                        string arguments;
                        try
                        {
                            arguments = WebpArgs.BuildAnimation(frames, frameDuration, loopTimes, quality, isLossless, outPath);
                        }
                        catch (ArgumentException ex)
                        {
                            MessageBox.Show("命令行组装失败：" + ex.Message, "内部错误", MessageBoxButton.OK, MessageBoxImage.Error);
                            return;
                        }
                        await RunConvertAsync("img2webp.exe", arguments, "生成 WebP", outPath);
                    }
                }
            }
            finally
            {
                isStarting = false;
            }
        }

        /// <summary>
        /// GIF → WebP，默认沿用源文件名。
        /// </summary>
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
                if (ofd.ShowDialog() != true || !TryReadQuality(out var quality, out var isLossless))
                {
                    return;
                }
                string input = ofd.FileNames[0];
                RememberDirectory(ofd.FileNames);
                string dir = ResolveOutputDir(input);
                if (dir == null)
                {
                    return;
                }
                string outPath = ResolveOutputPath(dir, Path.GetFileNameWithoutExtension(input) + ".webp");
                if (outPath != null && ConfirmOverwrite(outPath, new string[1] { input }) && EnsureOutputDir(dir))
                {
                    string arguments;
                    try
                    {
                        arguments = WebpArgs.BuildGif(input, quality, isLossless, outPath);
                    }
                    catch (ArgumentException ex)
                    {
                        MessageBox.Show("命令行组装失败：" + ex.Message, "内部错误", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                    await RunConvertAsync("gif2webp.exe", arguments, "转换 GIF", outPath);
                }
            }
            finally
            {
                isStarting = false;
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
        private static string ToolPath(string exeName)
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
            MessageBox.Show("找不到 " + exeName + "。\n请确认它和本程序放在同一目录下：\n" + baseDirectory, "缺少工具", MessageBoxButton.OK, MessageBoxImage.Error);
            return null;
        }

        /// <summary>
        /// 执行工具并等待结束。等待放到线程池，带 10 分钟超时，并回显工具的错误输出。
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
                        Task waitTask = Task.Run(() =>
                        {
                            process.WaitForExit();
                        });
                        if (await Task.WhenAny(waitTask, Task.Delay(-1, timeout.Token)) != waitTask)
                        {
                            try
                            {
                                process.Kill(entireProcessTree: true);
                            }
                            catch
                            {
                            }
                            await Task.WhenAny(waitTask, Task.Delay(5000));
                            try
                            {
                                await Task.WhenAll(stdoutTask, stderrTask);
                            }
                            catch
                            {
                            }
                            if (!isClosing && !cancelRequested)
                            {
                                MessageBox.Show(action + "超时（超过 " + ToolTimeoutMilliseconds / 60000 + " 分钟没有结束），已强制终止工具进程。\n\n图片数量太多或单帧过大时，可以分几次生成。", "超时", MessageBoxButton.OK, MessageBoxImage.Warning);
                            }
                            return false;
                        }
                        timeout.Cancel();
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
        private static void LaunchTool(string exeName, string arguments)
        {
            string text = ToolPath(exeName);
            if (text == null)
            {
                return;
            }
            try
            {
                ProcessStartInfo processStartInfo = new ProcessStartInfo(text, arguments);
                processStartInfo.CreateNoWindow = true;
                processStartInfo.UseShellExecute = false;
                Process.Start(processStartInfo);
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法启动 " + exeName + "：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion

        #region 界面辅助
        /// <summary>
        /// 输出前检查：拦截“输出会覆盖输入图”，再询问是否覆盖已有文件。
        /// </summary>
        private static bool ConfirmOverwrite(string path, IEnumerable<string> inputPaths)
        {
            if (inputPaths.Any((string p) => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show("输出文件和输入图片同名，继续会覆盖原图。\n请换个文件名或输出目录：\n" + path, "输出路径不可用", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            if (!File.Exists(path))
            {
                return true;
            }
            return MessageBox.Show("文件已存在，是否覆盖？\n" + path, "确认覆盖", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        }

        /// <summary>
        /// 完成后询问是否打开所在文件夹。
        /// </summary>
        private static void NotifyDone(string path)
        {
            MessageBoxResult messageBoxResult = MessageBox.Show("生成成功：\n" + path + "\n\n是否打开所在文件夹？", "完成", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (messageBoxResult == MessageBoxResult.Yes)
            {
                OpenContainingFolder(path);
            }
        }

        /// <summary>
        /// 在资源管理器里定位到指定文件。
        /// </summary>
        private static void OpenContainingFolder(string path)
        {
            try
            {
                Process.Start("explorer.exe", "/select,\"" + path + "\"");
            }
            catch
            {
            }
        }

        /// <summary>
        /// 切换忙碌状态：锁按钮与参数、显示进度条与取消按钮、切等待光标。
        /// </summary>
        private void SetBusy(bool busy)
        {
            isBusy = busy;
            select_file.IsEnabled = !busy;
            add_file.IsEnabled = !busy;
            save_file.IsEnabled = !busy;
            gif_file.IsEnabled = !busy;
            check_file.IsEnabled = !busy;
            clear_file.IsEnabled = !busy;
            btnBrowseOut.IsEnabled = !busy;
            frame.IsEnabled = !busy;
            loopCount.IsEnabled = !busy;
            lossless.IsEnabled = !busy;
            outDir.IsEnabled = !busy;
            outName.IsEnabled = !busy;
            zip.IsEnabled = !busy && lossless.IsChecked != true;
            progress.Visibility = ((!busy) ? Visibility.Collapsed : Visibility.Visible);
            cancel_convert.Visibility = ((!busy) ? Visibility.Hidden : Visibility.Visible);
            cancel_convert.IsEnabled = busy;
            Cursor = (busy ? Cursors.Wait : null);
        }

        /// <summary>
        /// 更新状态栏文本。
        /// </summary>
        private void SetStatus(string text)
        {
            status.Text = text;
        }

        /// <summary>
        /// 抢占操作权：转换中或已在启动流程里则返回 false，调用方负责复位。
        /// </summary>
        private bool TryBeginOperation()
        {
            if (isBusy || isStarting)
            {
                return false;
            }
            isStarting = true;
            return true;
        }

        /// <summary>
        /// 关窗前收尾：转换中先确认，确认后终止工具进程。
        /// </summary>
        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel)
            {
                return;
            }
            if (isBusy)
            {
                MessageBoxResult messageBoxResult = MessageBox.Show("正在转换，现在退出会中断本次生成（已生成的部分不会保留）。\n确定要退出吗？", "确认退出", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (messageBoxResult != MessageBoxResult.Yes)
                {
                    e.Cancel = true;
                    return;
                }
            }
            isClosing = true;
            try
            {
                if (activeProcess != null && !activeProcess.HasExited)
                {
                    activeProcess.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
            thumbnailCts?.Cancel();
        }

        /// <summary>
        /// 窗口真正关闭后释放可释放字段。
        /// </summary>
        protected override void OnClosed(EventArgs e)
        {
            thumbnailCts?.Dispose();
            thumbnailCts = null;
            base.OnClosed(e);
        }

        #endregion
    }
}
