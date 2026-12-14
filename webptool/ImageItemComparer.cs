using System;
using System.Collections.Generic;

namespace webptool
{
    /// <summary>
    /// 列表排序规则：自然序 → 完整路径（忽略大小写）→ 序数比较。
    ///
    /// 后两级只为"同名文件"提供确定的先后顺序：List.Sort 本身不稳定，
    /// 少了兜底会出现两次运行顺序不一致。
    /// </summary>
    public sealed class ImageItemComparer : IComparer<ImageItem>
    {
        public static readonly ImageItemComparer Instance = new ImageItemComparer();

        public int Compare(ImageItem x, ImageItem y)
        {
            if (ReferenceEquals(x, y))
            {
                return 0;
            }
            if (x == null)
            {
                return -1;
            }
            if (y == null)
            {
                return 1;
            }

            int cmp = NaturalComparer.Compare(x.FileName, y.FileName);
            if (cmp != 0)
            {
                return cmp;
            }

            cmp = string.Compare(x.FilePath, y.FilePath, StringComparison.OrdinalIgnoreCase);
            return cmp != 0 ? cmp : string.CompareOrdinal(x.FilePath, y.FilePath);
        }
    }
}
