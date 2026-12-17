using System;
using System.Collections.Generic;
using System.IO;

namespace webptool
{
    /// <summary>
    /// 按已有路径过滤新项（路径比较忽略大小写）。
    /// 抽成纯函数是为了覆盖一个并发场景：AddPaths 在两次 await 之间，
    /// 用户可能又拖入同一批文件，合并前必须按最新列表再过滤一次，否则会出现重复帧。
    /// </summary>
    public static class PathFilter
    {
        /// <summary>返回真正新增的项；被过滤掉的数量通过 duplicateCount 传回。</summary>
        public static List<T> SelectNew<T>(
            IEnumerable<T> incoming,
            IEnumerable<string> existingPaths,
            Func<T, string> pathOf,
            out int duplicateCount)
        {
            HashSet<string> known = new HashSet<string>(existingPaths, StringComparer.OrdinalIgnoreCase);
            List<T> fresh = new List<T>();
            duplicateCount = 0;

            foreach (T item in incoming)
            {
                if (known.Add(pathOf(item)))
                {
                    fresh.Add(item);
                }
                else
                {
                    duplicateCount++;
                }
            }

            return fresh;
        }

        /// <summary>
        /// 判断两条路径是否指向同一个文件：先归一化（消掉 ..、/ 与 \ 混写、相对段），再忽略大小写比较。
        /// 覆盖判断不能直接比原字符串：用户在「输出到」里填 C:\imgs\..\imgs 或 C:/imgs 时，
        /// 和文件对话框给出的规范路径不相等，"输出=输入" 的拦截就会漏掉。
        /// </summary>
        public static bool SamePath(string a, string b)
        {
            if (a == null || b == null)
            {
                return false;
            }
            return string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
        }

        private static string Normalize(string path)
        {
            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                // 含非法字符等无法归一化时退回原串，至少能比出完全相同的情况
                return path;
            }
        }
    }
}
