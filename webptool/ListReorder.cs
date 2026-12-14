namespace webptool
{
    /// <summary>
    /// 列表内部拖拽排序的下标换算。
    /// 单独抽出来是因为这里只有一个减法，却是最容易 off-by-one 的地方。
    /// </summary>
    public static class ListReorder
    {
        /// <summary>
        /// 计算拖拽最终要移动到的下标。
        /// </summary>
        /// <param name="from">被拖动项当前下标。</param>
        /// <param name="boundaryIndex">
        /// 松手位置的插入边界，取值 0..count，语义是"插到这一项之前"。
        /// 注意它是按**拖动项仍在列表里**的状态算出来的。
        /// </param>
        /// <param name="count">列表项数。</param>
        /// <returns>目标下标；不需要移动时返回 <paramref name="from"/>。</returns>
        public static int ComputeTargetIndex(int from, int boundaryIndex, int count)
        {
            if (count < 2 || from < 0 || from >= count)
            {
                return from;
            }

            int to = boundaryIndex;

            // 自己先被移出列表，边界在身后时要前移一位
            if (to > from)
            {
                to--;
            }

            if (to < 0)
            {
                to = 0;
            }
            if (to >= count)
            {
                to = count - 1;
            }

            return to;
        }
    }
}
