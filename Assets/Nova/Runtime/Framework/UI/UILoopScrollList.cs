using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Nova.Framework.UI
{
    /// <summary>
    /// Recycles a small set of fixed-size rows to display data as a continuously
    /// wrapping marquee. This is separate from VirtualList, which displays a
    /// finite range and supports scrolling to a data index.
    /// </summary>
    [DefaultExecutionOrder(100)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ScrollRect))]
    public sealed class UILoopScrollList : MonoBehaviour, IBeginDragHandler, IEndDragHandler
    {
        public enum ScrollOrientation
        {
            Vertical,
            Horizontal,
        }

        [SerializeField]
        private ScrollRect _scroll;

        [SerializeField]
        private RectTransform _viewport;

        [SerializeField]
        private RectTransform _content;

        [SerializeField, Tooltip("Prefab or scene row with a RectTransform.")]
        private GameObject _template;

        [SerializeField]
        private ScrollOrientation _orientation = ScrollOrientation.Vertical;

        [SerializeField, Min(0f), Tooltip("Fixed height for vertical rows or width for horizontal rows. Zero uses the template size.")]
        private float _itemSize;

        [SerializeField, Min(0f)]
        private float _spacing;

        [SerializeField, Min(0)]
        private int _buffer = 1;

        [SerializeField]
        private bool _autoMove = true;

        [SerializeField, Tooltip("Continuous movement speed in UI units per second. Positive values move toward increasing data indices.")]
        private float _moveSpeed;

        [SerializeField, Min(0f), Tooltip("Acceleration in UI units per second squared. Zero applies the configured speed immediately.")]
        private float _acceleration;

        private readonly List<object> _data = new List<object>();
        private readonly List<LoopRow> _rows = new List<LoopRow>();
        private readonly Stack<LoopRow> _pool = new Stack<LoopRow>();

        private long _firstLogicalIndex;
        private int _requestedStartIndex;
        private float _currentSpeed;
        private bool _initialized;
        private bool _isDragging;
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

        /// <summary>Render a row. The data index is zero-based and wraps within the data list.</summary>
        public Action<GameObject, int, object> OnItemRender;

        /// <summary>Called before a row is rebound or returned to the pool.</summary>
        public Action<GameObject> OnItemDispose;

        public int DataCount => _data.Count;
        public int ActiveCount => _rows.Count;
        public bool IsInitialized => _initialized;
        public bool IsDragging => _isDragging;
        public bool AutoMove
        {
            get => _autoMove;
            set
            {
                _autoMove = value;
                if (!_autoMove && _scroll != null)
                    _scroll.velocity = Vector2.zero;
            }
        }
        public long FirstLogicalIndex => _firstLogicalIndex;
        public float ItemSize => _itemSize;
        public float Spacing => _spacing;

        private float Step => _itemSize + _spacing;

        private sealed class LoopRow
        {
            public GameObject GameObject;
            public RectTransform RectTransform;
            public long LogicalIndex;
            public bool IsBound;
        }

        private void Awake()
        {
            TryInitializeSerializedReferences();
        }

        private void OnEnable()
        {
            TryInitializeSerializedReferences();
        }

        private void OnValidate()
        {
            _itemSize = Mathf.Max(0f, _itemSize);
            _spacing = Mathf.Max(0f, _spacing);
            _buffer = Mathf.Max(0, _buffer);
            _acceleration = Mathf.Max(0f, _acceleration);
        }

        private void OnDestroy()
        {
            ClearRowsAndPool();
            RestoreHiddenTemplate();
            OnItemRender = null;
            OnItemDispose = null;
        }

        private void LateUpdate()
        {
            if (!_initialized)
                return;

            var viewportSize = GetViewportSize();
            if (!Mathf.Approximately(viewportSize, _lastViewportSize))
            {
                _lastViewportSize = viewportSize;
                RebuildRows(true);
            }

            if (_data.Count == 0 || _rows.Count == 0)
                return;

            if (_autoMove && !_isDragging)
            {
                var deltaTime = Time.unscaledDeltaTime;
                _currentSpeed = _acceleration <= 0f
                    ? _moveSpeed
                    : Mathf.MoveTowards(_currentSpeed, _moveSpeed, _acceleration * deltaTime);
                ApplyOffset(GetOffset() + _currentSpeed * deltaTime);
            }

            RebaseRowsToOffset();
        }

        /// <summary>Initialize an Inspector-mounted or code-created loop list.</summary>
        public bool Initialize(
            ScrollRect scroll,
            GameObject template,
            ScrollOrientation orientation = ScrollOrientation.Vertical,
            float itemSize = 0f,
            float spacing = 0f,
            int buffer = 1)
        {
            var resolvedViewport = _viewport != null
                ? _viewport
                : scroll != null && scroll.viewport != null
                    ? scroll.viewport
                    : scroll != null ? scroll.transform as RectTransform : null;
            var resolvedContent = _content != null ? _content : scroll != null ? scroll.content : null;
            var normalizedSpacing = Mathf.Max(0f, spacing);
            var normalizedBuffer = Mathf.Max(0, buffer);

            if (template != null)
            {
                var templateRect = template.GetComponent<RectTransform>();
                if (templateRect == null)
                {
                    Debug.LogError("UILoopScrollList item template must have a RectTransform.", template);
                    _initialized = false;
                    return false;
                }

                if (itemSize <= 0f)
                    itemSize = orientation == ScrollOrientation.Vertical
                        ? templateRect.sizeDelta.y
                        : templateRect.sizeDelta.x;
            }

            var normalizedItemSize = Mathf.Max(1f, itemSize);
            var sameSetup = _initialized && _boundScroll == scroll && _boundViewport == resolvedViewport &&
                            _boundContent == resolvedContent && _boundTemplate == template && _boundOrientation == orientation &&
                            Mathf.Approximately(_boundItemSize, normalizedItemSize) &&
                            Mathf.Approximately(_boundSpacing, normalizedSpacing) && _boundBuffer == normalizedBuffer;
            if (!sameSetup)
            {
                ClearRowsAndPool();
                if (_hiddenTemplate != template || _content != resolvedContent)
                    RestoreHiddenTemplate();
            }

            _scroll = scroll;
            _template = template;
            _orientation = orientation;
            _spacing = normalizedSpacing;
            _buffer = normalizedBuffer;
            _viewport = resolvedViewport;
            _content = resolvedContent;
            _itemSize = normalizedItemSize;
            _initialized = _scroll != null && _viewport != null && _content != null;
            if (!_initialized)
                return false;

            _scroll.viewport = _viewport;
            _scroll.content = _content;

            _scroll.horizontal = _orientation == ScrollOrientation.Horizontal;
            _scroll.vertical = _orientation == ScrollOrientation.Vertical;
            _scroll.movementType = ScrollRect.MovementType.Unrestricted;
            ConfigureContentRect();

            HideSceneTemplateIfNeeded();

            RebuildRows();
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

        /// <summary>Replace the repeating data. The sequence is copied for stable row binding.</summary>
        public void SetData<T>(IList<T> data)
        {
            _data.Clear();
            if (data != null)
            {
                for (var i = 0; i < data.Count; i++)
                    _data.Add(data[i]);
            }

            if (_data.Count > 0)
                _requestedStartIndex = Mod(_requestedStartIndex, _data.Count);
            else
                _requestedStartIndex = 0;

            RebuildRows();
        }

        /// <summary>Set the first visible zero-based data index. It wraps if outside the data length.</summary>
        public void SetStartIndex(int index)
        {
            _requestedStartIndex = _data.Count == 0 ? 0 : Mod(index, _data.Count);
            RebuildRows();
        }

        /// <summary>Set automatic movement speed and acceleration.</summary>
        public void SetSpeed(float unitsPerSecond, float acceleration = 0f)
        {
            _moveSpeed = unitsPerSecond;
            _acceleration = Mathf.Max(0f, acceleration);
            if (_acceleration <= 0f)
                _currentSpeed = _moveSpeed;
        }

        /// <summary>Reconcile visible rows with the current ScrollRect offset.</summary>
        public void Refresh()
        {
            if (!_initialized)
                return;
            if (_data.Count == 0)
            {
                RecycleAllRows();
                return;
            }

            RebaseRowsToOffset();
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            _isDragging = true;
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            _isDragging = false;
            if (_autoMove && _scroll != null)
                _scroll.velocity = Vector2.zero;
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

        private void ConfigureContentRect()
        {
            if (_orientation == ScrollOrientation.Vertical)
            {
                _content.anchorMin = new Vector2(0f, 1f);
                _content.anchorMax = new Vector2(1f, 1f);
                _content.pivot = new Vector2(0.5f, 1f);
            }
            else
            {
                _content.anchorMin = new Vector2(0f, 0f);
                _content.anchorMax = new Vector2(0f, 1f);
                _content.pivot = new Vector2(0f, 0.5f);
            }
        }

        private void RebuildRows(bool preserveCurrentPosition = false)
        {
            if (!_initialized)
                return;

            long firstLogicalIndex = _requestedStartIndex;
            var initialOffset = 0f;
            if (preserveCurrentPosition && _rows.Count > 0 && _data.Count > 0 && Step > 0f)
            {
                var currentOffset = GetOffset();
                var logicalSteps = (long)Math.Floor(currentOffset / Step);
                firstLogicalIndex = _firstLogicalIndex + logicalSteps;
                initialOffset = currentOffset - logicalSteps * Step;
                _requestedStartIndex = Mod((int)(firstLogicalIndex % _data.Count), _data.Count);
            }

            RecycleAllRows();
            if (_data.Count == 0)
            {
                SetContentLength(GetViewportSize());
                return;
            }

            var itemCount = Mathf.Max(1, Mathf.CeilToInt(GetViewportSize() / Step) + 1 + _buffer * 2);
            _firstLogicalIndex = firstLogicalIndex;
            SetContentLength(Mathf.Max(GetViewportSize() + Step * 2f, itemCount * Step));
            ApplyOffset(initialOffset);

            for (var i = 0; i < itemCount; i++)
            {
                var row = RentRow();
                row.LogicalIndex = _firstLogicalIndex + i;
                _rows.Add(row);
                ConfigureRow(row, i);
                BindRow(row);
            }
        }

        private void RebaseRowsToOffset()
        {
            var step = Step;
            if (step <= 0f || _rows.Count == 0)
                return;

            var offset = GetOffset();
            long steps = 0;
            if (offset >= step)
                steps = (long)Math.Floor(offset / step);
            else if (offset <= -step)
                steps = (long)Math.Ceiling(offset / step);

            if (steps == 0)
                return;

            offset -= steps * step;
            _firstLogicalIndex += steps;
            var shift = Mod((int)(steps % _rows.Count), _rows.Count);
            for (var i = 0; i < shift; i++)
            {
                if (steps > 0)
                {
                    var row = _rows[0];
                    _rows.RemoveAt(0);
                    _rows.Add(row);
                }
                else
                {
                    var lastIndex = _rows.Count - 1;
                    var row = _rows[lastIndex];
                    _rows.RemoveAt(lastIndex);
                    _rows.Insert(0, row);
                }
            }

            for (var i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                var logicalIndex = _firstLogicalIndex + i;
                if (row.LogicalIndex != logicalIndex)
                {
                    DisposeBinding(row);
                    row.LogicalIndex = logicalIndex;
                    BindRow(row);
                }
                ConfigureRow(row, i);
            }

            ApplyOffset(offset);
        }

        private void ConfigureRow(LoopRow row, int slot)
        {
            if (_orientation == ScrollOrientation.Vertical)
            {
                row.RectTransform.anchorMin = new Vector2(0f, 1f);
                row.RectTransform.anchorMax = new Vector2(1f, 1f);
                row.RectTransform.pivot = new Vector2(0.5f, 1f);
                row.RectTransform.anchoredPosition = new Vector2(0f, -slot * Step);
                row.RectTransform.sizeDelta = new Vector2(row.RectTransform.sizeDelta.x, _itemSize);
            }
            else
            {
                row.RectTransform.anchorMin = new Vector2(0f, 0f);
                row.RectTransform.anchorMax = new Vector2(0f, 1f);
                row.RectTransform.pivot = new Vector2(0f, 0.5f);
                row.RectTransform.anchoredPosition = new Vector2(slot * Step, 0f);
                row.RectTransform.sizeDelta = new Vector2(_itemSize, row.RectTransform.sizeDelta.y);
            }
        }

        private LoopRow RentRow()
        {
            LoopRow row;
            if (_pool.Count > 0)
            {
                row = _pool.Pop();
                row.GameObject.transform.SetParent(_content, false);
            }
            else
            {
                var item = _template != null
                    ? Instantiate(_template, _content)
                    : new GameObject("Loop Item", typeof(RectTransform));
                if (item.transform.parent != _content)
                    item.transform.SetParent(_content, false);

                var itemRect = item.GetComponent<RectTransform>();
                if (itemRect == null)
                {
                    Debug.LogError($"UILoopScrollList item '{item.name}' is missing a RectTransform.", item);
                    Destroy(item);
                    return RentFallbackRow();
                }

                row = new LoopRow { GameObject = item, RectTransform = itemRect };
            }

            row.GameObject.SetActive(true);
            return row;
        }

        private LoopRow RentFallbackRow()
        {
            var item = new GameObject("Loop Item", typeof(RectTransform));
            item.transform.SetParent(_content, false);
            return new LoopRow { GameObject = item, RectTransform = item.GetComponent<RectTransform>() };
        }

        private void BindRow(LoopRow row)
        {
            if (_data.Count == 0)
                return;
            var dataIndex = Mod((int)(row.LogicalIndex % _data.Count), _data.Count);
            row.IsBound = true;
            OnItemRender?.Invoke(row.GameObject, dataIndex, _data[dataIndex]);
        }

        private void DisposeBinding(LoopRow row)
        {
            if (!row.IsBound || row.GameObject == null)
                return;
            OnItemDispose?.Invoke(row.GameObject);
            row.IsBound = false;
        }

        private void RecycleAllRows()
        {
            for (var i = 0; i < _rows.Count; i++)
            {
                var row = _rows[i];
                DisposeBinding(row);
                if (row.GameObject == null)
                    continue;
                row.GameObject.SetActive(false);
                _pool.Push(row);
            }
            _rows.Clear();
        }

        private void ClearRowsAndPool()
        {
            RecycleAllRows();
            while (_pool.Count > 0)
                DestroyGeneratedObject(_pool.Pop().GameObject);
            _rows.Clear();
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

        private float GetViewportSize()
        {
            if (_viewport == null)
                return 0f;
            return _orientation == ScrollOrientation.Vertical ? _viewport.rect.height : _viewport.rect.width;
        }

        private float GetOffset()
        {
            if (_content == null)
                return 0f;
            return _orientation == ScrollOrientation.Vertical
                ? _content.anchoredPosition.y
                : -_content.anchoredPosition.x;
        }

        private void ApplyOffset(float offset)
        {
            var position = _content.anchoredPosition;
            if (_orientation == ScrollOrientation.Vertical)
                position.y = offset;
            else
                position.x = -offset;
            _content.anchoredPosition = position;
        }

        private void SetContentLength(float length)
        {
            var size = _content.sizeDelta;
            if (_orientation == ScrollOrientation.Vertical)
                size.y = length;
            else
                size.x = length;
            _content.sizeDelta = size;
        }

        private static int Mod(int value, int modulus)
        {
            return ((value % modulus) + modulus) % modulus;
        }
    }
}
