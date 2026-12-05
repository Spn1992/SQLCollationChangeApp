using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace CollationModifier.Collections
{
    public class ObservableRangeCollection<T> : ObservableCollection<T>
    {
        public const int DefaultMaxIncrementalRemovals = 512;

        private static readonly PropertyChangedEventArgs CountPropertyChangedArgs = new PropertyChangedEventArgs("Count");
        private static readonly PropertyChangedEventArgs IndexerPropertyChangedArgs = new PropertyChangedEventArgs("Item[]");
        private static readonly NotifyCollectionChangedEventArgs ResetCollectionChangedArgs =
            new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset);

        public ObservableRangeCollection() : base() { }

        public ObservableRangeCollection(IEnumerable<T> collection) : base(collection) { }

        public void ReplaceRange(IEnumerable<T> collection)
        {
            if (collection == null)
                throw new ArgumentNullException(nameof(collection));

            CheckReentrancy();

            if (Items is List<T> underlyingList)
            {
                underlyingList.Clear();
                underlyingList.AddRange(collection);
            }
            else
            {
                Items.Clear();
                if (collection is IList<T> list)
                {
                    int count = list.Count;
                    for (int i = 0; i < count; i++)
                    {
                        Items.Add(list[i]);
                    }
                }
                else if (collection is IReadOnlyList<T> readOnlyList)
                {
                    int count = readOnlyList.Count;
                    for (int i = 0; i < count; i++)
                    {
                        Items.Add(readOnlyList[i]);
                    }
                }
                else
                {
                    foreach (var item in collection)
                    {
                        Items.Add(item);
                    }
                }
            }

            OnPropertyChanged(CountPropertyChangedArgs);
            OnPropertyChanged(IndexerPropertyChangedArgs);
            OnCollectionChanged(ResetCollectionChangedArgs);
        }

        public void RemoveIndicesDescending(List<int> ascendingRemovalIndices)
        {
            if (ascendingRemovalIndices == null)
                throw new ArgumentNullException(nameof(ascendingRemovalIndices));

            for (int i = ascendingRemovalIndices.Count - 1; i >= 0; i--)
            {
                RemoveAt(ascendingRemovalIndices[i]);
            }
        }

        public void RemoveIndicesDescending(IReadOnlyList<int> ascendingRemovalIndices)
        {
            if (ascendingRemovalIndices == null)
                throw new ArgumentNullException(nameof(ascendingRemovalIndices));

            for (int i = ascendingRemovalIndices.Count - 1; i >= 0; i--)
            {
                RemoveAt(ascendingRemovalIndices[i]);
            }
        }

        public void SyncNarrowedOrReplace(
            IReadOnlyList<T> nextItems,
            int maxRemovals = DefaultMaxIncrementalRemovals)
        {
            if (nextItems == null)
                throw new ArgumentNullException(nameof(nextItems));

            int currentCount = Items.Count;
            int nextCount = nextItems.Count;
            if (nextCount > currentCount || currentCount - nextCount > maxRemovals)
            {
                ReplaceRange(nextItems);
                return;
            }

            var removalIndicesBuffer = new List<int>(currentCount - nextCount);
            SyncNarrowedOrReplace(nextItems, removalIndicesBuffer, maxRemovals);
        }

        public void SyncNarrowedOrReplace(
            IReadOnlyList<T> nextItems,
            List<int> removalIndicesBuffer,
            int maxRemovals = DefaultMaxIncrementalRemovals)
        {
            if (nextItems == null)
                throw new ArgumentNullException(nameof(nextItems));
            if (removalIndicesBuffer == null)
                throw new ArgumentNullException(nameof(removalIndicesBuffer));

            int currentCount = Items.Count;
            int nextCount = nextItems.Count;
            int expectedRemovals = currentCount - nextCount;

            if (expectedRemovals < 0 || expectedRemovals > maxRemovals)
            {
                ReplaceRange(nextItems);
                return;
            }

            removalIndicesBuffer.Clear();
            var comparer = EqualityComparer<T>.Default;
            int nextIndex = 0;

            for (int i = 0; i < currentCount; i++)
            {
                if (nextIndex < nextCount && comparer.Equals(Items[i], nextItems[nextIndex]))
                {
                    nextIndex++;
                }
                else
                {
                    if (removalIndicesBuffer.Count == expectedRemovals)
                    {
                        ReplaceRange(nextItems);
                        return;
                    }

                    removalIndicesBuffer.Add(i);
                }
            }

            if (removalIndicesBuffer.Count == 0)
            {
                return;
            }

            RemoveIndicesDescending(removalIndicesBuffer);
        }
    }
}
