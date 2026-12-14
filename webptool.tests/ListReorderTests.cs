using Xunit;

namespace webptool.tests
{
    /// <summary>
    /// 拖拽排序的目标下标换算。列表 4 项时：
    /// 边界 0 = 插到第 0 项之前（最前），边界 4 = 插到最后一项之后（末尾）。
    /// </summary>
    public class ListReorderTests
    {
        [Fact]
        public void 拖到后面_边界要前移一位()
        {
            // [A,B,C,D] 把 A(0) 插到边界 2（C 之前）→ 期望落到下标 1 → [B,A,C,D]
            Assert.Equal(1, ListReorder.ComputeTargetIndex(from: 0, boundaryIndex: 2, count: 4));
        }

        [Fact]
        public void 拖到前面_不需要调整()
        {
            // 把 D(3) 插到边界 1（B 之前）→ 期望落到下标 1 → [A,D,B,C]
            Assert.Equal(1, ListReorder.ComputeTargetIndex(from: 3, boundaryIndex: 1, count: 4));
        }

        [Fact]
        public void 拖到自身位置_目标等于原位()
        {
            Assert.Equal(0, ListReorder.ComputeTargetIndex(from: 0, boundaryIndex: 0, count: 4));
        }

        [Fact]
        public void 放在自己后面一格_等于没动()
        {
            // 边界 1 表示"插到 B 之前"，对 A 来说就是原地不动
            Assert.Equal(0, ListReorder.ComputeTargetIndex(from: 0, boundaryIndex: 1, count: 4));
        }

        [Fact]
        public void 拖到末尾()
        {
            // 边界 4（最后一项之后）→ 移出自己后剩 3 项，插到 3 → 末尾
            Assert.Equal(3, ListReorder.ComputeTargetIndex(from: 0, boundaryIndex: 4, count: 4));
        }

        [Fact]
        public void 边界越界会被夹到合法范围()
        {
            Assert.Equal(3, ListReorder.ComputeTargetIndex(from: 2, boundaryIndex: 99, count: 4));
            Assert.Equal(0, ListReorder.ComputeTargetIndex(from: 2, boundaryIndex: -5, count: 4));
        }

        [Fact]
        public void 只有一项或下标非法时保持原样()
        {
            Assert.Equal(0, ListReorder.ComputeTargetIndex(from: 0, boundaryIndex: 1, count: 1));
            Assert.Equal(-1, ListReorder.ComputeTargetIndex(from: -1, boundaryIndex: 2, count: 4));
            Assert.Equal(9, ListReorder.ComputeTargetIndex(from: 9, boundaryIndex: 2, count: 4));
        }
    }
}
