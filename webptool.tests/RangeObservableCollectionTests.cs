using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using Xunit;

namespace webptool.tests
{
    /// <summary>
    /// 批量替换的通知语义：整批替换必须只发一次 Reset，
    /// 否则绑定控件会逐条重建（列表闪烁、滚动位置丢失）。
    /// </summary>
    public class RangeObservableCollectionTests
    {
        [Fact]
        public void ReplaceAll_只发一次Reset且顺序按传入()
        {
            RangeObservableCollection<string> collection = new RangeObservableCollection<string>();
            List<NotifyCollectionChangedAction> actions = new List<NotifyCollectionChangedAction>();
            collection.CollectionChanged += (s, e) => actions.Add(e.Action);

            collection.ReplaceAll(new[] { "b", "a", "c" });

            Assert.Single(actions);
            Assert.Equal(NotifyCollectionChangedAction.Reset, actions[0]);
            Assert.Equal(new[] { "b", "a", "c" }, collection);
        }

        [Fact]
        public void ReplaceAll_替换已有内容()
        {
            RangeObservableCollection<int> collection = new RangeObservableCollection<int> { 1, 2 };

            collection.ReplaceAll(new[] { 9 });

            Assert.Single(collection);
            Assert.Equal(9, collection[0]);
        }

        [Fact]
        public void ReplaceAll_空序列等于清空()
        {
            RangeObservableCollection<string> collection = new RangeObservableCollection<string> { "x" };

            collection.ReplaceAll(new string[0]);

            Assert.Empty(collection);
        }

        [Fact]
        public void ReplaceAll_同时通知Count和Item索引器变化()
        {
            RangeObservableCollection<string> collection = new RangeObservableCollection<string>();
            List<string> properties = new List<string>();
            ((INotifyPropertyChanged)collection).PropertyChanged += (s, e) => properties.Add(e.PropertyName);

            collection.ReplaceAll(new[] { "a", "b" });

            Assert.Contains("Count", properties);
            Assert.Contains("Item[]", properties);
        }
    }
}
