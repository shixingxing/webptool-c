using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace webptool
{
    /// <summary>
    /// 支持整批替换的 ObservableCollection。
    ///
    /// 逐个 Add/Remove 会让绑定控件收到 N 次通知（列表闪烁、滚动位置丢失），
    /// Reset 只发一次通知，控件重建一次即可。
    /// </summary>
    public sealed class RangeObservableCollection<T> : ObservableCollection<T>
    {
        /// <summary>用新序列整体替换当前内容，只触发一次 Reset。</summary>
        public void ReplaceAll(IEnumerable<T> newItems)
        {
            List<T> snapshot = new List<T>(newItems);

            Items.Clear();
            foreach (T item in snapshot)
            {
                Items.Add(item);
            }

            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
