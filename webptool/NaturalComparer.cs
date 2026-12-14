namespace webptool
{
    /// <summary>
    /// 文件名自然排序：连续数字按数值比较（BG1_00002 &lt; BG1_00010），其余字符忽略大小写。
    ///
    /// 不把各段数字拼成一个整数，所以既不会因 int 溢出失效，也不会因补零位数不同而乱序；
    /// 全程不抛异常，排序结果确定。
    /// </summary>
    public static class NaturalComparer
    {
        public static int Compare(string a, string b)
        {
            if (ReferenceEquals(a, b))
            {
                return 0;
            }
            if (a == null)
            {
                return -1;
            }
            if (b == null)
            {
                return 1;
            }

            int i = 0;
            int j = 0;

            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int startA = i;
                    int startB = j;
                    while (i < a.Length && char.IsDigit(a[i]))
                    {
                        i++;
                    }
                    while (j < b.Length && char.IsDigit(b[j]))
                    {
                        j++;
                    }

                    // 去掉前导零后，长度不同则长的更大（"10" > "9"）
                    string na = a.Substring(startA, i - startA).TrimStart('0');
                    string nb = b.Substring(startB, j - startB).TrimStart('0');

                    if (na.Length != nb.Length)
                    {
                        return na.Length - nb.Length;
                    }

                    int cmp = string.CompareOrdinal(na, nb);
                    if (cmp != 0)
                    {
                        return cmp;
                    }
                }
                else
                {
                    // 不区分大小写，和资源管理器的排序习惯保持一致
                    char ca = char.ToUpperInvariant(a[i]);
                    char cb = char.ToUpperInvariant(b[j]);
                    if (ca != cb)
                    {
                        return ca.CompareTo(cb);
                    }

                    i++;
                    j++;
                }
            }

            return (a.Length - i) - (b.Length - j);
        }
    }
}
