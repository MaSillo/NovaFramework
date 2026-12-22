using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// Fixed-size virtualized ScrollRect list. Add this component to a GameObject
    /// with a ScrollRect, assign its content and item template, then call SetCount
    /// and provide OnBindItem from the owning UI controller.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ScrollRect))]
    public sealed class VirtualList : MonoBehaviour
    {
        public enum ScrollOrientation
        {
            Vertical,
            Horizontal,
        }

        [SerializeField, Tooltip("ScrollRect on this GameObject. If empty, the component is found automatically.")]
        private ScrollRect _scroll;

        [SerializeField, Tooltip("Viewport used to calculate the visible range. Defaults to ScrollRect.viewport.")]
        private RectTransform _viewport;

        [SerializeField, Tooltip("ScrollRect content. Defaults to ScrollRect.content.")]
        private RectTransform _content;

        [SerializeField, Tooltip("Prefab or scene object cloned for each visible item. A scene object under Content is hidden at runtime.")]
        private GameObject _template;

        [SerializeField]
        private ScrollOrientation _orientation = ScrollOrientation.Vertical;

        [SerializeField, Min(1f), Tooltip("Fixed item height for vertical lists or width for horizontal lists.")]
        private float _itemSize = 120f;

        [SerializeField, Min(0f)]
        private float _spacing;

        [SerializeField, Min(0)]
        private int _buffer = 2;

        [SerializeField, Min(0f), Tooltip("Quiet time after the last ScrollRect update before ScrollEnded is raised.")]
        private float _scrollEndDelay = 0.1f;

        private readonly List<GameObject> _pool = new List<GameObject>();
        private readonly Dictionary<int, GameObject> _active = new Dictionary<int, GameObject>();
        private readonly List<int> _scratchIndices = new List<int>();
        private readonly Dictionary<GameObject, ItemEventBinding> _itemEventBindings = new Dictionary<GameObject, ItemEventBinding>();

        private int _count;
        private int _selectedIndex = -1;
        private int _lastReportedVisibleFirst = int.MinValue;
        private int _lastReportedVisibleLast = int.MinValue;
        private bool _initialized;
        private bool _isBindingItem;
        private bool _isScrolling;
        private float _lastScrollChangeTime;
        private GameObject _hiddenTemplate;
        private bool _hiddenTemplateWasActive;
        private float _lastViewportSize = float.NaN;
        private ScrollRect _boundScroll;
        private RectTransform _boundViewport;
        private RectTransform _boundContent;
        private GameObject _boundTemplate;
        private ScrollOrientation _boundOrientation;
        private float _boundItemSize;
        private float _boundSpacing;
        private int _boundBuffer;

        private sealed class ItemEventBinding
        {
            public Button Button;
            public Toggle Toggle;
            public UnityAction Click;
            public UnityAction<bool> ToggleChanged;
        }

        /// <summary>Bind data to an item. Index values are zero-based.</summary>
        public Action<GameObject, int> OnBindItem;

        /// <summary>Optional cleanup hook called immediately before an item is pooled.</summary>
        public Action<GameObject> OnUnbindItem;

        /// <summary>Raised when the first or last actually visible data index changes. Empty ranges are reported as -1, -1.</summary>
        public event Action<int, int> VisibleRangeChanged;

        /// <summary>Raised whenever the selected data index changes. -1 means no selection.</summary>
        public event Action<int, int> SelectionChanged;

        /// <summary>Raised when an active item's Button or Toggle is clicked.</summary>
        public event Action<int> ItemClicked;

        /// <summary>Raised on the first ScrollRect value change in a scrolling gesture.</summary>
        public event Action<Vector2> ScrollStarted;

        /// <summary>Raised after the ScrollRect value has remained quiet for Scroll End Delay seconds.</summary>
        public event Action<Vector2> ScrollEnded;

        public int Count => _count;
        public int SelectedIndex => _selectedIndex;
        public bool IsScrolling => _isScrolling;
        public int ActiveCount => _active.Count;
        public int InstantiatedCount => _pool.Count + _active.Count;
        public bool IsInitialized => _initialized;
        public ScrollRect Scroll => _scroll;
        public RectTransform Content => _content;
        public ScrollOrientation Orientation => _orientation;

        /// <summary>
        /// Create a complete ScrollRect hierarchy for code-first callers. Inspector-mounted
        /// lists should instead assign the ScrollRect fields and call SetCount.
        /// </summary>
        public static VirtualList Create(Transform parent, GameObject template, float itemHeight = 120f, float spacing = 8f)
        {
            var root = new GameObject("VirtualList", typeof(RectTransform));
            root.transform.SetParent(parent, false);

            var rootRt = root.GetComponent<RectTransform>();
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;

            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
            viewportGo.transform.SetParent(root.transform, false);
            var viewport = viewportGo.GetComponent<RectTransform>();
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = Vector2.zero;
            viewport.offsetMax = Vector2.zero;
            viewportGo.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.004f);

            var contentGo = new GameObject("Content", typeof(RectTransform));
            contentGo.transform.SetParent(viewportGo.transform, false);
            var content = contentGo.GetComponent<RectTransform>();
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.offsetMin = Vector2.zero;
            content.offsetMax = Vector2.zero;

            var list = root.AddComponent<VirtualList>();
            var scroll = root.GetComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            list.Initialize(scroll, template, ScrollOrientation.Vertical, itemHeight, spacing, 2);
            return list;
        }

        private void Awake()
        {
            TryInitializeSerializedReferences();
        }

        private void OnEnable()
        {
            TryInitializeSerializedReferences();
        }

        private void OnDisable()
        {
            if (_scroll != null)
                _scroll.onValueChanged.RemoveListener(HandleScrollValueChanged);
            EndScrolling();
        }

        private void OnDestroy()
        {
            if (_scroll != null)
                _scroll.onValueChanged.RemoveListener(HandleScrollValueChanged);
            ClearGeneratedItems();
            RestoreHiddenTemplate();
            VisibleRangeChanged = null;
            SelectionChanged = null;
            ItemClicked = null;
            ScrollStarted = null;
            ScrollEnded = null;
            OnBindItem = null;
            OnUnbindItem = null;
        }

        private void OnValidate()
        {
            _itemSize = Mathf.Max(1f, _itemSize);
            _spacing = Mathf.Max(0f, _spacing);
            _buffer = Mathf.Max(0, _buffer);
            _scrollEndDelay = Mathf.Max(0f, _scrollEndDelay);
        }

        private void LateUpdate()
        {
            if (!_initialized)
                return;

            var viewportSize = GetViewportSize();
            if (!Mathf.Approximately(viewportSize, _lastViewportSize))
            {
                _lastViewportSize = viewportSize;
                ApplyContentSize();
                UpdateVisible();
                ReportVisibleRangeIfChanged();
            }

            if (_isScrolling && Time.unscaledTime - _lastScrollChangeTime >= _scrollEndDelay)
                EndScrolling();
        }

        /// <summary>Set references and initialize a mounted or dynamically created list.</summary>
        public bool Initialize(
            ScrollRect scroll,
            GameObject template,
            ScrollOrientation orientation = ScrollOrientation.Vertical,
            float itemSize = 120f,
            float spacing = 0f,
            int buffer = 2)
        {
            if (_scroll != null)
                _scroll.onValueChanged.RemoveListener(HandleScrollValueChanged);

            var resolvedViewport = _viewport != null
                ? _viewport
                : scroll != null && scroll.viewport != null
                    ? scroll.viewport
                    : scroll != null ? scroll.transform as RectTransform : null;
            var resolvedContent = _content != null ? _content : scroll != null ? scroll.content : null;
            var normalizedItemSize = Mathf.Max(1f, itemSize);
            var normalizedSpacing = Mathf.Max(0f, spacing);
            var normalizedBuffer = Mathf.Max(0, buffer);
            var sameSetup = _initialized && _boundScroll == scroll && _boundViewport == resolvedViewport &&
                            _boundContent == resolvedContent && _boundTemplate == template && _boundOrientation == orientation &&
                            Mathf.Approximately(_boundItemSize, normalizedItemSize) &&
                            Mathf.Approximately(_boundSpacing, normalizedSpacing) && _boundBuffer == normalizedBuffer;

            if (!sameSetup)
            {
                ClearGeneratedItems();
                if (_hiddenTemplate != template || _content != resolvedContent)
                    RestoreHiddenTemplate();
            }

            _scroll = scroll;
            _template = template;
            _orientation = orientation;
            _itemSize = normalizedItemSize;
            _spacing = normalizedSpacing;
            _buffer = normalizedBuffer;
            _viewport = resolvedViewport;
            _content = resolvedContent;

            _initialized = _scroll != null && _viewport != null && _content != null;
            if (!_initialized)
                return false;

            if (_template != null && _template.GetComponent<RectTransform>() == null)
            {
                Debug.LogError($"VirtualList item template '{_template.name}' is missing a RectTransform.", _template);
                _initialized = false;
                return false;
            }

            _scroll.viewport = _viewport;
            _scroll.content = _content;

            _scroll.horizontal = _orientation == ScrollOrientation.Horizontal;
            _scroll.vertical = _orientation == ScrollOrientation.Vertical;
            _scroll.onValueChanged.RemoveListener(HandleScrollValueChanged);
            _scroll.onValueChanged.AddListener(HandleScrollValueChanged);

            HideSceneTemplateIfNeeded();

            ApplyContentSize();
            UpdateVisible();
            ReportVisibleRangeIfChanged();
            _lastViewportSize = GetViewportSize();
            _boundScroll = _scroll;
            _boundViewport = _viewport;
            _boundContent = _content;
            _boundTemplate = _template;
            _boundOrientation = _orientation;
            _boundItemSize = _itemSize;
            _boundSpacing = _spacing;
            _boundBuffer = _buffer;
            return true;
        }

        /// <summary>Set the number of data items. Item indices are zero-based.</summary>
        public void SetCount(int count)
        {
            _count = Mathf.Max(0, count);
            if (_selectedIndex >= _count)
                SetSelectedIndex(-1);
            ApplyContentSize();
            UpdateVisible();
            ReportVisibleRangeIfChanged();
        }

        /// <summary>Rebind every currently active item, then reconcile the visible range.</summary>
        public void Refresh()
        {
            _scratchIndices.Clear();
            foreach (var pair in _active)
                _scratchIndices.Add(pair.Key);

            for (var i = 0; i < _scratchIndices.Count; i++)
            {
                var index = _scratchIndices[i];
                GameObject item;
                if (_active.TryGetValue(index, out item))
                    BindItem(item, index);
            }

            UpdateVisible();
        }

        /// <summary>Scroll to the beginning of the list.</summary>
        public void ScrollToTop()
        {
            if (_scroll == null) return;
            if (_orientation == ScrollOrientation.Vertical)
                _scroll.verticalNormalizedPosition = 1f;
            else
                _scroll.horizontalNormalizedPosition = 0f;
            UpdateVisible();
            ReportVisibleRangeIfChanged();
        }

        /// <summary>Scroll so the requested zero-based item is at the start of the viewport when possible.</summary>
        public bool ScrollToIndex(int index)
        {
            if (!_initialized || _count == 0 || index < 0 || index >= _count)
                return false;

            ApplyContentSize();
            var position = _content.anchoredPosition;
            var targetOffset = index * (_itemSize + _spacing);
            var viewportSize = GetViewportSize();
            var contentSize = GetContentLength();
            targetOffset = Mathf.Clamp(targetOffset, 0f, Mathf.Max(0f, contentSize - viewportSize));

            if (_orientation == ScrollOrientation.Vertical)
                position.y = targetOffset;
            else
                position.x = -targetOffset;

            _content.anchoredPosition = position;
            UpdateVisible();
            ReportVisibleRangeIfChanged();
            return true;
        }

        /// <summary>Select an item by zero-based index, or pass -1 to clear selection.</summary>
        public bool SetSelectedIndex(int index)
        {
            if (index < -1 || index >= _count)
                return false;
            if (_selectedIndex == index)
                return true;

            var oldIndex = _selectedIndex;
            _selectedIndex = index;
            GameObject oldItem;
            if (_active.TryGetValue(oldIndex, out oldItem))
                ApplySelectionToItem(oldItem, false);
            GameObject newItem;
            if (_active.TryGetValue(_selectedIndex, out newItem))
                ApplySelectionToItem(newItem, true);
            SelectionChanged?.Invoke(oldIndex, _selectedIndex);
            return true;
        }

        /// <summary>Return the selected item when it is active in the viewport.</summary>
        public GameObject GetSelectedItem()
        {
            return GetActiveItem(_selectedIndex);
        }

        /// <summary>Return the actually visible data range, excluding buffer items.</summary>
        public bool TryGetVisibleRange(out int firstIndex, out int lastIndex)
        {
            firstIndex = -1;
            lastIndex = -1;
            if (!_initialized || _count == 0)
                return false;

            var viewportSize = GetViewportSize();
            if (viewportSize <= 0f)
                return false;

            var offset = GetScrollOffset();
            var step = _itemSize + _spacing;
            var viewportEnd = offset + viewportSize;
            var firstCandidate = Mathf.FloorToInt((offset - _itemSize) / step) + 1;
            var lastCandidate = Mathf.CeilToInt(viewportEnd / step) - 1;
            firstIndex = Mathf.Max(0, firstCandidate);
            lastIndex = Mathf.Min(_count - 1, lastCandidate);
            if (firstIndex > lastIndex)
            {
                firstIndex = -1;
                lastIndex = -1;
                return false;
            }
            return true;
        }

        /// <summary>Get an active item by its zero-based data index. Returns null outside the active range.</summary>
        public GameObject GetActiveItem(int index)
        {
            GameObject item;
            return _active.TryGetValue(index, out item) ? item : null;
        }

        /// <summary>Debug summary, also useful in tests and MCP-driven validation.</summary>
        public string Describe()
        {
            return $"count={_count} instantiated={InstantiatedCount} active={_active.Count} pooled={_pool.Count} orientation={_orientation}";
        }

        private void TryInitializeSerializedReferences()
        {
            if (_scroll == null)
                _scroll = GetComponent<ScrollRect>();
            if (_scroll != null)
            {
                if (_viewport == null)
                    _viewport = _scroll.viewport != null ? _scroll.viewport : _scroll.transform as RectTransform;
                if (_content == null)
                    _content = _scroll.content;
            }

            if (_scroll != null && _viewport != null && _content != null)
                Initialize(_scroll, _template, _orientation, _itemSize, _spacing, _buffer);
        }

        private void HandleScrollValueChanged(Vector2 normalizedPosition)
        {
            if (!_isScrolling)
            {
                _isScrolling = true;
                ScrollStarted?.Invoke(normalizedPosition);
            }
            _lastScrollChangeTime = Time.unscaledTime;
            UpdateVisible();
            ReportVisibleRangeIfChanged();
        }

        private void EndScrolling()
        {
            if (!_isScrolling)
                return;
            _isScrolling = false;
            ScrollEnded?.Invoke(_scroll != null ? _scroll.normalizedPosition : Vector2.zero);
        }

        private void HideSceneTemplateIfNeeded()
        {
            if (_template == null || _template.transform.parent != _content || _hiddenTemplate == _template)
                return;

            _hiddenTemplate = _template;
            _hiddenTemplateWasActive = _template.activeSelf;
            _template.SetActive(false);
        }

        private void RestoreHiddenTemplate()
        {
            if (_hiddenTemplate != null)
                _hiddenTemplate.SetActive(_hiddenTemplateWasActive);
            _hiddenTemplate = null;
        }

        private void ClearGeneratedItems()
        {
            foreach (var pair in _active)
            {
                UnsubscribeItemEvents(pair.Value);
                OnUnbindItem?.Invoke(pair.Value);
                DestroyGeneratedObject(pair.Value);
            }
            _active.Clear();

            for (var i = 0; i < _pool.Count; i++)
            {
                UnsubscribeItemEvents(_pool[i]);
                DestroyGeneratedObject(_pool[i]);
            }
            _pool.Clear();
            _itemEventBindings.Clear();
            _scratchIndices.Clear();
        }

        private static void DestroyGeneratedObject(GameObject item)
        {
            if (item == null)
                return;
            if (Application.isPlaying)
                Destroy(item);
            else
                DestroyImmediate(item);
        }

        private void SubscribeItemEvents(GameObject item, int index)
        {
            UnsubscribeItemEvents(item);
            var binding = new ItemEventBinding
            {
                Button = item.GetComponent<Button>(),
                Toggle = item.GetComponent<Toggle>()
            };
            binding.Click = () => HandleItemClicked(index);
            binding.ToggleChanged = isOn =>
            {
                if (!_isBindingItem && isOn)
                    HandleItemClicked(index);
            };
            if (binding.Button != null)
                binding.Button.onClick.AddListener(binding.Click);
            if (binding.Toggle != null)
                binding.Toggle.onValueChanged.AddListener(binding.ToggleChanged);
            _itemEventBindings[item] = binding;
        }

        private void UnsubscribeItemEvents(GameObject item)
        {
            ItemEventBinding binding;
            if (item == null || !_itemEventBindings.TryGetValue(item, out binding))
                return;
            if (binding.Button != null)
                binding.Button.onClick.RemoveListener(binding.Click);
            if (binding.Toggle != null)
                binding.Toggle.onValueChanged.RemoveListener(binding.ToggleChanged);
            _itemEventBindings.Remove(item);
        }

        private void ApplySelectionToItem(GameObject item, bool selected)
        {
            if (item == null)
                return;
            var toggle = item.GetComponent<Toggle>();
            if (toggle != null)
                toggle.SetIsOnWithoutNotify(selected);
        }

        private void HandleItemClicked(int index)
        {
            if (!SetSelectedIndex(index))
                return;
            ItemClicked?.Invoke(index);
        }

        private void BindItem(GameObject item, int index)
        {
            _isBindingItem = true;
            try
            {
                OnBindItem?.Invoke(item, index);
            }
            finally
            {
                _isBindingItem = false;
            }
            ApplySelectionToItem(item, index == _selectedIndex);
        }

        private void ApplyContentSize()
        {
            if (!_initialized || _content == null)
                return;

            var totalLength = _count == 0 ? 0f : _count * _itemSize + (_count - 1) * _spacing;
            var size = _content.sizeDelta;
            if (_orientation == ScrollOrientation.Vertical)
                size.y = totalLength;
            else
                size.x = totalLength;
            _content.sizeDelta = size;
        }

        private void UpdateVisible()
        {
            if (!_initialized || _content == null || _viewport == null)
                return;

            var step = _itemSize + _spacing;
            int visibleFirst;
            int visibleLast;
            var hasVisibleItems = TryGetVisibleRange(out visibleFirst, out visibleLast);
            var first = hasVisibleItems ? Mathf.Max(0, visibleFirst - _buffer) : 0;
            var last = hasVisibleItems ? Mathf.Min(_count - 1, visibleLast + _buffer) : -1;

            _scratchIndices.Clear();
            foreach (var pair in _active)
            {
                if (pair.Key < first || pair.Key > last)
                    _scratchIndices.Add(pair.Key);
            }
            for (var i = 0; i < _scratchIndices.Count; i++)
                Recycle(_scratchIndices[i]);

            for (var index = first; index <= last; index++)
            {
                if (_active.ContainsKey(index))
                    continue;

                var item = Rent();
                var itemRect = item.GetComponent<RectTransform>();
                if (itemRect == null)
                {
                    Debug.LogError($"VirtualList item '{item.name}' is missing a RectTransform.", item);
                    Destroy(item);
                    break;
                }

                ConfigureItemRect(itemRect, index, step);
                _active[index] = item;
                item.SetActive(true);
                BindItem(item, index);
                SubscribeItemEvents(item, index);
            }
        }

        private void ConfigureItemRect(RectTransform item, int index, float step)
        {
            if (_orientation == ScrollOrientation.Vertical)
            {
                item.anchorMin = new Vector2(0f, 1f);
                item.anchorMax = new Vector2(1f, 1f);
                item.pivot = new Vector2(0.5f, 1f);
                item.anchoredPosition = new Vector2(0f, -index * step);
                item.sizeDelta = new Vector2(item.sizeDelta.x, _itemSize);
            }
            else
            {
                item.anchorMin = new Vector2(0f, 0f);
                item.anchorMax = new Vector2(0f, 1f);
                item.pivot = new Vector2(0f, 0.5f);
                item.anchoredPosition = new Vector2(index * step, 0f);
                item.sizeDelta = new Vector2(_itemSize, item.sizeDelta.y);
            }
        }

        private GameObject Rent()
        {
            if (_pool.Count > 0)
            {
                var lastIndex = _pool.Count - 1;
                var item = _pool[lastIndex];
                _pool.RemoveAt(lastIndex);
                item.transform.SetParent(_content, false);
                return item;
            }

            if (_template != null)
            {
                var item = Instantiate(_template, _content);
                item.name = _template.name;
                return item;
            }

            var fallback = new GameObject("VirtualList Item", typeof(RectTransform));
            fallback.transform.SetParent(_content, false);
            var label = UIMessageBox.MakeText(fallback.transform, "Label", string.Empty,
                Vector2.zero, new Vector2(400f, 60f), 24, UIMessageBox.LoadFont(), TextAnchor.MiddleLeft);
            var labelRect = label.rectTransform;
            labelRect.anchorMin = new Vector2(0f, 0.5f);
            labelRect.anchorMax = new Vector2(1f, 0.5f);
            labelRect.offsetMin = new Vector2(20f, -30f);
            labelRect.offsetMax = new Vector2(-20f, 30f);
            return fallback;
        }

        private void Recycle(int index)
        {
            GameObject item;
            if (!_active.TryGetValue(index, out item))
                return;

            _active.Remove(index);
            UnsubscribeItemEvents(item);
            OnUnbindItem?.Invoke(item);
            item.SetActive(false);
            item.transform.SetParent(_content, false);
            _pool.Add(item);
        }

        private float GetViewportSize()
        {
            if (_viewport == null)
                return 0f;
            return _orientation == ScrollOrientation.Vertical ? _viewport.rect.height : _viewport.rect.width;
        }

        private float GetContentLength()
        {
            if (_content == null)
                return 0f;
            return _count == 0 ? 0f : _count * _itemSize + (_count - 1) * _spacing;
        }

        private float GetScrollOffset()
        {
            if (_content == null)
                return 0f;
            return Mathf.Max(0f, _orientation == ScrollOrientation.Vertical
                ? _content.anchoredPosition.y
                : -_content.anchoredPosition.x);
        }

        private void ReportVisibleRangeIfChanged()
        {
            int first;
            int last;
            if (!TryGetVisibleRange(out first, out last))
            {
                first = -1;
                last = -1;
            }

            if (first == _lastReportedVisibleFirst && last == _lastReportedVisibleLast)
                return;

            _lastReportedVisibleFirst = first;
            _lastReportedVisibleLast = last;
            VisibleRangeChanged?.Invoke(first, last);
        }
    }
}
