using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace CollationModifier.Collections
{
    public class ObservableRangeCollection<T> : ObservableCollection<T>
    {
        public ObservableRangeCollection() : base() { }

        public ObservableRangeCollection(IEnumerable<T> collection) : base(collection) { }

        public void ReplaceRange(IEnumerable<T> collection)
        {
            if (collection == null)
                throw new ArgumentNullException(nameof(collection));

            CheckReentrancy();

            if (ReferenceEquals(this, collection) || ReferenceEquals(Items, collection))
            {
                return;
            }

            Items.Clear();

            if (Items is List<T> itemsList)
            {
                if (collection is ICollection<T> sizedCollection)
                {
                    int count = sizedCollection.Count;
                    if (count > 0)
                    {
                        if (itemsList.Capacity < count)
                        {
                            itemsList.Capacity = count;
                        }
                        itemsList.AddRange(sizedCollection);
                    }
                }
                else if (collection is IReadOnlyCollection<T> readOnlyCollection)
                {
                    int count = readOnlyCollection.Count;
                    if (count > 0)
                    {
                        if (itemsList.Capacity < count)
                        {
                            itemsList.Capacity = count;
                        }
                        itemsList.AddRange(collection);
                    }
                }
                else
                {
                    itemsList.AddRange(collection);
                }
            }
            else
            {
                foreach (var item in collection)
                {
                    Items.Add(item);
                }
            }

            OnPropertyChanged(new PropertyChangedEventArgs("Count"));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
