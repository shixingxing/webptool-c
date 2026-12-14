using System;
using System.Collections.Generic;
using System.IO;

namespace webptool
{
    /// <summary>
    /// 帧尺寸一致性检查。img2webp 要求所有帧尺寸相同，提前查能直接告诉用户是哪一帧不合适。
    /// 读取尺寸的动作由调用方注入（probe），这样纯逻辑部分可以脱离真实文件做单测。
    /// </summary>
    public static class FrameSizeCheck
    {
        /// <summary>
        /// 返回 null 表示一致（或没有可比的数据）；否则返回给用户看的说明。
        /// probe 返回 null 表示这一帧读不出尺寸（坏图 / WPF 解不了的格式），跳过不参与比较。
        /// </summary>
        public static string FindMismatch(
            IReadOnlyList<string> frames,
            Func<string, (int Width, int Height)?> probe)
        {
            if (frames == null || frames.Count < 2 || probe == null)
            {
                return null;
            }

            (int Width, int Height)? baseline = null;
            string baselineFile = null;
            int baselineIndex = -1;

            for (int i = 0; i < frames.Count; i++)
            {
                (int Width, int Height)? size = probe(frames[i]);
                if (size == null)
                {
                    continue;
                }

                if (baseline == null)
                {
                    baseline = size;
                    baselineFile = frames[i];
                    baselineIndex = i;
                    continue;
                }

                if (size.Value.Width != baseline.Value.Width || size.Value.Height != baseline.Value.Height)
                {
                    // 基准帧不一定是第 1 张：前面读不出尺寸的帧会被跳过，所以这里要报它的真实序号
                    return "第 " + (i + 1) + " 张尺寸不一致：\n" +
                           Path.GetFileName(frames[i]) + " 是 " + size.Value.Width + "×" + size.Value.Height + "\n" +
                           "第 " + (baselineIndex + 1) + " 张 " + Path.GetFileName(baselineFile) + " 是 " +
                           baseline.Value.Width + "×" + baseline.Value.Height + "\n\n" +
                           "img2webp 要求所有帧尺寸相同，请先把图片统一裁切/缩放到同一尺寸。";
                }
            }

            return null;
        }
    }
}
