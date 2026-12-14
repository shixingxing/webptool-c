using System;
using System.Collections.Generic;
using System.Text;

namespace webptool
{
    /// <summary>
    /// img2webp / gif2webp 的命令行参数构造。纯函数：不碰界面、不碰文件系统，可以直接单测。
    ///
    /// 两条最容易写错的规则集中放在这里，避免散落在事件处理里被改错：
    /// 1) img2webp 的 -d 是"作用于其后图片"的逐帧选项，必须写在文件名之前；
    /// 2) 所有路径一律加引号，目录带空格时才不会被拆成多个参数。
    /// </summary>
    public static class WebpArgs
    {
        /// <summary>帧率换算成每帧显示时长（毫秒），四舍五入更接近真实帧率（24fps → 42ms）。</summary>
        public static int FrameDurationFromFps(int fps)
        {
            if (fps < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(fps), "帧率必须大于 0");
            }

            return Math.Max(1, (int)Math.Round(1000.0 / fps));
        }

        /// <summary>图片序列 → 动图 WebP。</summary>
        public static string BuildAnimation(
            IReadOnlyList<string> frames,
            int frameDurationMs,
            int loopCount,
            int quality,
            bool lossless,
            string outputPath)
        {
            if (frames == null || frames.Count == 0)
            {
                throw new ArgumentException("至少需要一帧图片", nameof(frames));
            }
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                throw new ArgumentException("输出路径不能为空", nameof(outputPath));
            }

            StringBuilder cmd = new StringBuilder();
            cmd.Append("-loop ").Append(loopCount).Append(' ');

            if (lossless)
            {
                cmd.Append("-lossless ");
            }
            else
            {
                cmd.Append("-lossy -q ").Append(quality).Append(' ');
            }

            foreach (string frame in frames)
            {
                // -d 写在文件名之前，才会作用于这一帧
                cmd.Append("-d ").Append(frameDurationMs).Append(' ');
                cmd.Append('"').Append(frame).Append("\" ");
            }

            cmd.Append("-o \"").Append(outputPath).Append('"');
            return cmd.ToString();
        }

        /// <summary>GIF → WebP。gif2webp 没有 -lossless / -loop：默认就是无损，循环次数沿用源文件。</summary>
        public static string BuildGif(string gifPath, int quality, bool lossless, string outputPath)
        {
            if (string.IsNullOrWhiteSpace(gifPath))
            {
                throw new ArgumentException("GIF 路径不能为空", nameof(gifPath));
            }
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                throw new ArgumentException("输出路径不能为空", nameof(outputPath));
            }

            StringBuilder cmd = new StringBuilder();

            if (!lossless)
            {
                cmd.Append("-lossy ");
            }

            cmd.Append("-q ").Append(quality).Append(' ');
            cmd.Append('"').Append(gifPath).Append("\" ");
            cmd.Append("-o \"").Append(outputPath).Append('"');
            return cmd.ToString();
        }
    }
}
