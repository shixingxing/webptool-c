using System.Collections.Generic;
using Xunit;

namespace webptool.tests
{
    /// <summary>
    /// 帧尺寸预检：用注入的假 probe 测纯逻辑，不依赖真实图片文件。
    /// </summary>
    public class FrameSizeCheckTests
    {
        private static readonly string[] Frames =
        {
            @"C:\seq\BG1_00001.png",
            @"C:\seq\BG1_00002.png",
            @"C:\seq\BG1_00003.png",
        };

        [Fact]
        public void 尺寸一致时返回null()
        {
            string result = FrameSizeCheck.FindMismatch(Frames, _ => (690, 130));

            Assert.Null(result);
        }

        [Fact]
        public void 尺寸不一致时指出是第几张和哪个文件()
        {
            (int, int)? Probe(string path)
            {
                return path.EndsWith("00002.png") ? (800, 600) : (690, 130);
            }

            string result = FrameSizeCheck.FindMismatch(Frames, Probe);

            Assert.NotNull(result);
            Assert.Contains("第 2 张", result);
            Assert.Contains("BG1_00002.png", result);
            Assert.Contains("800×600", result);
            Assert.Contains("690×130", result);
        }

        [Fact]
        public void 读不出尺寸的帧被跳过不误报()
        {
            (int, int)? Probe(string path)
            {
                // 中间那帧当作 webp：WPF 解不了，probe 返回 null
                if (path.EndsWith("00002.png"))
                {
                    return null;
                }
                return path.EndsWith("00003.png") ? (690, 130) : (690, 130);
            }

            Assert.Null(FrameSizeCheck.FindMismatch(Frames, Probe));
        }

        [Fact]
        public void 只有一帧时不检查()
        {
            Assert.Null(FrameSizeCheck.FindMismatch(new[] { Frames[0] }, _ => (1, 1)));
        }

        [Fact]
        public void 空列表不检查()
        {
            Assert.Null(FrameSizeCheck.FindMismatch(new List<string>(), _ => (1, 1)));
        }

        [Fact]
        public void 第一帧读不出时用后面第一个可读帧当基准_并报出它的真实序号()
        {
            (int, int)? Probe(string path)
            {
                if (path.EndsWith("00001.png"))
                {
                    return null;
                }
                return path.EndsWith("00002.png") ? (100, 200) : (100, 201);
            }

            string result = FrameSizeCheck.FindMismatch(Frames, Probe);

            Assert.NotNull(result);
            Assert.Contains("第 3 张", result);
            Assert.Contains("BG1_00002.png", result);

            // 基准是第 2 张，不能写成"第 1 张"
            Assert.Contains("第 2 张 BG1_00002.png", result);
            Assert.DoesNotContain("第 1 张", result);
        }

        [Fact]
        public void 基准是第一帧时提示第1张()
        {
            (int, int)? Probe(string path)
            {
                return path.EndsWith("00002.png") ? (100, 201) : (100, 200);
            }

            string result = FrameSizeCheck.FindMismatch(Frames, Probe);

            Assert.NotNull(result);
            Assert.Contains("第 2 张尺寸不一致", result);
            Assert.Contains("第 1 张 BG1_00001.png", result);
        }
    }
}
