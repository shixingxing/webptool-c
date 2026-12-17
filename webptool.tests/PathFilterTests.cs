using System;
using System.Collections.Generic;
using Xunit;

namespace webptool.tests
{
    public class PathFilterTests
    {
        private sealed class Item
        {
            public string Path { get; set; }
        }

        [Fact]
        public void 空的新项返回空列表()
        {
            List<Item> fresh = PathFilter.SelectNew(
                new List<Item>(), new[] { @"C:\a.png" }, i => i.Path, out int dup);

            Assert.Empty(fresh);
            Assert.Equal(0, dup);
        }

        [Fact]
        public void 全部重复时返回空并统计数量()
        {
            List<Item> existing = new List<Item> { new Item { Path = @"C:\a.png" } };
            List<Item> incoming = new List<Item>
            {
                new Item { Path = @"C:\a.png" },
                new Item { Path = @"C:\b.png" },
            };

            List<Item> fresh = PathFilter.SelectNew(
                incoming, new[] { existing[0].Path, incoming[1].Path }, i => i.Path, out int dup);

            Assert.Empty(fresh);
            Assert.Equal(2, dup);
        }

        [Fact]
        public void 部分重复时只留下新的()
        {
            List<Item> incoming = new List<Item>
            {
                new Item { Path = @"C:\a.png" },
                new Item { Path = @"C:\b.png" },
                new Item { Path = @"C:\c.png" },
            };

            List<Item> fresh = PathFilter.SelectNew(
                incoming, new[] { @"C:\b.png" }, i => i.Path, out int dup);

            Assert.Equal(2, fresh.Count);
            Assert.Equal(@"C:\a.png", fresh[0].Path);
            Assert.Equal(@"C:\c.png", fresh[1].Path);
            Assert.Equal(1, dup);
        }

        [Fact]
        public void 重复判断忽略大小写()
        {
            List<Item> incoming = new List<Item>
            {
                new Item { Path = @"C:\Seq\BG1_00001.PNG" },
                new Item { Path = @"C:\seq\bg1_00002.png" },
            };

            List<Item> fresh = PathFilter.SelectNew(
                incoming, new[] { @"c:\seq\BG1_00001.png" }, i => i.Path, out int dup);

            Assert.Single(fresh);
            Assert.Equal(@"C:\seq\bg1_00002.png", fresh[0].Path);
            Assert.Equal(1, dup);
        }

        [Fact]
        public void 同一批新项内部也会去重()
        {
            List<Item> incoming = new List<Item>
            {
                new Item { Path = @"C:\a.png" },
                new Item { Path = @"C:\a.png" },
            };

            List<Item> fresh = PathFilter.SelectNew(
                incoming, Array.Empty<string>(), i => i.Path, out int dup);

            Assert.Single(fresh);
            Assert.Equal(1, dup);
        }

        [Fact]
        public void 同一路径的不同写法归一化后判等()
        {
            Assert.True(PathFilter.SamePath(@"C:\imgs\..\imgs\a.webp", "C:/imgs/a.webp"));
            Assert.True(PathFilter.SamePath(@"C:\imgs\.\a.webp", @"C:\imgs\a.webp"));
        }

        [Fact]
        public void 同一路径判等忽略大小写()
        {
            Assert.True(PathFilter.SamePath(@"C:\Imgs\A.WEBP", @"c:\imgs\a.webp"));
        }

        [Fact]
        public void 不同路径不判等()
        {
            Assert.False(PathFilter.SamePath(@"C:\imgs\a.webp", @"C:\imgs\b.webp"));
            Assert.False(PathFilter.SamePath(@"C:\imgs\a.webp", @"D:\imgs\a.webp"));
        }

        [Fact]
        public void 同一路径判等null安全()
        {
            Assert.False(PathFilter.SamePath(null, @"C:\imgs\a.webp"));
            Assert.False(PathFilter.SamePath(@"C:\imgs\a.webp", null));
            Assert.False(PathFilter.SamePath(null, null));
        }
    }
}
