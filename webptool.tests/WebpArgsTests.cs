using System;
using System.Collections.Generic;
using Xunit;

namespace webptool.tests
{
    /// <summary>
    /// 锁住 img2webp / gif2webp 的命令行拼接规则。
    /// 这两处最容易在后续改动中被"顺手重排"改坏，而用错时工具不会报错、只会生成错误的动图。
    /// </summary>
    public class WebpArgsTests
    {
        private static readonly string[] ThreeFrames =
        {
            @"C:\seq\BG1_00001.png",
            @"C:\seq\BG1_00002.png",
            @"C:\seq\BG1_00003.png",
        };

        [Fact]
        public void BuildAnimation_每帧时长写在文件名之前()
        {
            string args = WebpArgs.BuildAnimation(ThreeFrames, 42, 0, 90, false, @"C:\seq\output.webp");

            // 每个文件名前面都必须紧跟属于它自己的 -d
            Assert.Contains(@"-d 42 ""C:\seq\BG1_00001.png""", args);
            Assert.Contains(@"-d 42 ""C:\seq\BG1_00002.png""", args);
            Assert.Contains(@"-d 42 ""C:\seq\BG1_00003.png""", args);

            // 第一个 -d 必须出现在第一个文件名之前（旧写法把 -d 追加在文件名后面，首帧会退回默认 100ms）
            Assert.True(
                args.IndexOf("-d 42", StringComparison.Ordinal) < args.IndexOf(@"""C:\seq\BG1_00001.png""", StringComparison.Ordinal),
                "第一个 -d 必须写在第一帧之前");

            // -d 的数量要和帧数一致，不能多也不能少
            Assert.Equal(ThreeFrames.Length, CountOccurrences(args, "-d "));
        }

        private static int CountOccurrences(string text, string token)
        {
            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }
            return count;
        }

        [Fact]
        public void BuildAnimation_有损_带lossy和质量()
        {
            string args = WebpArgs.BuildAnimation(ThreeFrames, 42, 0, 90, false, @"C:\seq\out.webp");

            Assert.StartsWith("-loop 0 -lossy -q 90 ", args);
            Assert.DoesNotContain("-lossless", args);
        }

        [Fact]
        public void BuildAnimation_无损_不带质量参数()
        {
            string args = WebpArgs.BuildAnimation(ThreeFrames, 42, 2, 90, true, @"C:\seq\out.webp");

            Assert.StartsWith("-loop 2 -lossless ", args);
            Assert.DoesNotContain("-lossy", args);
            Assert.DoesNotContain("-q ", args);
        }

        [Fact]
        public void BuildAnimation_输出路径带引号且在最末()
        {
            string args = WebpArgs.BuildAnimation(ThreeFrames, 42, 0, 90, false, @"C:\out dir\out put.webp");

            Assert.EndsWith(@"-o ""C:\out dir\out put.webp""", args);
        }

        [Fact]
        public void BuildAnimation_含空格的文件名被引号包住()
        {
            string[] frames = { @"C:\my frames\frame 001.png" };

            string args = WebpArgs.BuildAnimation(frames, 42, 0, 90, false, @"C:\out.webp");

            Assert.Contains(@"""C:\my frames\frame 001.png""", args);
        }

        [Fact]
        public void BuildAnimation_没有帧时抛异常()
        {
            Assert.Throws<ArgumentException>(
                () => WebpArgs.BuildAnimation(new List<string>(), 42, 0, 90, false, @"C:\out.webp"));
        }

        [Fact]
        public void BuildAnimation_输出路径为空时抛异常()
        {
            Assert.Throws<ArgumentException>(
                () => WebpArgs.BuildAnimation(ThreeFrames, 42, 0, 90, false, "  "));
        }

        [Fact]
        public void BuildGif_有损_带lossy()
        {
            string args = WebpArgs.BuildGif(@"C:\g\a b.gif", 80, false, @"C:\g\a b.webp");

            Assert.StartsWith(@"-lossy -q 80 ""C:\g\a b.gif"" ", args);
            Assert.EndsWith(@"-o ""C:\g\a b.webp""", args);
        }

        [Fact]
        public void BuildGif_无损_只给质量()
        {
            string args = WebpArgs.BuildGif(@"C:\g\a.gif", 100, true, @"C:\g\a.webp");

            Assert.StartsWith("-q 100 ", args);
            Assert.DoesNotContain("-lossy", args);
        }

        [Theory]
        [InlineData(24, 42)]
        [InlineData(30, 33)]
        [InlineData(60, 17)]
        [InlineData(1, 1000)]
        [InlineData(240, 4)]
        public void FrameDurationFromFps_四舍五入到毫秒(int fps, int expected)
        {
            Assert.Equal(expected, WebpArgs.FrameDurationFromFps(fps));
        }

        [Fact]
        public void FrameDurationFromFps_非法帧率抛异常()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => WebpArgs.FrameDurationFromFps(0));
        }
    }
}
