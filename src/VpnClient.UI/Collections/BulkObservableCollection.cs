using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace VpnClient.UI.Collections;

/// <summary>
/// Observable collection that replaces its whole content with a single reset notification.
/// Large server lists then trigger one UI refresh instead of thousands of incremental updates.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        Items.Clear();
        foreach (var item in items)
        {
            Items.Add(item);
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }
}
