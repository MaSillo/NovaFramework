using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Nova.Components
{
    /// <summary>
    /// Horizontal fixed-width pages for small collections. Owns Content's horizontal
    /// layout while initialized. Use either a template or pre-authored direct children.
    /// </summary>
    [AddComponentMenu("Nova/UI/Page Scroller")]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ScrollRect))]
    [DefaultExecutionOrder(100)]
    public sealed class UIPageScroller : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        [SerializeField, Tooltip("Defaults to Content's first child. Use a fixed-width RectTransform.")]
        private RectTransform _pageTemplate;
        [SerializeField, Tooltip("Use the existing children of Content as pages on Start.")]
        private bool _readyMade;
        [SerializeField, Tooltip("Negative spacing overlaps cards. The resulting stride must be positive.")]
        private float _spacing = 10f;
        [SerializeField, Min(0f)] private float _snapDuration = 0.25f;
        [SerializeField, Min(0f)] private float _dragThreshold = 25f;
        [SerializeField] private bool _wrapAround;
        [SerializeField, Tooltip("Center the focused page, scale neighbors and draw nearer cards above farther ones.")]
        private bool _overlayPages;
        [SerializeField, Range(0.01f, 1f)] private float _minimumScale = 0.8f;
        [SerializeField, Min(1f)] private float _scaleDistance = 400f;

        private readonly List<GameObject> _pages = new List<GameObject>();
        private readonly List<object> _data = new List<object>();
        private readonly List<Layout> _originalPages = new List<Layout>();
        private ScrollRect _scrollRect;
        private RectTransform _viewport;
        private RectTransform _content;
        private Layout _originalContent;
        private bool _wasHorizontal, _wasVertical, _templateWasActive;
        private GameObject _hiddenTemplate;
        private float _pageWidth, _viewportWidth;
        private float _dragStartX, _pointerStartX;
        private int _dragStartPage;
        private bool _dragging;
        private int _snapPage = -1;
        private float _snapStartX, _snapElapsed;

        /// <summary>Bind a zero-based page. Initially, pre-authored pages receive null data.</summary>
        public Action<GameObject, int, object> OnBindPage;
        public Action<GameObject, int> OnUnbindPage;
        /// <summary>Raised when the nearest page changes, including during drags and animated moves.</summary>
        public event Action<int> PageChanged;
        public event Action PageDragStarted;
        public event Action PageDragFinished;

        public int PageCount => _pages.Count;
        public int CurrentPageIndex { get; private set; } = -1;
        public bool IsInitialized { get; private set; }
        public bool IsOverlayMode => _overlayPages;
        public bool WrapAround { get => _wrapAround; set => _wrapAround = value; }
        public float DragThreshold { get => _dragThreshold; set => _dragThreshold = Mathf.Max(0f, value); }
        public float SnapDuration { get => _snapDuration; set => _snapDuration = Mathf.Max(0f, value); }
        public ScrollRect ScrollRect => _scrollRect;
        public RectTransform Content => _content;
        public RectTransform PageTemplate => _pageTemplate;
        public IReadOnlyList<GameObject> Pages => _pages;
        private float Step => _pageWidth + _spacing;

        private void Start()
        {
            if (!IsInitialized && _readyMade)
                InitializeReadyMade(GetComponent<ScrollRect>(), _spacing, _overlayPages);
        }

        private void OnDisable()
        {
            _dragging = false;
            if (_snapPage >= 0 && _content != null && _scrollRect != null)
            {
                _scrollRect.StopMovement();
                _content.anchoredPosition = new Vector2(-_snapPage * Step, _content.anchoredPosition.y);
                UpdateFocus();
            }
            _snapPage = -1;
        }

        private void OnDestroy() => Clear();

        /// <summary>Use a scene template or prefab. Scene templates under Content are hidden until Clear.</summary>
        public bool Initialize(ScrollRect scrollRect, RectTransform pageTemplate, float spacing = 10f,
            bool overlayPages = false)
        {
            if (!CanUse(scrollRect) || pageTemplate == null || scrollRect.content.IsChildOf(pageTemplate))
                return false;
            if (IsInitialized && _pages.Contains(pageTemplate.gameObject)) return false;
            if (!ValidSize(pageTemplate, spacing)) return false;

            Clear();
            Configure(scrollRect, pageTemplate.rect.width, spacing, overlayPages);
            _readyMade = false;
            _pageTemplate = pageTemplate;
            if (_pageTemplate.parent == _content)
            {
                _hiddenTemplate = _pageTemplate.gameObject;
                _templateWasActive = _hiddenTemplate.activeSelf;
                _hiddenTemplate.SetActive(false);
            }
            return true;
        }

        /// <summary>Use all equal-width direct children of Content. Clear restores them without destroying them.</summary>
        public bool InitializeReadyMade(ScrollRect scrollRect, float spacing = 10f, bool overlayPages = false)
        {
            if (!CanUse(scrollRect)) return false;
            var content = scrollRect.content;
            if (content.childCount == 0) return false;
            var first = content.GetChild(0) as RectTransform;
            if (!ValidSize(first, spacing)) return false;
            var pageWidth = first.rect.width;
            for (var i = 1; i < content.childCount; i++)
            {
                var child = content.GetChild(i) as RectTransform;
                if (child == null || !Mathf.Approximately(pageWidth, child.rect.width)) return false;
            }

            Clear();
            // Clear can remove generated pages when the currently bound content is reused.
            content = scrollRect.content;
            Configure(scrollRect, pageWidth, spacing, overlayPages);
            _readyMade = true;
            for (var i = 0; i < _content.childCount; i++)
            {
                var child = (RectTransform)_content.GetChild(i);
                _originalPages.Add(new Layout(child));
                _pages.Add(child.gameObject);
                _data.Add(null);
            }
            BindAndLayout();
            return true;
        }

        private bool CanUse(ScrollRect scroll)
            => scroll != null && scroll.gameObject == gameObject && scroll.content != null &&
               scroll.content.parent == (scroll.viewport != null ? scroll.viewport : scroll.transform);

        private static bool ValidSize(RectTransform page, float spacing)
            => page != null && page.rect.width > 0f && page.rect.width + spacing > 0f &&
               !float.IsInfinity(spacing) && !float.IsNaN(spacing);

        private void Configure(ScrollRect scroll, float width, float spacing, bool overlay)
        {
            _scrollRect = scroll;
            _content = scroll.content;
            _viewport = scroll.viewport != null ? scroll.viewport : (RectTransform)scroll.transform;
            _pageWidth = width;
            _spacing = spacing;
            _overlayPages = overlay;
            _wasHorizontal = scroll.horizontal;
            _wasVertical = scroll.vertical;
            _originalContent = new Layout(_content);
            scroll.StopMovement();
            scroll.horizontal = true;
            scroll.vertical = false;
            _content.anchorMin = new Vector2(0f, _content.anchorMin.y);
            _content.anchorMax = new Vector2(0f, _content.anchorMax.y);
            _content.pivot = new Vector2(0f, _content.pivot.y);
            IsInitialized = true;
        }

        /// <summary>
        /// Generate one page per item, starting at page zero. In ready-made mode,
        /// rebind the existing pages with a matching number of data entries.
        /// </summary>
        public bool SetData(IReadOnlyList<object> data)
        {
            if (!IsInitialized)
            {
                var scroll = GetComponent<ScrollRect>();
                if (!CanUse(scroll)) return false;
                var template = _pageTemplate;
                if (template == null && scroll.content.childCount > 0)
                    template = scroll.content.GetChild(0) as RectTransform;
                if (_readyMade)
                {
                    if (!InitializeReadyMade(scroll, _spacing, _overlayPages)) return false;
                }
                else if (!Initialize(scroll, template, _spacing, _overlayPages)) return false;
            }
            if (_readyMade) return data != null && data.Count == PageCount && Refresh(data);
            if (_content == null || _viewport == null || _pageTemplate == null) return false;

            ReleasePages();
            for (var i = 0; i < (data?.Count ?? 0); i++)
            {
                var page = Instantiate(_pageTemplate, _content, false);
                page.name = $"Page_{i}";
                _pages.Add(page.gameObject);
                _data.Add(data[i]);
            }
            BindAndLayout();
            return true;
        }

        private void BindAndLayout()
        {
            LayoutPages();
            for (var i = 0; i < PageCount; i++)
            {
                OnBindPage?.Invoke(_pages[i], i, _data[i]);
                _pages[i].SetActive(true);
            }
            if (PageCount > 0) SetCurrentPage(0, true);
        }

        /// <summary>Rebind pages in place when the count is unchanged, preserving the current page.</summary>
        public bool Refresh(IReadOnlyList<object> data = null)
        {
            if (!IsInitialized) return false;
            if (data != null && data.Count != PageCount) return !_readyMade && SetData(data);
            for (var i = 0; i < PageCount; i++)
            {
                OnUnbindPage?.Invoke(_pages[i], i);
                if (data != null) _data[i] = data[i];
                OnBindPage?.Invoke(_pages[i], i, _data[i]);
            }
            LayoutPages();
            UpdateFocus();
            return true;
        }

        private void LayoutPages()
        {
            _viewportWidth = _viewport.rect.width;
            if (_viewportWidth <= 0f) return;
            var width = _overlayPages ? _viewportWidth : Mathf.Max(_pageWidth, _viewportWidth);
            width += Mathf.Max(0, PageCount - 1) * Step;
            _content.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            var firstCenter = (_overlayPages ? _viewportWidth : _pageWidth) * 0.5f;
            for (var i = 0; i < PageCount; i++)
            {
                var rect = (RectTransform)_pages[i].transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                if (_readyMade)
                    rect.sizeDelta = new Vector2(_pageWidth, _originalPages[i].Height);
                else
                    rect.sizeDelta = new Vector2(_pageWidth, _pageTemplate.rect.height);
                rect.anchoredPosition = new Vector2(firstCenter + i * Step, 0f);
                rect.localScale = Vector3.one;
            }
        }

        public GameObject GetPage(int pageIndex)
            => pageIndex >= 0 && pageIndex < PageCount ? _pages[pageIndex] : null;

        public bool SetCurrentPage(int pageIndex, bool immediately = false)
        {
            if (!IsInitialized || pageIndex < 0 || pageIndex >= PageCount) return false;
            _scrollRect.StopMovement();
            _snapPage = -1;
            if (immediately || !Application.isPlaying || !isActiveAndEnabled || _snapDuration <= 0f)
                MoveTo(-pageIndex * Step);
            else
            {
                _snapStartX = _content.anchoredPosition.x;
                _snapPage = pageIndex;
                _snapElapsed = 0f;
            }
            return true;
        }

        public bool NextPage(bool immediately = false)
            => Navigate((_snapPage >= 0 ? _snapPage : CurrentPageIndex) + 1, immediately);

        public bool PreviousPage(bool immediately = false)
            => Navigate((_snapPage >= 0 ? _snapPage : CurrentPageIndex) - 1, immediately);

        // Inspector bindings for Button.onClick.
        public void GoNext() => NextPage();
        public void GoPrevious() => PreviousPage();
        public void GoTo(int pageIndex) => SetCurrentPage(pageIndex);

        private bool Navigate(int pageIndex, bool immediately)
        {
            if (PageCount == 0) return false;
            if (_wrapAround) pageIndex = (pageIndex + PageCount) % PageCount;
            return SetCurrentPage(Mathf.Clamp(pageIndex, 0, PageCount - 1), immediately);
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            if (PageCount == 0 || (eventData != null && eventData.button != PointerEventData.InputButton.Left)) return;
            _snapPage = -1;
            _scrollRect.StopMovement();
            _dragStartPage = CurrentPageIndex;
            _dragStartX = _content.anchoredPosition.x;
            _pointerStartX = PointerX(eventData);
            _dragging = true;
            PageDragStarted?.Invoke();
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (_dragging) UpdateFocus();
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            if (!_dragging) return;
            _dragging = false;
            var displacement = _dragStartX - _content.anchoredPosition.x;
            // A clamped ScrollRect won't move when dragging outward at either edge.
            if (_wrapAround && eventData != null)
            {
                var drag = _pointerStartX - PointerX(eventData);
                if ((_dragStartPage == 0 && drag < 0f) || (_dragStartPage == PageCount - 1 && drag > 0f))
                    displacement = drag;
            }
            var target = _dragStartPage;
            if (Mathf.Abs(displacement) > _dragThreshold)
            {
                var nearest = NearestPage();
                target = displacement > 0f ? Mathf.Max(nearest, target + 1) : Mathf.Min(nearest, target - 1);
            }
            Navigate(target, false);
            PageDragFinished?.Invoke();
        }

        private float PointerX(PointerEventData data)
        {
            if (data == null) return 0f;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(_viewport, data.position, data.pressEventCamera, out var local);
            return local.x;
        }

        private void LateUpdate()
        {
            if (!IsInitialized || PageCount == 0 || _viewport == null || _content == null) return;
            if (!Mathf.Approximately(_viewportWidth, _viewport.rect.width))
                LayoutPages();
            if (_snapPage >= 0)
            {
                _snapElapsed += Time.unscaledDeltaTime;
                var t = _snapDuration > 0f ? Mathf.Clamp01(_snapElapsed / _snapDuration) : 1f;
                var target = -_snapPage * Step;
                if (t >= 1f) _snapPage = -1;
                MoveTo(Mathf.Lerp(_snapStartX, target, 1f - Mathf.Pow(1f - t, 3f)));
            }
            else UpdateFocus();
        }

        private void MoveTo(float position)
        {
            _content.anchoredPosition = new Vector2(position, _content.anchoredPosition.y);
            UpdateFocus();
        }

        private int NearestPage()
            => Mathf.Clamp(Mathf.RoundToInt(-_content.anchoredPosition.x / Step), 0, PageCount - 1);

        private void UpdateFocus()
        {
            if (PageCount == 0) return;
            var index = NearestPage();
            var changed = index != CurrentPageIndex;
            CurrentPageIndex = index;
            if (_overlayPages)
            {
                if (changed)
                {
                    for (var i = 0; i < index; i++) _pages[i].transform.SetAsLastSibling();
                    for (var i = PageCount - 1; i >= index; i--) _pages[i].transform.SetAsLastSibling();
                }
                var offset = _content.anchoredPosition.x;
                for (var i = 0; i < PageCount; i++)
                {
                    var distance = Mathf.Abs(offset + i * Step);
                    var scale = Mathf.Lerp(1f, _minimumScale, distance / Mathf.Max(1f, _scaleDistance));
                    _pages[i].transform.localScale = new Vector3(scale, scale, 1f);
                }
            }
            if (changed) PageChanged?.Invoke(index);
        }

        /// <summary>Release generated pages and restore the pre-existing content, pages and scrolling axes.</summary>
        public void Clear()
        {
            if (!IsInitialized) return;
            ReleasePages();
            if (_hiddenTemplate != null) _hiddenTemplate.SetActive(_templateWasActive);
            _hiddenTemplate = null;
            if (_content != null) _originalContent.Restore(_content);
            if (_scrollRect != null)
            {
                _scrollRect.horizontal = _wasHorizontal;
                _scrollRect.vertical = _wasVertical;
            }
            IsInitialized = false;
        }

        private void ReleasePages()
        {
            _dragging = false;
            _snapPage = -1;
            if (_scrollRect != null) _scrollRect.StopMovement();
            if (_content != null) _content.anchoredPosition = new Vector2(0f, _content.anchoredPosition.y);
            for (var i = 0; i < PageCount; i++)
            {
                var page = _pages[i];
                if (page == null) continue;
                OnUnbindPage?.Invoke(page, i);
                if (_originalPages.Count > 0)
                {
                    _originalPages[i].Restore((RectTransform)page.transform);
                    page.transform.SetSiblingIndex(i);
                    page.SetActive(_originalPages[i].Active);
                }
                else if (Application.isPlaying)
                {
                    page.SetActive(false);
                    Destroy(page);
                }
                else DestroyImmediate(page);
            }
            _originalPages.Clear();
            _pages.Clear();
            _data.Clear();
            CurrentPageIndex = -1;
        }

        private readonly struct Layout
        {
            private readonly Vector2 _min, _max, _pivot, _size, _position;
            private readonly Vector3 _scale;
            public readonly float Height;
            public readonly bool Active;

            public Layout(RectTransform rect)
            {
                _min = rect.anchorMin;
                _max = rect.anchorMax;
                _pivot = rect.pivot;
                _size = rect.sizeDelta;
                _position = rect.anchoredPosition;
                _scale = rect.localScale;
                Height = rect.rect.height;
                Active = rect.gameObject.activeSelf;
            }

            public void Restore(RectTransform rect)
            {
                rect.anchorMin = _min;
                rect.anchorMax = _max;
                rect.pivot = _pivot;
                rect.sizeDelta = _size;
                rect.anchoredPosition = _position;
                rect.localScale = _scale;
            }
        }
    }
}

