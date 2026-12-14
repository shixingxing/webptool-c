using Xunit;

namespace webptool.tests
{
    /// <summary>
    /// 文件名自然排序。这段逻辑历史上出过"把各段数字拼成一个整数"的 bug，
    /// 用测试把几个关键性质固定下来。
    /// </summary>
    public class NaturalComparerTests
    {
        [Theory]
        [InlineData("BG1_00002.png", "BG1_00010.png")]   // 补零位数相同，按数值
        [InlineData("f9.png", "f10.png")]                // 位数不同
        [InlineData("bg1_2.png", "BG1_10.png")]          // 大小写混用 + 数值
        [InlineData("x2_y3.png", "x2_y10.png")]          // 多段数字
        [InlineData("shot.1.png", "shot.10.png")]
        public void 数字段按数值升序(string smaller, string bigger)
        {
            Assert.True(NaturalComparer.Compare(smaller, bigger) < 0, smaller + " 应排在 " + bigger + " 前");
            Assert.True(NaturalComparer.Compare(bigger, smaller) > 0);
        }

        [Theory]
        [InlineData("a.png", "A.png")]
        [InlineData("0.png", "00.png")]                  // 前导零不影响数值相等
        [InlineData("same.png", "same.png")]
        public void 等价的名字返回零(string a, string b)
        {
            Assert.Equal(0, NaturalComparer.Compare(a, b));
        }

        [Fact]
        public void 前缀相同时短名在前()
        {
            Assert.True(NaturalComparer.Compare("abc", "abcd") < 0);
        }

        [Fact]
        public void 空字符串排在最前()
        {
            Assert.True(NaturalComparer.Compare(string.Empty, "x") < 0);
        }

        [Fact]
        public void null安全()
        {
            Assert.Equal(0, NaturalComparer.Compare(null, null));
            Assert.True(NaturalComparer.Compare(null, "a") < 0);
            Assert.True(NaturalComparer.Compare("a", null) > 0);
        }

        [Fact]
        public void 超长数字段不会溢出()
        {
            // 旧实现 int.Parse("123456789012345") 会抛异常并让整列排序退化成原序
            int cmp = NaturalComparer.Compare("f123456789012345.png", "f123456789012346.png");

            Assert.True(cmp < 0);
        }
    }
}
