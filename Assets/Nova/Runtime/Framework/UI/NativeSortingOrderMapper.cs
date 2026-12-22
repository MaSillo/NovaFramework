using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Nova.Framework.UI
{
    /// <summary>Strategy used to map logical UI order values into Unity's signed-short range.</summary>
    public enum NativeSortingOrderMappingMode
    {
        Identity = 0,
        Offset = 1,
        Dense = 2,
    }

    /// <summary>
    /// Immutable mapping from logical sorting values to values safe for Unity's native
    /// Canvas and SortingGroup sortingOrder properties.
    /// </summary>
    public sealed class NativeSortingOrderMap
    {
        private readonly IReadOnlyDictionary<int, int> _orders;

        internal NativeSortingOrderMap(Dictionary<int, int> orders,
            NativeSortingOrderMappingMode mode, long offset)
        {
            _orders = new ReadOnlyDictionary<int, int>(orders);
            Mode = mode;
            Offset = offset;
        }

        public NativeSortingOrderMappingMode Mode { get; }

        /// <summary>The uniform logical-to-native shift for Identity and Offset mappings.</summary>
        public long Offset { get; }

        public int UniqueValueCount => _orders.Count;

        public IReadOnlyDictionary<int, int> Orders => _orders;

        /// <summary>Returns the mapped value or throws when this logical value was not included.</summary>
        public int Map(int logicalOrder)
        {
            if (_orders.TryGetValue(logicalOrder, out var nativeOrder)) return nativeOrder;
            throw new KeyNotFoundException($"Logical sorting order {logicalOrder} is not present in this map.");
        }

        public bool TryMap(int logicalOrder, out int nativeOrder)
            => _orders.TryGetValue(logicalOrder, out nativeOrder);
    }

    /// <summary>
    /// Builds an order-preserving mapping from arbitrary logical integer values to Unity's
    /// signed-short sorting range. Duplicate inputs share one result. Distinct inputs always
    /// receive strictly increasing native values.
    /// </summary>
    public static class NativeSortingOrderMapper
    {
        public const int MinNativeOrder = short.MinValue;
        public const int MaxNativeOrder = short.MaxValue;
        public const int NativeOrderCapacity = MaxNativeOrder - MinNativeOrder + 1;

        public static NativeSortingOrderMap Create(IEnumerable<int> logicalOrders)
            => Create(logicalOrders, MinNativeOrder, MaxNativeOrder);

        /// <summary>
        /// Builds an order-preserving mapping inside a signed-short native range.
        /// The optional lower bound is useful when every window must render above
        /// the fixed UIRoot canvases.
        /// </summary>
        public static NativeSortingOrderMap Create(IEnumerable<int> logicalOrders,
            int minimumNativeOrder, int maximumNativeOrder)
        {
            if (logicalOrders == null) throw new ArgumentNullException(nameof(logicalOrders));
            if (minimumNativeOrder < MinNativeOrder || minimumNativeOrder > MaxNativeOrder)
                throw new ArgumentOutOfRangeException(nameof(minimumNativeOrder),
                    $"Native sorting order must be in [{MinNativeOrder}, {MaxNativeOrder}].");
            if (maximumNativeOrder < MinNativeOrder || maximumNativeOrder > MaxNativeOrder)
                throw new ArgumentOutOfRangeException(nameof(maximumNativeOrder),
                    $"Native sorting order must be in [{MinNativeOrder}, {MaxNativeOrder}].");
            if (minimumNativeOrder > maximumNativeOrder)
                throw new ArgumentException("Minimum native order cannot exceed maximum native order.");

            var uniqueOrders = new SortedSet<int>(logicalOrders);
            var nativeCapacity = maximumNativeOrder - minimumNativeOrder + 1;
            if (uniqueOrders.Count > nativeCapacity)
            {
                throw new InvalidOperationException(
                    $"Cannot map {uniqueOrders.Count} unique logical sorting orders. " +
                    $"The requested native range [{minimumNativeOrder}, {maximumNativeOrder}] " +
                    $"supports at most {nativeCapacity} distinct values.");
            }

            var result = new Dictionary<int, int>(uniqueOrders.Count);
            if (uniqueOrders.Count == 0)
                return new NativeSortingOrderMap(result, NativeSortingOrderMappingMode.Identity, 0L);

            var minimum = uniqueOrders.Min;
            var maximum = uniqueOrders.Max;

            // Preserve existing values exactly whenever every target is already native-safe.
            if (minimum >= minimumNativeOrder && maximum <= maximumNativeOrder)
            {
                foreach (var logicalOrder in uniqueOrders)
                    result.Add(logicalOrder, logicalOrder);

                return new NativeSortingOrderMap(result, NativeSortingOrderMappingMode.Identity, 0L);
            }

            var span = (long)maximum - minimum;
            if (span < nativeCapacity)
            {
                // Pick the valid uniform shift closest to zero. This keeps all relative
                // distances and changes already-safe values as little as possible.
                var minimumOffset = (long)minimumNativeOrder - minimum;
                var maximumOffset = (long)maximumNativeOrder - maximum;
                var offset = minimumOffset > 0L
                    ? minimumOffset
                    : maximumOffset < 0L
                        ? maximumOffset
                        : 0L;

                foreach (var logicalOrder in uniqueOrders)
                    result.Add(logicalOrder, (int)((long)logicalOrder + offset));

                return new NativeSortingOrderMap(result, NativeSortingOrderMappingMode.Offset, offset);
            }

            // The logical span cannot fit while preserving gaps. Compress only the unique
            // ordered values. Since the capacity check ran above, each result remains safe.
            var denseOrder = minimumNativeOrder;
            foreach (var logicalOrder in uniqueOrders)
                result.Add(logicalOrder, denseOrder++);

            return new NativeSortingOrderMap(result, NativeSortingOrderMappingMode.Dense, 0L);
        }
    }
}
