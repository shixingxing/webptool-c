using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;

namespace webptool
{
    /// <summary>
    /// 列表中的一张图片。缩略图异步解码后通过 INotifyPropertyChanged 刷新。
    /// </summary>
    public sealed class ImageItem : INotifyPropertyChanged
    {
        private int _index;
        private BitmapSource _thumbnail;

        public ImageItem(string filePath)
        {
            FilePath = filePath;
            FileName = Path.GetFileName(filePath);
            DirectoryName = Path.GetDirectoryName(filePath) ?? string.Empty;
            DirectoryLeaf = GetLeafName(DirectoryName);

            long size = 0;
            try
            {
                size = new FileInfo(filePath).Length;
            }
            catch
            {
                // 读不到大小不影响使用
            }
            SizeText = FormatSize(size);
        }

        public string FilePath { get; }

        public string FileName { get; }

        /// <summary>完整目录路径，用于 ToolTip。</summary>
        public string DirectoryName { get; }

        /// <summary>目录的末级名字（列表里只显示这个，长路径才不会把列撑爆）。</summary>
        public string DirectoryLeaf { get; }

        public string SizeText { get; }

        /// <summary>缩略图解码失败（坏图/不支持的格式），下次追加文件时不再重试。</summary>
        public bool ThumbnailFailed { get; set; }

        /// <summary>1 开始的帧序号。</summary>
        public int Index
        {
            get { return _index; }
            set
            {
                if (_index == value)
                {
                    return;
                }
                _index = value;
                Raise(nameof(Index));
            }
        }

        public BitmapSource Thumbnail
        {
            get { return _thumbnail; }
            set
            {
                if (ReferenceEquals(_thumbnail, value))
                {
                    return;
                }
                _thumbnail = value;
                Raise(nameof(Thumbnail));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private static string GetLeafName(string directory)
        {
            if (string.IsNullOrEmpty(directory))
            {
                return string.Empty;
            }

            string trimmed = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int cut = trimmed.LastIndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });

            // 根目录（如 "C://"）去掉尾部斜杠后只剩 "C:"，原样显示
            return cut < 0 ? trimmed : trimmed.Substring(cut + 1);
        }

        /// <summary>
        /// 固定用 InvariantCulture，避免区域设置把小数点变成逗号（1,5 KB）。
        /// </summary>
        private static string FormatSize(long bytes)
        {
            if (bytes < 1024)
            {
                return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            }
            if (bytes < 1024 * 1024)
            {
                return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            }
            return (bytes / 1024.0 / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
        }
    }
}
