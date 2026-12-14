using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace webptool.tests
{
    /// <summary>
    /// 列表排序：自然序 + 路径兜底。兜底这级存在的意义就是"结果确定"，
    /// 所以测试重点不是"排得好看"，而是"两次比较方向相反、顺序唯一"。
    /// </summary>
    public class ImageItemComparerTests
    {
        private static ImageItem Item(string path)
        {
            return new ImageItem(path); // 文件不必真实存在：读大小失败会被吞掉
        }

        [Fact]
        public void 文件名不同时按自然序()
        {
            ImageItem a = Item(@"C:\seq\BG1_00002.png");
            ImageItem b = Item(@"C:\seq\BG1_00010.png");

            Assert.True(ImageItemComparer.Instance.Compare(a, b) < 0);
            Assert.True(ImageItemComparer.Instance.Compare(b, a) > 0);
        }

        [Fact]
        public void 同名文件按完整路径确定先后()
        {
            ImageItem a = Item(@"C:\seqA\00001.png");
            ImageItem b = Item(@"C:\seqB\00001.png");

            int ab = ImageItemComparer.Instance.Compare(a, b);
            int ba = ImageItemComparer.Instance.Compare(b, a);

            Assert.NotEqual(0, ab);
            Assert.Equal(-ab, ba);   // 方向相反，说明顺序唯一
        }

        [Fact]
        public void 只有大小写不同的路径也能分出先后()
        {
            ImageItem a = Item(@"C:\Seq\00001.png");
            ImageItem b = Item(@"C:\seq\00001.png");

            int ab = ImageItemComparer.Instance.Compare(a, b);

            Assert.NotEqual(0, ab);  // 忽略大小写相同后，靠 CompareOrdinal 决出
            Assert.Equal(-ab, ImageItemComparer.Instance.Compare(b, a));
        }

        [Fact]
        public void 相同对象返回零()
        {
            ImageItem a = Item(@"C:\seq\a.png");

            Assert.Equal(0, ImageItemComparer.Instance.Compare(a, a));
        }

        [Fact]
        public void null安全()
        {
            ImageItem a = Item(@"C:\seq\a.png");

            Assert.Equal(0, ImageItemComparer.Instance.Compare(null, null));
            Assert.True(ImageItemComparer.Instance.Compare(null, a) < 0);
            Assert.True(ImageItemComparer.Instance.Compare(a, null) > 0);
        }

        [Fact]
        public void 整体排序结果确定且递增()
        {
            List<ImageItem> items = new List<ImageItem>
            {
                Item(@"C:\b\00010.png"),
                Item(@"C:\a\00002.png"),
                Item(@"C:\a\00001.png"),
                Item(@"C:\b\00002.png"),
            };

            items.Sort(ImageItemComparer.Instance);
            string[] first = items.Select(i => i.FilePath).ToArray();

            items.Reverse();
            items.Sort(ImageItemComparer.Instance);
            string[] second = items.Select(i => i.FilePath).ToArray();

            Assert.Equal(first, second);   // 打乱重排结果一致
            Assert.Equal(@"C:\a\00001.png", first[0]);
            Assert.Equal(@"C:\a\00002.png", first[1]);
            Assert.Equal(@"C:\b\00002.png", first[2]);
            Assert.Equal(@"C:\b\00010.png", first[3]);
        }
    }
}
