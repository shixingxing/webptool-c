using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace webptool
{
    /// <summary>界面辅助：列宽自适应、菜单状态、忙碌/状态栏、确认与关闭。</summary>
    public partial class MainWindow : Window
    {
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
            // 其余列宽从 GridView 实际取值累加，不再硬编码 44/68/220/80，
            // 这样 XAML 里调列宽时「目录」列会自动跟上，不会静默错位
            double otherColumns = 0.0;
            if (file_list.View is GridView view)
            {
                foreach (GridViewColumn column in view.Columns)
                {
                    if (ReferenceEquals(column, dirColumn))
                    {
                        continue;
                    }

                    // 固定宽度取声明值；Width="Auto"（NaN）时取布局后的实际宽度，
                    // 否则会把这一列漏算，目录列多占宽度 → 横向滚动已禁用，右边直接被裁掉
                    double width = double.IsNaN(column.Width) ? column.ActualWidth : column.Width;
                    if (width > 0)
                    {
                        otherColumns += width;
                    }
                }
            }

            double available = ((listScrollViewer != null && listScrollViewer.ViewportWidth > 0.0) ? listScrollViewer.ViewportWidth : Math.Max(0.0, file_list.ActualWidth - 20.0));
            double targetWidth = Math.Max(120.0, available - otherColumns);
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
            foreach (object item in contextMenu.Items)
            {
                if (item is MenuItem menuItem)
                {
                    menuItem.IsEnabled = !IsLocked;
                }
            }
        }


        #endregion

        #region 状态与提示
        /// <summary>
        /// 输出前检查：拦截“输出会覆盖输入图”，再询问是否覆盖已有文件。
        /// </summary>
        private static bool ConfirmOverwrite(string path, IEnumerable<string> inputPaths)
        {
            if (inputPaths.Any((string p) => PathFilter.SamePath(p, path)))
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
                // 打开资源管理器失败（如被策略禁用）只影响便利功能，生成结果不受影响
            }
        }

        /// <summary>
        /// 是否处于锁定状态：转换中，或启动流程中（弹选择框、校验参数、尺寸预检）。
        /// 锁定期间编辑类操作一律拒绝；界面控件的禁用由 UpdateInteractionState 统一负责。
        /// </summary>
        private bool IsLocked
        {
            get { return isBusy || isStarting; }
        }

        /// <summary>
        /// 切换转换忙碌状态：只改状态与界面，是否真正跑工具进程由调用方决定。
        /// </summary>
        private void SetBusy(bool busy)
        {
            isBusy = busy;
            UpdateInteractionState();
        }

        /// <summary>
        /// 按当前状态刷新界面：转换中或启动流程中都锁住按钮与参数，避免预检期间改列表、
        /// 重复点击被静默丢弃；进度条与「取消」只在真正跑工具进程时显示。
        /// </summary>
        private void UpdateInteractionState()
        {
            bool locked = IsLocked;
            select_file.IsEnabled = !locked;
            add_file.IsEnabled = !locked;
            save_file.IsEnabled = !locked;
            gif_file.IsEnabled = !locked;
            check_file.IsEnabled = !locked;
            clear_file.IsEnabled = !locked;
            btnBrowseOut.IsEnabled = !locked;
            frame.IsEnabled = !locked;
            loopCount.IsEnabled = !locked;
            lossless.IsEnabled = !locked;
            outDir.IsEnabled = !locked;
            outName.IsEnabled = !locked;
            zip.IsEnabled = !locked && lossless.IsChecked != true;
            progress.Visibility = (isBusy ? Visibility.Visible : Visibility.Collapsed);
            cancel_convert.Visibility = (isBusy ? Visibility.Visible : Visibility.Hidden);
            cancel_convert.IsEnabled = isBusy;
            Cursor = (locked ? Cursors.Wait : null);
        }

        /// <summary>
        /// 更新状态栏文本。
        /// </summary>
        private void SetStatus(string text)
        {
            status.Text = text;
        }

        /// <summary>
        /// 抢占操作权：转换中或已在启动流程里则返回 false，同时锁住界面、防止重复点击；
        /// 调用方用完必须在 finally 里调 EndOperation 解锁。
        /// </summary>
        private bool TryBeginOperation()
        {
            if (IsLocked)
            {
                return false;
            }
            isStarting = true;
            UpdateInteractionState();
            return true;
        }

        /// <summary>
        /// 结束启动流程并恢复界面（与 TryBeginOperation 配对）。
        /// </summary>
        private void EndOperation()
        {
            isStarting = false;
            UpdateInteractionState();
        }

        #endregion

        #region 关闭与释放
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
            // 只 Cancel：CTS 一定已经交给 LoadThumbnailsAsync，
            // 由它的 finally 释放；这里再 Dispose 会与正在读取 token 的任务冲突。
            thumbnailCts?.Cancel();

            // 不要 Dispose addPathsGate：关窗时 AddPaths / Clear_Click 的 await 续体
            // 可能仍在门外等待或即将执行 finally 里的 Release()，
            // 此时 Dispose 会让 Release/WaitAsync 抛 ObjectDisposedException，
            // 而这些是 async void 事件链，异常会冒泡到 UI 线程导致进程崩溃。
            // SemaphoreSlim 未用过 AvailableWaitHandle，不持有内核句柄，不 Dispose 无泄漏。
            base.OnClosed(e);
        }
        #endregion

    }
}
