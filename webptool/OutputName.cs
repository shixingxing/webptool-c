using System;
using System.Collections.Generic;
using System.IO;

namespace webptool
{
    /// <summary>
    /// 输出文件名校验：非法字符、结尾空格/点、Windows 保留设备名。
    /// 返回给用户看的错误说明；返回 null 表示这个名字可以用。
    /// </summary>
    public static class OutputName
    {
        private static readonly HashSet<string> ReservedNames =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "CON", "PRN", "AUX", "NUL",
                "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
            };

        public static string Validate(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
            {
                return "文件名不能为空。";
            }

            string name = fileName.Trim();

            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return "文件名里不能包含这些字符：  < > : \" / \\ | ? *";
            }

            // Windows 会静默吃掉结尾的空格和点，容易和用户预期不一致
            if (name.EndsWith('.') || name.EndsWith(' '))
            {
                return "文件名不能以空格或点结尾。";
            }

            // Windows 判断保留名只看第一个点之前的部分：
            // "CON.webp"、"CON .webp"、"CON.txt.webp" 都算命中；".webp" 第一部分为空，不算。
            int firstDot = name.IndexOf('.');
            string stem = (firstDot >= 0 ? name.Substring(0, firstDot) : name).TrimEnd('.', ' ');
            if (ReservedNames.Contains(stem))
            {
                return "“" + stem + "” 是 Windows 保留的设备名，不能作为文件名，请换一个。";
            }

            return null;
        }
    }
}
