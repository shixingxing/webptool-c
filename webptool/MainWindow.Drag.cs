using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace webptool
{
    /// <summary>列表内拖拽排序：插入线、自动滚动、命中测试，以及窗口级文件拖放。</summary>
    public partial class MainWindow : Window
    {
        #region 拖拽交互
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
            if (IsLocked || e.LeftButton != MouseButtonState.Pressed || dragCandidate == null)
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
                e.Effects = ((!IsLocked) ? DragDropEffects.Move : DragDropEffects.None);
                e.Handled = true;
                if (IsLocked)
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
            if (IsLocked)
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

        #endregion

        #region 插入线与自动滚动
        /// <summary>
        /// 把鼠标位置换算成“应插入到第几项之前”；虚拟化下只命中真实存在的行。
        /// </summary>
        private int InsertIndexFromPoint(Point point)
        {
            IInputElement inputElement = file_list.InputHitTest(point);
            ListViewItem listViewItem = FindAncestor<ListViewItem>((DependencyObject)((inputElement is DependencyObject) ? inputElement : null));
            if (listViewItem == null)
            {
                // 没命中行有两种情况：列头/首行上方 → 插到最前；最后一行下方 → 插到最后。
                // 以前一律返回 items.Count，导致"拖到列头松手"会把图片甩到末尾。
                return IsAboveFirstVisibleRow(point) ? 0 : items.Count;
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
        /// 指针是否在第一个可见行之上（列头区域或顶部空白）。
        /// 直接取 ItemsPresenter 的上边界（可见行区域的顶），不再从下标 0 开始逐个
        /// ContainerFromIndex 找第一个已实现容器——虚拟化下前面全是 null，大列表每次
        /// DragOver 都要 O(n) 空转。
        /// </summary>
        private bool IsAboveFirstVisibleRow(Point point)
        {
            if (itemsPresenter == null)
            {
                itemsPresenter = FindDescendant<ItemsPresenter>((DependencyObject)(object)file_list);
            }
            if (itemsPresenter == null || !itemsPresenter.IsVisible)
            {
                return false;
            }
            double rowsTop = itemsPresenter.TranslatePoint(new Point(0.0, 0.0), file_list).Y;
            return point.Y < rowsTop;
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
            if (index < items.Count && file_list.ItemContainerGenerator.ContainerFromIndex(index) is ListViewItem listViewItem && listViewItem.IsVisible)
            {
                val = listViewItem.TranslatePoint(new Point(0.0, 0.0), file_list);
                return val.Y;
            }
            if (file_list.ItemContainerGenerator.ContainerFromIndex(items.Count - 1) is ListViewItem listViewItem2 && listViewItem2.IsVisible)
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
            if (IsLocked || listScrollViewer == null || Math.Abs(autoScrollDelta) < 0.01)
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

        #region 窗口级拖放
        private void Window_DragOver(object sender, DragEventArgs e)
        {
            bool accept = !IsLocked && e.Data.GetDataPresent(DataFormats.FileDrop);
            e.Effects = (accept ? DragDropEffects.Copy : DragDropEffects.None);
            e.Handled = true;
        }

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (IsLocked)
            {
                SetStatus("正在处理，完成后再拖入文件");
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

    }
}
