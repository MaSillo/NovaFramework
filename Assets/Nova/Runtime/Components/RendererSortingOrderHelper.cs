using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Components
{
    /// <summary>Collects child renderers and applies recorded or sequential sorting layers and orders.</summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Nova/Rendering/Renderer Sorting Order Helper")]
    public sealed class RendererSortingOrderHelper : MonoBehaviour
    {
        [Serializable]
        public sealed class SortingOrderEntry
        {
            [SerializeField] private Renderer _renderer;
            [SerializeField] private int _sortingLayerId;
            [SerializeField] private int _sortingOrder;

            public Renderer Renderer => _renderer;
            public int SortingLayerId
            {
                get => _sortingLayerId;
                set => _sortingLayerId = value;
            }
            public int SortingOrder
            {
                get => _sortingOrder;
                set => _sortingOrder = value;
            }

            public SortingOrderEntry() { }

            public SortingOrderEntry(Renderer renderer)
            {
                _renderer = renderer;
                _sortingLayerId = renderer != null ? renderer.sortingLayerID : 0;
                _sortingOrder = renderer != null ? renderer.sortingOrder : 0;
            }
        }

        [SerializeField] private List<SortingOrderEntry> _entries = new List<SortingOrderEntry>();
        [SerializeField] private Renderer _selectedRenderer;
        [SerializeField] private int _selectedSortingLayerId;
        [SerializeField] private int _selectedOrder;
        [SerializeField] private int _sequenceSortingLayerId;
        [SerializeField] private int _sequenceOrder = 200;

        public IReadOnlyList<SortingOrderEntry> Entries => _entries;
        public Renderer SelectedRenderer
        {
            get => _selectedRenderer;
            set => _selectedRenderer = value;
        }
        public int SelectedOrder
        {
            get => _selectedOrder;
            set => _selectedOrder = value;
        }
        public int SelectedSortingLayerId
        {
            get => _selectedSortingLayerId;
            set => _selectedSortingLayerId = value;
        }
        public int SequenceSortingLayerId
        {
            get => _sequenceSortingLayerId;
            set => _sequenceSortingLayerId = value;
        }
        public int SequenceOrder
        {
            get => _sequenceOrder;
            set => _sequenceOrder = value;
        }

        /// <summary>Copies the current sorting order from the selected Renderer.</summary>
        public bool SyncSelectedOrder()
        {
            if (_selectedRenderer == null)
                return false;

            _selectedOrder = _selectedRenderer.sortingOrder;
            return true;
        }

        /// <summary>Copies the selected Renderer sorting layer to the Inspector field.</summary>
        public bool SyncSelectedSortingLayer()
        {
            if (_selectedRenderer == null) return false;
            _selectedSortingLayerId = _selectedRenderer.sortingLayerID;
            return true;
        }

        /// <summary>Applies the selected sorting order to its Renderer.</summary>
        public bool ApplySelectedOrder()
        {
            if (_selectedRenderer == null)
                return false;

            _selectedRenderer.sortingOrder = _selectedOrder;
            return true;
        }

        /// <summary>Applies the selected sorting layer to its Renderer.</summary>
        public bool ApplySelectedSortingLayer()
        {
            if (_selectedRenderer == null) return false;
            _selectedRenderer.sortingLayerID = _selectedSortingLayerId;
            return true;
        }

        /// <summary>Refreshes the recorded entries from this GameObject and all descendants.</summary>
        public void CollectChildRenderers()
        {
            if (_entries == null)
                _entries = new List<SortingOrderEntry>();

            _entries.Clear();
            var renderers = GetChildRenderers(includeInactive: true);
            for (var i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (renderer != null)
                    _entries.Add(new SortingOrderEntry(renderer));
            }
        }

        /// <summary>Applies a recorded entry to its Renderer.</summary>
        public bool ApplyEntry(int index)
        {
            if (_entries == null || index < 0 || index >= _entries.Count)
                return false;

            var entry = _entries[index];
            if (entry == null || entry.Renderer == null)
                return false;

            entry.Renderer.sortingOrder = entry.SortingOrder;
            entry.Renderer.sortingLayerID = entry.SortingLayerId;
            return true;
        }

        /// <summary>Applies a sorting layer and order to every child Renderer, including inactive children.</summary>
        public void ApplySequenceSortingToChildren()
        {
            var renderers = GetChildRenderers(includeInactive: true);
            for (var i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] == null) continue;
                renderers[i].sortingLayerID = _sequenceSortingLayerId;
                renderers[i].sortingOrder = _sequenceOrder;
            }
        }

        /// <summary>Sets the configured sorting order on every child Renderer, including inactive children.</summary>
        public void ApplySequenceOrderToChildren()
        {
            var renderers = GetChildRenderers(includeInactive: true);
            for (var i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null)
                    renderers[i].sortingOrder = _sequenceOrder;
            }
        }

        /// <summary>Returns child Renderers in Unity hierarchy order, including this GameObject's Renderers.</summary>
        public Renderer[] GetChildRenderers(bool includeInactive = true)
        {
            return GetComponentsInChildren<Renderer>(includeInactive);
        }
    }
}
