using System;
using System.Collections.Generic;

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
    }
}
