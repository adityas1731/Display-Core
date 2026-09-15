using System.Collections.ObjectModel;
using DisplayCore.Application.Presentation;

namespace DisplayCore.Platform.Windows.Tests;

[TestClass]
public sealed class RetainedCollectionTests
{
    [TestMethod]
    public void Equivalent_refreshes_do_not_detach_any_visual()
    {
        var first = new object();
        var second = new object();
        var items = new ObservableCollection<object> { first, second };
        var changes = 0;
        items.CollectionChanged += (_, _) => changes++;
        for (var frame = 0; frame < 120; frame++)
            RetainedCollection.Synchronize(items, new[] { first, second });
        Assert.AreEqual(0, changes);
        Assert.AreSame(first, items[0]);
        Assert.AreSame(second, items[1]);
    }

    [TestMethod]
    public void Adding_and_removing_one_item_retains_the_other_visuals()
    {
        var first = new object();
        var second = new object();
        var added = new object();
        var items = new ObservableCollection<object> { first, second };
        var removed = new List<object>();
        items.CollectionChanged += (_, args) =>
        {
            if (args.OldItems is not null) removed.AddRange(args.OldItems.Cast<object>());
        };
        RetainedCollection.Synchronize(items, new[] { first, added, second });
        Assert.AreEqual(0, removed.Count);
        RetainedCollection.Synchronize(items, new[] { added, second });
        CollectionAssert.AreEqual(new[] { first }, removed);
        CollectionAssert.AreEqual(new[] { added, second }, items);
    }

    [TestMethod]
    public void Reordering_keeps_the_same_instances_and_removes_deleted_items()
    {
        var first = new object();
        var second = new object();
        var third = new object();
        var items = new List<object> { first, second, third };
        RetainedCollection.Synchronize(items, new[] { third, first });
        CollectionAssert.AreEqual(new[] { third, first }, items);
        RetainedCollection.Synchronize(items, Array.Empty<object>());
        Assert.AreEqual(0, items.Count);
    }
}
