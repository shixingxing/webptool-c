using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace webptool
{
    /// <summary>
    /// 大图预览窗口：全尺寸解码，滚轮缩放（LayoutTransform 保证滚动条可用），
    /// 双击/「适合窗口」按钮复原，Esc 关闭。webp 源文件交给 vwebp 打开。
    /// 交互全部用 override 实现：
    /// - 滚轮必须用 PreviewMouseWheel（隧道事件）：ScrollViewer 会把冒泡的
    ///   MouseWheel 标记为已处理，Window 的 OnMouseWheel 永远收不到；
    /// - 缩放幅度按 Delta 比例计算：系统会把连续滚轮合并成一条大 Delta
    ///   事件（实测 3 格合并成 Delta=360），固定步长会导致快滚几乎无感；
    /// - 双击用 OnPreviewMouseDown 的 ClickCount（同理隧道事件：ScrollViewer
    ///   会处理冒泡的 MouseLeftButtonDown），Esc 用 OnPreviewKeyDown。
    /// </summary>
    public partial class PreviewWindow : Window
    {
        private BitmapSource _source;
        private double _fitScale = 1.0;
        private double _scale = 1.0;

        public PreviewWindow(string filePath)
        {
            InitializeComponent();

            string fileName = Path.GetFileName(filePath);
            Title = "大图预览 — " + fileName;

            if (string.Equals(Path.GetExtension(filePath), ".webp", StringComparison.OrdinalIgnoreCase))
            {
                // WPF 不解 webp：复用现有 vwebp 工具打开，本窗口直接退出
                Loaded += delegate
                {
                    MainWindow.LaunchTool("vwebp.exe", "\"" + filePath + "\"");
                    Close();
                };
                return;
            }

            try
            {
                BitmapImage bitmapImage = new BitmapImage();
                bitmapImage.BeginInit();
                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                bitmapImage.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmapImage.UriSource = new Uri(filePath, UriKind.Absolute);
                bitmapImage.EndInit();
                bitmapImage.Freeze();
                _source = bitmapImage;
                img.Source = _source;
                Title = string.Format(
                    "大图预览 — {0}（{1}×{2}）",
                    fileName, _source.PixelWidth, _source.PixelHeight);
            }
            catch (Exception ex)
            {
                err.Text = "无法预览该文件：" + ex.Message;
                err.Visibility = Visibility.Visible;
                hint.Visibility = Visibility.Collapsed;
                return;
            }

            // 窗口布局完成后计算适合窗口的缩放；拿到键盘焦点 Esc 才有效
            ContentRendered += delegate { FitToWindow(); };
            Loaded += delegate
            {
                Focus();
                Keyboard.Focus(this);
            };
        }

        /// <summary>
        /// Esc 关闭。用隧道事件 override，窗口有键盘焦点时必然触发。
        /// </summary>
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        /// <summary>
        /// 滚轮缩放：0.1x ~ 10x，幅度按 Delta 比例（1 格 = ×1.2）。
        /// Preview 阶段先于 ScrollViewer 处理，不会被滚动逻辑吞掉。
        /// </summary>
        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);
            if (_source == null)
            {
                return;
            }
            double steps = Math.Max(-5.0, Math.Min(5.0, e.Delta / 120.0));
            double factor = Math.Pow(1.2, steps);
            double next = Math.Max(0.1, Math.Min(10.0, _scale * factor));
            if (Math.Abs(next - _scale) < 0.0001)
            {
                return;
            }
            ApplyScale(next);
            e.Handled = true;   // 缩放后滚动条已同步，不需要 ScrollViewer 再滚
        }

        /// <summary>
        /// 双击复原到适合窗口。
        /// 必须用隧道事件 PreviewMouseDown：ScrollViewer 的类处理器会把冒泡的
        /// MouseLeftButtonDown 标记为已处理，Window 的 OnMouseLeftButtonDown
        /// （类 override 默认跳过已处理事件）永远收不到，双击检测形同虚设。
        /// </summary>
        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseDown(e);
            if (_source == null || e.ChangedButton != MouseButton.Left || e.ClickCount != 2)
            {
                return;
            }
            // 排除工具栏按钮：隧道事件先于按钮命中，双击按钮不应触发复原
            DependencyObject node = e.OriginalSource as DependencyObject;
            while (node != null)
            {
                if (node is System.Windows.Controls.Primitives.ButtonBase)
                {
                    return;
                }
                node = System.Windows.Media.VisualTreeHelper.GetParent(node);
            }
            FitToWindow();
            e.Handled = true;
        }

        private void Zoom_In_Click(object sender, RoutedEventArgs e)
        {
            ApplyScale(Math.Min(10.0, _scale * 1.25));
        }

        private void Zoom_Out_Click(object sender, RoutedEventArgs e)
        {
            ApplyScale(Math.Max(0.1, _scale / 1.25));
        }

        private void Fit_Click(object sender, RoutedEventArgs e)
        {
            FitToWindow();
        }

        /// <summary>
        /// 适合窗口：取视口与图片比例的较小值，且不超过 100%（小图不放大）。
        /// </summary>
        private void FitToWindow()
        {
            if (_source == null)
            {
                return;
            }
            double viewportWidth = scroll.ViewportWidth;
            double viewportHeight = scroll.ViewportHeight;
            if (viewportWidth <= 0 || double.IsNaN(viewportWidth) || viewportHeight <= 0 || double.IsNaN(viewportHeight))
            {
                viewportWidth = scroll.ActualWidth;
                viewportHeight = scroll.ActualHeight;
            }
            if (viewportWidth <= 0 || viewportHeight <= 0)
            {
                return;
            }
            double widthScale = viewportWidth / _source.PixelWidth;
            double heightScale = viewportHeight / _source.PixelHeight;
            _fitScale = Math.Min(1.0, Math.Min(widthScale, heightScale));
            ApplyScale(_fitScale);
        }

        private void ApplyScale(double scale)
        {
            _scale = scale;
            img.LayoutTransform = new ScaleTransform(scale, scale);
        }
    }
}
