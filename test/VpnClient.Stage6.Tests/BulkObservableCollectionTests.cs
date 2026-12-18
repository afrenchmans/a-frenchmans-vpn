using System.Collections.Specialized;
using System.ComponentModel;
using VpnClient.UI.Collections;

namespace VpnClient.Stage6.Tests;

public sealed class BulkObservableCollectionTests
{
    [Fact]
    public void ReplaceAllPublishesSingleResetAndNotifiesCountAndIndexer()
    {
        var collection = new BulkObservableCollection<int> { 1, 2 };
        var collectionChanges = new List<NotifyCollectionChangedAction>();
        var propertyNames = new List<string?>();
        collection.CollectionChanged += (_, args) => collectionChanges.Add(args.Action);
        ((INotifyPropertyChanged)collection).PropertyChanged += (_, args) => propertyNames.Add(args.PropertyName);

        collection.ReplaceAll([3, 4, 5]);

        Assert.Equal([3, 4, 5], collection);
        Assert.Equal([NotifyCollectionChangedAction.Reset], collectionChanges);
        Assert.Contains(nameof(BulkObservableCollection<int>.Count), propertyNames);
        Assert.Contains("Item[]", propertyNames);
    }
}
