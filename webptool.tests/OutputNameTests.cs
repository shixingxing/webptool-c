using Xunit;

namespace webptool.tests
{
    /// <summary>输出文件名校验：非法字符、结尾空格/点、Windows 保留设备名。</summary>
    public class OutputNameTests
    {
        [Theory]
        [InlineData("output.webp")]
        [InlineData("我的动画.webp")]
        [InlineData("shot_01-final.webp")]
        [InlineData("a.b.c.webp")]
        public void 正常文件名通过(string name)
        {
            Assert.Null(OutputName.Validate(name));
        }

        [Theory]
        [InlineData("a<b.webp")]
        [InlineData("a|b.webp")]
        [InlineData("a?b.webp")]
        [InlineData("a*b.webp")]
        [InlineData("a:b.webp")]
        public void 非法字符被拒绝(string name)
        {
            Assert.NotNull(OutputName.Validate(name));
        }

        [Theory]
        [InlineData("CON.webp")]
        [InlineData("con.webp")]
        [InlineData("NUL.webp")]
        [InlineData("COM1.webp")]
        [InlineData("lpt9.webp")]
        [InlineData("CON .webp")]
        [InlineData("CON.txt.webp")]
        [InlineData("nul.tar.gz.webp")]
        public void 保留设备名被拒绝(string name)
        {
            string error = OutputName.Validate(name);

            Assert.NotNull(error);
            Assert.Contains("保留的设备名", error);
        }

        [Fact]
        public void 相似但不是保留名的放行()
        {
            Assert.Null(OutputName.Validate("CONSOLE.webp"));
            Assert.Null(OutputName.Validate("COM10.webp"));
            Assert.Null(OutputName.Validate("a.CON.webp"));
            Assert.Null(OutputName.Validate(".webp"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void 空名字被拒绝(string name)
        {
            Assert.NotNull(OutputName.Validate(name));
        }

        [Fact]
        public void 以点结尾被拒绝()
        {
            Assert.NotNull(OutputName.Validate("name."));
        }
    }
}
