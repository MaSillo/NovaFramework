using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Cysharp.Threading.Tasks;
using Nova.Core.Contracts;
using Nova.Core.Diagnostics;
using Nova.Core.Logging;
using Nova.Framework.Assets;
using Nova.Framework.Events;
using UnityEngine;

namespace Nova.Framework.UI
{
    /// <summary>
    /// UI 收敛器。
    /// </summary>
    /// <remarks>
    /// 窗口的打开和关闭请求可能先于异步加载完成，
    /// 窗口也可能因全屏遮挡、手动隐藏或窗口关系而暂时不可见。
    /// <see cref="Converge"/> 统一处理这些状态变化。
    ///
    /// 按查询目的选择窗口状态接口。
    ///   IsRequested 表示已请求打开。
    ///   IsAlive 表示当前窗口记录持有存活的实例。
    ///   IsActuallyVisible 表示实例处于 Shown 状态且 Root 非空。
    ///
    /// IsModuleShown 同时检查 IsRequested 和 IsAlive。
    /// 判断窗口当前是否可见时，请使用 IsActuallyVisible。
    /// </remarks>
    public sealed class UIManager : IDisposable, IWindowCommands
    {
        private sealed class WindowRecord
        {
            public string ModuleName;
            public Type WindowType;
            public Func<UIWindowBase> Factory;
            public WindowDesire Desired = WindowDesire.Close;
            public UIWindowBase Instance;
            public bool Loading;
            public bool LoadFailed;
            public int OpenSequence;
            public bool SuppressedByFullScreen;
            public bool Attached;
            public bool RelationRestoreDenied;
            public string ParentModule;
            public CancellationTokenSource Cts;
            public int LoadGeneration;
            public bool CloseRequestedDuringLoad;
            public OpenArgs Args;
        }

        private readonly Dictionary<string, WindowRecord> _records = new(StringComparer.Ordinal);

        /// <summary>缓存池：模块名 → 已隐藏但保留的窗口实例。</summary>
        private sealed class CachedWindow
        {
            public UIWindowBase Instance;

            /// <summary>
            /// 单调递增的使用序号，用于 LRU 淘汰。
            ///
            /// 为什么不用时间戳：同一帧内缓存多个窗口时
            /// Time.realtimeSinceStartup 完全相同，排序退化成不确定顺序，
            /// 会淘汰错的实例。序号保证严格有序。
            /// </summary>
            public long UseOrder;
        }

        private readonly Dictionary<string, CachedWindow> _cached =
            new Dictionary<string, CachedWindow>(StringComparer.Ordinal);

        private readonly Dictionary<string, UIWindowRelation> _relations =
            new Dictionary<string, UIWindowRelation>(StringComparer.Ordinal);

        private readonly Dictionary<string, HashSet<string>> _relationSourcesByTarget =
            new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        /// <summary>记录各来源模块显示时被其关系隐藏的目标及当时的游戏状态。</summary>
        private readonly Dictionary<string, Dictionary<string, string>> _relationRestoreStateBySource =
            new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        private readonly Func<string> _currentStateProvider;

        private readonly Dictionary<string, Action<string>> _showCallbacks =
            new Dictionary<string, Action<string>>(StringComparer.Ordinal);

        private readonly Dictionary<string, Action<string>> _closeCallbacks =
            new Dictionary<string, Action<string>>(StringComparer.Ordinal);

        private readonly HashSet<string> _relationApplyGuard = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>LRU 序号发生器。</summary>
        private long _useCounter;

        /// <summary>缓存上限。超出按最久未用淘汰。</summary>
        public int MaxCachedWindows { get; set; } = 5;

        /// <summary>缓存实例数，供 MCP / 调试面板读取。</summary>
        public int CachedCount => _cached.Count;
        private readonly IAssetService _assets;
        private readonly IEventBus _events;
        private readonly ILegacyEventBus _legacyEvents;
        private int _sequence;
        private bool _dirty = true;
        private bool _disposed;

        public UIManager(
            IAssetService assets,
            IEventBus events = null,
            Func<string> currentStateProvider = null,
            ILegacyEventBus legacyEvents = null)
        {
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
            _events = events;
            _legacyEvents = legacyEvents;
            _currentStateProvider = currentStateProvider;
        }

        /// <summary>本轮收敛没有可见窗口，也没有启动加载或复用窗口时触发。</summary>
        public Action OnNoVisibleWindow { get; set; }

        public int LiveWindowCount => _records.Values.Count(r => r.Instance != null);

        public int RequestedCount => _records.Values.Count(r => r.Desired == WindowDesire.Open);

        // ────────────────────────────────────────────────────────────────
        // 注册
        // ────────────────────────────────────────────────────────────────

        public void Register<T>() where T : UIWindowBase => Register<T>(null);

        /// <summary>工厂在实际打开窗口时执行，便于按需注入已就绪的服务。</summary>
        public void Register<T>(Func<T> factory) where T : UIWindowBase
        {
            var attribute = (UIWindowAttribute)Attribute.GetCustomAttribute(typeof(T), typeof(UIWindowAttribute));
            if (attribute == null)
                throw new InvalidOperationException($"{typeof(T).Name} 缺少 [UIWindow(\"ui_xxx\")] 声明");

            Register(attribute.ModuleName, typeof(T), factory);
        }

        public void Register(string moduleName, Type windowType) => Register(moduleName, windowType, null);

        /// <summary>注册窗口之间的打开、关闭和恢复规则。</summary>
        public void RegisterRelation(string moduleName, UIWindowRelation relation)
        {
            if (string.IsNullOrWhiteSpace(moduleName)) throw new ArgumentException(nameof(moduleName));
            _relations[moduleName] = relation ?? new UIWindowRelation();
        }

        public bool TryGetRelation(string moduleName, out UIWindowRelation relation)
            => _relations.TryGetValue(moduleName, out relation);

        private void Register(string moduleName, Type windowType, Func<UIWindowBase> factory)
        {
            if (string.IsNullOrEmpty(moduleName)) throw new ArgumentException(nameof(moduleName));
            if (!typeof(UIWindowBase).IsAssignableFrom(windowType))
                throw new ArgumentException($"{windowType.Name} 未继承 UIWindowBase");

            if (_records.ContainsKey(moduleName))
            {
                NovaLog.Warn(LogChannel.Ui, "ui.register.duplicated",
                    new[] { new LogField("module", moduleName) });
                return;
            }

            _records.Add(moduleName, new WindowRecord
            {
                ModuleName = moduleName,
                WindowType = windowType,
                Factory = factory,
            });
        }

        // ────────────────────────────────────────────────────────────────
        // 意图 API（业务只调这些）
        // ────────────────────────────────────────────────────────────────

        bool IWindowCommands.TryOpen(string moduleName)
        {
            if (_disposed || string.IsNullOrEmpty(moduleName) || !_records.ContainsKey(moduleName)) return false;
            Open(moduleName);
            return true;
        }

        /// <summary>声明“我想打开这个窗口”。真正的加载由下一帧收敛器统一处理。</summary>
        [GameApi("声明打开窗口意图；异步加载由下一帧收敛器处理，不可假设立即就绪",
            Stability = ApiStability.Stable)]
        public void Open(string moduleName, OpenArgs args = null)
        {
            if (!_records.TryGetValue(moduleName, out var record))
            {
                NovaLog.Error(LogChannel.Ui, "ui.open.unknown_module",
                    new[] { new LogField("module", moduleName) });
                return;
            }

            if (IsBlockedByRelation(moduleName))
            {
                NovaLog.Warn(LogChannel.Ui, "ui.open.blocked",
                    new[] { new LogField("module", moduleName) });
                return;
            }

            if (record.Desired == WindowDesire.Open && record.Instance != null)
            {
                record.Instance.UpdateOpenArgs(args ?? record.Args ?? OpenArgs.Empty);
                if (args != null) record.Args = args;
                record.RelationRestoreDenied = false;
                if (args != null && args.Attached)
                {
                    record.Attached = true;
                    if (!string.IsNullOrEmpty(args.ParentModule)) record.ParentModule = args.ParentModule;
                }
                ApplyRelationSuppression(record);
                record.Instance.Show();
                _dirty = true;
                ApplyRelationOnShow(moduleName);
                return;
            }

            record.Desired = WindowDesire.Open;
            record.RelationRestoreDenied = false;
            record.Args = args ?? OpenArgs.Empty;
            record.LoadFailed = false;
            record.OpenSequence = ++_sequence;
            record.Attached = args != null && args.Attached;
            record.ParentModule = args != null ? args.ParentModule : null;
            ApplyRelationSuppression(record);

            _dirty = true;
            ApplyRelationOnShow(moduleName);
        }

        /// <summary>声明“我想关闭这个窗口”。与 Hide 语义严格区分。</summary>
        [GameApi("声明关闭窗口意图；会走完整销毁流程，不是临时隐藏",
            Stability = ApiStability.Stable)]
        public void Close(string moduleName)
        {
            CloseHierarchy(moduleName);
        }

        public void Hide(string moduleName)
        {
            HideHierarchy(moduleName);
        }

        // ────────────────────────────────────────────────────────────────
        // 按模块名称操作窗口
        // ────────────────────────────────────────────────────────────────

        public void ShowModule(string moduleName, Action<string> onShow = null,
            Action<string> onHide = null, string parentName = null)
        {
            if (!_records.ContainsKey(moduleName) || IsBlockedByRelation(moduleName)) return;

            if (onShow != null) _showCallbacks[moduleName] = onShow;
            if (onHide != null) _closeCallbacks[moduleName] = onHide;

            Open(moduleName, new OpenArgs
            {
                Attached = !string.IsNullOrEmpty(parentName),
                ParentModule = parentName,
            });

            if (_records.TryGetValue(moduleName, out var record) && record.Instance != null)
            {
                record.Instance.Show();
                _dirty = true;
            }

            InvokeShowCallbackIfVisible(moduleName);
        }

        public void ShowModuleImmediate(string moduleName, Action<string> onShow = null,
            Action<string> onHide = null)
        {
            if (!_records.TryGetValue(moduleName, out var record) || IsBlockedByRelation(moduleName)) return;
            if (onShow != null) _showCallbacks[moduleName] = onShow;
            if (onHide != null) _closeCallbacks[moduleName] = onHide;

            if (record.Instance != null)
            {
                record.Desired = WindowDesire.Open;
                ApplyRelationSuppression(record);
                record.Instance.Show();
                ApplyRelationOnShow(moduleName);
                _dirty = true;
                InvokeShowCallbackIfVisible(moduleName);
                return;
            }

            if (record.OpenSequence == 0) record.OpenSequence = ++_sequence;
            record.Desired = WindowDesire.Open;
            record.Attached = false;
            record.ParentModule = null;
            record.Args = OpenArgs.Empty;
            _dirty = true;
            ApplyRelationOnShow(moduleName);
            Converge();
        }

        public void ShowModuleInternal(string moduleName, Action<string> onShow = null,
            Action<string> onHide = null)
            => ShowModuleImmediate(moduleName, onShow, onHide);

        public void HideModule(string moduleName, bool dealUnload = true)
            => Hide(moduleName);

        public void UnloadModule(string moduleName, bool dealHide = true)
            => Close(moduleName);

        public void UnloadModuleImmediate(string moduleName, bool dealHide = true)
        {
            Close(moduleName);
            Tick(0f);
        }

        public void UnloadModuleUI(string moduleName, bool dealHide = true)
            => UnloadModule(moduleName, dealHide);

        /// <summary>窗口已请求打开且实例存活时返回 true，隐藏时也可能满足条件。</summary>
        public bool IsModuleShown(string moduleName) => IsRequested(moduleName) && IsAlive(moduleName);

        public bool IsModuleExist(string moduleName) => IsAlive(moduleName);

        public bool IsUIExist(string moduleName)
        {
            if (IsAlive(moduleName)) return true;
            return _cached.TryGetValue(moduleName, out var cached) && cached.Instance != null && !cached.Instance.IsDisposed;
        }

        public bool IsUIVisible(string moduleName) => IsActuallyVisible(moduleName);

        public bool IsUIVisibleAndZeroPos(string moduleName)
        {
            if (!IsActuallyVisible(moduleName)) return false;
            var instance = GetWindow(moduleName);
            var rect = instance != null ? instance.Root?.transform as RectTransform : null;
            if (rect == null) return true;
            return Mathf.Abs(rect.anchoredPosition.x) < UILayerConfig.HidePosition.x * 0.5f &&
                   Mathf.Abs(rect.anchoredPosition.y) < UILayerConfig.HidePosition.y * 0.5f;
        }

        public bool IsUIBlockBYFull(string moduleName)
            => _records.TryGetValue(moduleName, out var record) && record.SuppressedByFullScreen;

        public UIWindowBase GetWindowObj(string moduleName) => GetWindow(moduleName);

        public IReadOnlyDictionary<string, UIWindowBase> GetAllWindowObjs()
        {
            var result = new Dictionary<string, UIWindowBase>(StringComparer.Ordinal);
            foreach (var pair in _records)
                if (pair.Value.Instance != null) result[pair.Key] = pair.Value.Instance;
            return result;
        }

        public bool IsTopUI(string moduleName)
        {
            if (!IsActuallyVisible(moduleName)) return false;
            var target = GetWindow(moduleName);
            foreach (var pair in _records)
            {
                if (pair.Key == moduleName || pair.Value.Instance == null) continue;
                if (pair.Value.Instance.IsVisible && pair.Value.Instance.SortingOrder > target.SortingOrder) return false;
            }
            return true;
        }

        public int GetShowWindowCount()
            => _records.Values.Count(r => r.Instance != null && r.Instance.IsVisible && !r.SuppressedByFullScreen);

        public void DelayCheckState() => _dirty = true;

        public void CheckState() => Converge();

        public void ClearAllCachedUI(bool single = false) => ClearCache();

        public void HideAll(ISet<string> exclude = null)
        {
            foreach (var pair in _records)
            {
                if (exclude != null && exclude.Contains(pair.Key)) continue;
                Hide(pair.Key);
            }
        }

        public void CloseAll()
        {
            foreach (var moduleName in _records.Keys.ToArray())
                CloseHierarchy(moduleName);
        }

        // ────────────────────────────────────────────────────────────────
        // 三层查询（禁止合并成一个 IsShown）
        // ────────────────────────────────────────────────────────────────

        /// <summary>期望层：管理者是否希望它打开。</summary>
        public bool IsRequested(string moduleName)
            => _records.TryGetValue(moduleName, out var r) && r.Desired == WindowDesire.Open;

        /// <summary>实例层：窗口对象是否已存在且未销毁。</summary>
        public bool IsAlive(string moduleName)
            => _records.TryGetValue(moduleName, out var r) && r.Instance != null && r.Instance.IsAlive;

        /// <summary>可见层：玩家现在是否真的能看见。</summary>
        public bool IsActuallyVisible(string moduleName)
            => _records.TryGetValue(moduleName, out var r) && r.Instance != null && r.Instance.IsVisible;

        public UIWindowBase GetWindow(string moduleName)
            => _records.TryGetValue(moduleName, out var r) ? r.Instance : null;

        private bool IsBlockedByRelation(string moduleName)
        {
            if (!_relations.TryGetValue(moduleName, out var relation) || relation?.BlockOpenBy == null)
                return false;

            foreach (var blocker in relation.BlockOpenBy)
            {
                if (string.IsNullOrEmpty(blocker)) continue;
                if (IsRequested(blocker) || IsAlive(blocker)) return true;
            }

            return false;
        }

        private void InvokeShowCallbackIfVisible(string moduleName)
        {
            if (!_showCallbacks.TryGetValue(moduleName, out var callback) || !IsActuallyVisible(moduleName)) return;
            _showCallbacks.Remove(moduleName);
            SafeCall.Run(() => callback(moduleName), $"{moduleName}.ShowModule.callback", LogChannel.Ui);
        }

        private void InvokeCloseCallback(string moduleName)
        {
            _showCallbacks.Remove(moduleName);
            if (!_closeCallbacks.TryGetValue(moduleName, out var callback)) return;
            _closeCallbacks.Remove(moduleName);
            SafeCall.Run(() => callback(moduleName), $"{moduleName}.UnloadModule.callback", LogChannel.Ui);
        }

        private void ApplyRelationOnShow(string moduleName)
        {
            if (!_relationApplyGuard.Add(moduleName)) return;

            try
            {
                if (!_relations.TryGetValue(moduleName, out var relation) || relation == null) return;

                // Mutual CloseOnShow relations represent a last-opened-wins switch.
                // Release reciprocal suppression from the window being explicitly opened,
                // including its attached descendants, before applying its own suppression.
                if (relation.CloseOnShow != null &&
                    _relationSourcesByTarget.TryGetValue(moduleName, out var incomingSources))
                {
                    var reciprocalSources = incomingSources
                        .Where(source => source != moduleName &&
                            _relations.TryGetValue(source, out var sourceRelation) &&
                            sourceRelation?.CloseOnShow != null &&
                            sourceRelation.CloseOnShow.Contains(moduleName) &&
                            relation.CloseOnShow.Contains(source))
                        .ToArray();
                    foreach (var source in reciprocalSources)
                    foreach (var target in EnumerateAttachedHierarchy(moduleName))
                        RemoveRelationSuppression(source, target);
                }

                if (relation.CloseOnShow != null)
                {
                    foreach (var target in relation.CloseOnShow)
                    {
                        if (string.IsNullOrEmpty(target) || target == moduleName) continue;
                        foreach (var affected in EnumerateAttachedHierarchy(target))
                            AddRelationSuppression(moduleName, affected);
                    }
                }

                if (relation.AttachChildren != null)
                {
                    foreach (var child in relation.AttachChildren)
                    {
                        if (string.IsNullOrEmpty(child) || child == moduleName) continue;
                        if (!_records.ContainsKey(child)) continue;

                        Open(child, new OpenArgs
                        {
                            Attached = true,
                            ParentModule = moduleName,
                        });
                    }
                }
            }
            finally
            {
                _relationApplyGuard.Remove(moduleName);
            }
        }

        private IEnumerable<string> EnumerateAttachedHierarchy(string rootModule)
        {
            var pending = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            pending.Push(rootModule);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current)) continue;
                yield return current;

                foreach (var record in _records.Values)
                    if (record.Attached && string.Equals(record.ParentModule, current, StringComparison.Ordinal))
                        pending.Push(record.ModuleName);
            }
        }

        private void AddRelationSuppression(string source, string target)
        {
            var hadOpenTarget = _records.TryGetValue(target, out var targetRecord) &&
                                targetRecord.Desired == WindowDesire.Open && targetRecord.Instance != null;
            if (!_relationSourcesByTarget.TryGetValue(target, out var sources))
            {
                sources = new HashSet<string>(StringComparer.Ordinal);
                _relationSourcesByTarget[target] = sources;
            }

            var firstSuppressionFromSource = sources.Add(source);
            if (firstSuppressionFromSource && hadOpenTarget)
            {
                if (!_relationRestoreStateBySource.TryGetValue(source, out var restoreState))
                {
                    restoreState = new Dictionary<string, string>(StringComparer.Ordinal);
                    _relationRestoreStateBySource[source] = restoreState;
                }

                if (!restoreState.ContainsKey(target)) restoreState[target] = CurrentStateToken();
            }

            targetRecord?.Instance?.SetRelationSuppressed(true);
        }

        private void RemoveRelationSuppression(string source, string target)
        {
            if (!_relationSourcesByTarget.TryGetValue(target, out var sources) || !sources.Remove(source)) return;

            if (_relationRestoreStateBySource.TryGetValue(source, out var restoreState))
            {
                restoreState.Remove(target);
                if (restoreState.Count == 0) _relationRestoreStateBySource.Remove(source);
            }

            if (sources.Count == 0)
            {
                _relationSourcesByTarget.Remove(target);
                if (_records.TryGetValue(target, out var targetRecord))
                {
                    targetRecord.RelationRestoreDenied = false;
                    targetRecord.Instance?.SetRelationSuppressed(false);
                }
            }
            else if (_records.TryGetValue(target, out var stillSuppressed))
            {
                stillSuppressed.Instance?.SetRelationSuppressed(true);
            }
        }

        private string CurrentStateToken()
            => _currentStateProvider != null ? _currentStateProvider() ?? string.Empty : string.Empty;

        private void ApplyRelationSuppression(WindowRecord record)
        {
            if (record == null) return;
            var suppressed = _relationSourcesByTarget.TryGetValue(record.ModuleName, out var sources) && sources.Count > 0;
            if (suppressed)
            {
                // 目标在来源窗口打开后才被创建，此刻记录状态并纳入同一套隐藏/恢复流程。
                foreach (var source in sources)
                {
                    if (!_relationRestoreStateBySource.TryGetValue(source, out var restoreState))
                    {
                        restoreState = new Dictionary<string, string>(StringComparer.Ordinal);
                        _relationRestoreStateBySource[source] = restoreState;
                    }
                    if (!restoreState.ContainsKey(record.ModuleName))
                        restoreState[record.ModuleName] = CurrentStateToken();
                }
            }
            record.Instance?.SetRelationSuppressed(suppressed, record.RelationRestoreDenied);
        }

        private void ApplyRelationOnClose(string moduleName)
        {
            _relationRestoreStateBySource.TryGetValue(moduleName, out var restoreState);
            _relations.TryGetValue(moduleName, out var relation);
            var targets = _relationSourcesByTarget
                .Where(pair => pair.Value.Contains(moduleName))
                .Select(pair => pair.Key)
                .ToArray();

            foreach (var target in targets)
            {
                var reopen = relation?.ReopenOnClose ?? relation?.CloseOnShow;
                var isSelectedForRestore = IsSelectedForRelationRestore(relation, reopen, target);
                var canRestore = isSelectedForRestore && restoreState != null &&
                                 restoreState.TryGetValue(target, out var stateAtHide) &&
                                 string.Equals(stateAtHide, CurrentStateToken(), StringComparison.Ordinal);

                if (!_relationSourcesByTarget.TryGetValue(target, out var sources)) continue;
                sources.Remove(moduleName);
                if (sources.Count == 0)
                {
                    _relationSourcesByTarget.Remove(target);
                    if (_records.TryGetValue(target, out var targetRecord))
                    {
                        targetRecord.RelationRestoreDenied = !canRestore;
                        targetRecord.Instance?.SetRelationSuppressed(false, !canRestore);
                    }
                }
                else if (_records.TryGetValue(target, out var targetRecord) && targetRecord.Instance != null)
                {
                    targetRecord.Instance.SetRelationSuppressed(true);
                }
            }

            _relationRestoreStateBySource.Remove(moduleName);
        }

        private bool IsSelectedForRelationRestore(UIWindowRelation relation, IReadOnlyList<string> reopen, string target)
        {
            if (relation?.CloseOnShow == null || reopen == null) return false;
            if (relation.CloseOnShow.Contains(target)) return reopen.Contains(target);

            var current = target;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (visited.Add(current) && _records.TryGetValue(current, out var record) &&
                   record.Attached && !string.IsNullOrEmpty(record.ParentModule))
            {
                current = record.ParentModule;
                if (relation.CloseOnShow.Contains(current)) return reopen.Contains(current);
            }

            return false;
        }

        private void CloseHierarchy(string moduleName)
        {
            if (string.IsNullOrEmpty(moduleName) || !_records.ContainsKey(moduleName)) return;

            var pending = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            pending.Push(moduleName);

            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current) || !_records.TryGetValue(current, out var record)) continue;

                ApplyRelationOnClose(current);
                record.Desired = WindowDesire.Close;
                if (record.Loading) record.CloseRequestedDuringLoad = true;

                if (_relations.TryGetValue(current, out var relation) && relation?.CloseChildren != null)
                    foreach (var child in relation.CloseChildren)
                        if (!string.IsNullOrEmpty(child)) pending.Push(child);

                // AttachChildren 的父子生命周期由管理器维护，父关闭时无需重复声明 CloseChildren。
                foreach (var attached in _records.Values)
                    if (attached.Attached && attached.ParentModule == current &&
                        attached.Desired == WindowDesire.Open)
                        pending.Push(attached.ModuleName);
            }

            _dirty = true;
        }

        private void HideHierarchy(string moduleName)
        {
            if (string.IsNullOrEmpty(moduleName) || !_records.ContainsKey(moduleName)) return;

            var pending = new Stack<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal);
            pending.Push(moduleName);

            while (pending.Count > 0)
            {
                var current = pending.Pop();
                if (!visited.Add(current) || !_records.TryGetValue(current, out var record)) continue;

                ApplyRelationOnClose(current);
                record.Instance?.Hide();

                if (_relations.TryGetValue(current, out var relation) && relation?.CloseChildren != null)
                    foreach (var child in relation.CloseChildren)
                        if (!string.IsNullOrEmpty(child)) pending.Push(child);

                foreach (var attached in _records.Values)
                    if (attached.Attached && attached.ParentModule == current &&
                        attached.Desired == WindowDesire.Open)
                        pending.Push(attached.ModuleName);
            }

            _dirty = true;
        }

        /// <summary>供 MCP 的 nova.ui_stack 使用：一次拿到三层状态快照。</summary>
        [GameApi("获取所有窗口的三层状态快照（期望/实例/可见）",
            Stability = ApiStability.Stable)]
        public IReadOnlyList<(string Module, string Desired, bool Instance, bool Visible, string State, int Order)>
            GetSnapshot()
        {
            return _records.Values
                .Where(r => r.Instance != null || r.Desired == WindowDesire.Open)
                .OrderBy(r => r.OpenSequence)
                .Select(r => (
                    r.ModuleName,
                    r.Desired.ToString(),
                    r.Instance != null,
                    r.Instance != null && r.Instance.IsVisible,
                    r.Instance?.State.ToString() ?? "None",
                    r.Instance?.SortingOrder ?? -1))
                .ToList();
        }

        /// <summary>
        /// 获取所有已创建窗口的排序诊断快照。
        ///
        /// 排序仍由管理器统一分配，调用方只能读取结果。该 API 主要供
        /// Editor 自测、MCP 和运行时诊断面板核对每个窗口的根 Canvas、
        /// 独立子 Canvas、SortingGroup 与自定义目标是否都跟随同一排序槽。
        /// </summary>
        [GameApi("获取所有窗口的排序诊断快照", Stability = ApiStability.Stable)]
        public IReadOnlyList<UIWindowSortingSnapshot> GetSortingSnapshots()
        {
            return _records.Values
                .Where(r => r.Instance != null && !r.Instance.IsDisposed)
                .OrderBy(r => r.OpenSequence)
                .Select(r => r.Instance.GetSortingSnapshot())
                .ToList();
        }

        // ────────────────────────────────────────────────────────────────
        // 每帧收敛
        // ────────────────────────────────────────────────────────────────

        /// <summary>
        /// 每帧收敛入口。
        /// </summary>
        /// <remarks>
        /// 没有窗口记录时立即返回。
        /// 收到状态变更请求时，直接执行完整收敛流程。
        ///
        /// 没有变更请求时，仍需检查可见性是否符合当前的遮挡规则。
        /// <see cref="HasVisibilityDrift"/> 先查找最高的全屏窗口排序值，
        /// 再结合手动隐藏和窗口关系，逐一比较期望与实际可见性。
        /// 例如，全屏遮挡解除后，下层窗口可能需要重新显示。
        ///
        /// 可见性一致时跳过排序和窗口操作。
        /// 发现差异时调用 <see cref="Converge"/>，
        /// 重新计算窗口顺序和可见性。
        /// </remarks>
        public void Tick(float deltaTime)
        {
            if (_records.Count == 0) return;

            if (!_dirty && !HasVisibilityDrift()) return;

            Converge();
        }

        /// <summary>
        /// 轻量一致性检查：有没有「该显示却没显示」或「该藏却没藏」的窗口。
        ///
        /// 只比对三个布尔量，不做排序、不碰 Transform，
        /// 即使 50 个窗口也只是一次线性扫描。
        /// </summary>
        private bool HasVisibilityDrift()
        {
            // 找当前全屏遮挡的层级分界（与 Converge 里的判断口径一致）
            var fullScreenIndex = int.MinValue;

            foreach (var record in _records.Values)
            {
                if (record.Desired != WindowDesire.Open) continue;
                if (record.Instance == null) continue;
                if (!record.Instance.IsFullScreen) continue;
                if (record.Instance.IsManuallyHidden || record.Instance.IsRelationSuppressed) continue;

                if (record.Instance.SortingOrder > fullScreenIndex)
                    fullScreenIndex = record.Instance.SortingOrder;
            }

            foreach (var record in _records.Values)
            {
                if (record.Desired != WindowDesire.Open) continue;
                if (record.Instance == null) continue;

                var instance = record.Instance;

                // 期望可见性：低于全屏分界且自身不是全屏 → 应被遮挡
                var hasFullScreen = fullScreenIndex != int.MinValue;
                var shouldShow = !hasFullScreen || instance.IsFullScreen || instance.SortingOrder >= fullScreenIndex;
                if (instance.IsManuallyHidden || instance.IsRelationSuppressed)
                    shouldShow = false;

                if (instance.IsVisible != shouldShow) return true;
            }

            return false;
        }

        private void Converge()
        {
            _dirty = false;

            using var span = Trace.Begin("ui.converge");
            var opened = 0;
            var closed = 0;
            var cached = 0;
            var reused = 0;

            // 1. 补开：期望打开但没有实例
            foreach (var record in _records.Values)
            {
                if (record.Desired != WindowDesire.Open) continue;
                if (record.Instance != null || record.Loading || record.LoadFailed) continue;

                // 1a. 命中缓存：直接复用隐藏的实例，不走加载流程。
                if (_cached.TryGetValue(record.ModuleName, out var hit))
                {
                    _cached.Remove(record.ModuleName);

                    record.Instance = hit.Instance;
                    record.Instance.BeginOpenCycle();
                    record.Instance.UpdateOpenArgs(record.Args ?? OpenArgs.Empty);
                    record.Loading = false;
                    record.Instance.SetManuallyHidden(record.RelationRestoreDenied);
                    ApplyRelationSuppression(record);
                    hit.Instance.Show();

                    opened++;
                    reused++;

                    NovaLog.Info(LogChannel.Ui, "ui.cache.hit",
                        new[] { new LogField("module", record.ModuleName) });

                    continue;
                }

                // 1b. 未命中：走正常加载
                StartLoad(record);
                opened++;
            }

            // 2. 关闭：期望关闭但还有实例（含加载中的取消）
            foreach (var record in _records.Values)
            {
                if (record.Desired != WindowDesire.Close) continue;

                // 异步加载中只发取消信号，并等待唯一的加载完成回调清理实例。
                // 提前把实例塞进缓存或清空 record 会让取消回调残留 Loading=true，
                // 随后的快速重开将永久无法启动新加载。
                if (record.Loading)
                {
                    record.Cts?.Cancel();
                    continue;
                }

                if (record.Instance == null) continue;

                record.Cts?.Cancel();

                // 缓存窗口：不销毁实例，只隐藏并转入缓存池。
                //
                // 为什么需要：高频开关的窗口（背包、聊天、设置）每次重建
                // 都要走一遍加载 + 绑定 + 布局，开一次几十毫秒。
                // 缓存后二次打开只是 SetActive(true)，接近零成本。
                //
                // 代价：实例常驻内存。所以只对 IsCached=true 的窗口生效，
                // 且超过缓存上限时按最久未用淘汰。
                if (record.Instance.IsCached)
                {
                    record.Instance.Hide();
                    record.Instance.CloseToCache();
                    _cached[record.ModuleName] = new CachedWindow
                    {
                        Instance = record.Instance,
                        UseOrder = ++_useCounter,
                    };

                    record.Instance = null;
                    closed++;
                    cached++;
                    InvokeCloseCallback(record.ModuleName);

                    continue;
                }

                record.Instance.CloseAndDisposeInternal();
                record.Instance = null;
                closed++;
                InvokeCloseCallback(record.ModuleName);
            }

            // 2b. 缓存淘汰：超出上限时移除最久未使用的
            TrimCache();

            // 3 & 4. 排序与全屏遮挡
            Recalculate();

            // 5. 防黑屏
            var visible = _records.Values.Count(r => r.Instance != null && r.Instance.IsVisible);
            if (visible == 0 && opened == 0)
                SafeCall.Run(() => OnNoVisibleWindow?.Invoke(), "ui.no_visible_window", LogChannel.Ui);

            foreach (var record in _records.Values)
                InvokeShowCallbackIfVisible(record.ModuleName);

            span.AddField("opened", opened);
            span.AddField("closed", closed);
            span.AddField("cached", cached);
            span.AddField("reused", reused);
            span.AddField("visible", visible);
            span.AddField("live", LiveWindowCount);

            // 只在有实际变化时打日志：收敛器每帧都跑，无变化时刷屏会淹没有用信息
            if (opened > 0 || closed > 0 || reused > 0)
            {
                NovaLog.Info(LogChannel.Ui, "ui.converge",
                    new[]
                    {
                        new LogField("opened", opened),
                        new LogField("closed", closed),
                        new LogField("cached", cached),
                        new LogField("reused", reused),
                        new LogField("visible", visible),
                        new LogField("live", LiveWindowCount),
                    });
            }

            _events?.Publish(new GameEvents.UiConverged(opened, closed, visible, LiveWindowCount));
        }

        /// <summary>
        /// 缓存淘汰：超出上限时移除最久未使用的实例。
        ///
        /// 用 LRU 而不是 FIFO：频繁开关的窗口（背包）应该留下，
        /// 一次性的窗口（活动弹窗）应该被淘汰。
        /// </summary>
        private void TrimCache()
        {
            if (_cached.Count <= MaxCachedWindows) return;

            var overflow = _cached.Count - MaxCachedWindows;

            var ordered = new List<KeyValuePair<string, CachedWindow>>(_cached);

            ordered.Sort((a, b) => a.Value.UseOrder.CompareTo(b.Value.UseOrder));

            for (var i = 0; i < overflow && i < ordered.Count; i++)
            {
                var kv = ordered[i];

                _cached.Remove(kv.Key);

                kv.Value.Instance?.DisposeInternal();

                NovaLog.Info(LogChannel.Ui, "ui.cache.evict",
                    new[] { new LogField("module", kv.Key) });
            }
        }

        /// <summary>清空缓存池（切场景 / 内存告警时调用）。</summary>
        public void ClearCache()
        {
            foreach (var kv in _cached)
                kv.Value.Instance?.DisposeInternal();

            if (_cached.Count > 0)
            {
                NovaLog.Info(LogChannel.Ui, "ui.cache.cleared",
                    new[] { new LogField("count", _cached.Count) });
            }

            _cached.Clear();
        }

        private void StartLoad(WindowRecord record)
        {
            record.Loading = true;
            record.LoadFailed = false;

            UIWindowBase instance;
            try
            {
                instance = record.Factory != null
                    ? record.Factory()
                    : (UIWindowBase)Activator.CreateInstance(record.WindowType);
                if (instance == null || instance.State != UIWindowState.None)
                    throw new InvalidOperationException("Window factory must return a fresh instance.");
            }
            catch (Exception ex)
            {
                record.Loading = false;
                record.LoadFailed = true;
            _showCallbacks.Remove(record.ModuleName);
            _closeCallbacks.Remove(record.ModuleName);
                NovaLog.Error(LogChannel.Ui, "ui.factory.failed",
                    new[] { new LogField("module", record.ModuleName), new LogField("error", ex.Message) });
                _events?.Publish(new GameEvents.WindowClosed(record.ModuleName));
                return;
            }
            instance.ModuleName = record.ModuleName;
            instance.EventBus = _events;
            instance.LegacyEventBus = _legacyEvents;
            instance.SetSortingTargetsChangedCallback(() =>
            {
                if (!_disposed) _dirty = true;
            });
            record.Instance = instance;
            instance.SetManuallyHidden(record.RelationRestoreDenied);
            ApplyRelationSuppression(record);
            var cts = new CancellationTokenSource();
            record.Cts = cts;
            record.CloseRequestedDuringLoad = false;
            var generation = ++record.LoadGeneration;

            LoadAndFinalizeAsync(record, instance, cts, generation).Forget();
        }

        private async UniTaskVoid LoadAndFinalizeAsync(WindowRecord record, UIWindowBase instance,
            CancellationTokenSource cts, int generation)
        {
            var result = OpenResult.Failed;
            try
            {
                result = await instance.LoadAsync(_assets, record.Args, cts.Token);
            }
            catch (Exception ex)
            {
                NovaLog.Error(LogChannel.Ui, "ui.load.finalize_exception",
                    new[] { new LogField("module", record.ModuleName), new LogField("error", ex.Message) });
            }

            var isCurrentLoad = record.LoadGeneration == generation && ReferenceEquals(record.Instance, instance);
            var closeRequestedDuringLoad = isCurrentLoad && record.CloseRequestedDuringLoad;
            if (isCurrentLoad) record.CloseRequestedDuringLoad = false;
            if (ReferenceEquals(record.Cts, cts)) record.Cts = null;
            cts.Dispose();

            if (!isCurrentLoad)
            {
                NovaLog.Info(LogChannel.Ui, "ui.load.discarded",
                    new[] { new LogField("module", record.ModuleName), new LogField("result", result.ToString()) });
                instance.DisposeInternal();
                return;
            }

            record.Loading = false;

            if (_disposed)
            {
                if (closeRequestedDuringLoad) instance.CloseAndDisposeInternal();
                else instance.DisposeInternal();
                record.Instance = null;
                return;
            }

            if (result != OpenResult.Ok)
            {
                NovaLog.Warn(LogChannel.Ui, "ui.load.aborted",
                    new[]
                    {
                        new LogField("module", record.ModuleName),
                        new LogField("result", result.ToString()),
                    });

                var wasExplicitlyClosed = result == OpenResult.Canceled && closeRequestedDuringLoad;
                if (wasExplicitlyClosed) instance.CloseAndDisposeInternal();
                else instance.DisposeInternal();
                record.Instance = null;
                if (result == OpenResult.Failed)
                {
                    record.LoadFailed = true;
                    _showCallbacks.Remove(record.ModuleName);
                    _closeCallbacks.Remove(record.ModuleName);
                }
                else if (wasExplicitlyClosed)
                {
                    InvokeCloseCallback(record.ModuleName);
                }
            }
            else if (closeRequestedDuringLoad || record.Desired == WindowDesire.Close)
            {
                // 资源加载与关闭信号竞态时，完成的实例也必须收回，不能短暂显示一帧。
                instance.CloseAndDisposeInternal();
                record.Instance = null;
                InvokeCloseCallback(record.ModuleName);
            }

            // 取消后若期间又收到 Open，下一次 Converge 会启动新 generation。
            _dirty = true;
        }

        private void Recalculate()
        {
            var alive = _records.Values
                .Where(r => r.Instance != null && r.Instance.IsAlive)
                .OrderBy(r => r.OpenSequence)
                .ToList();

            var aliveByName = alive.ToDictionary(r => r.ModuleName, StringComparer.Ordinal);
            var attachedByParent = new Dictionary<string, List<WindowRecord>>(StringComparer.Ordinal);
            var attachedNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in alive)
            {
                if (record.Attached && !string.IsNullOrEmpty(record.ParentModule) &&
                    aliveByName.ContainsKey(record.ParentModule))
                {
                    if (!attachedByParent.TryGetValue(record.ParentModule, out var children))
                    {
                        children = new List<WindowRecord>();
                        attachedByParent[record.ParentModule] = children;
                    }
                    children.Add(record);
                    attachedNames.Add(record.ModuleName);
                }
            }

            foreach (var children in attachedByParent.Values)
                children.Sort((a, b) => a.OpenSequence.CompareTo(b.OpenSequence));

            var assigned = new HashSet<string>(StringComparer.Ordinal);
            var sortingOrders = new Dictionary<string, int>(StringComparer.Ordinal);
            var previousLayerEnd = 0;
            var layers = (UILayer[])Enum.GetValues(typeof(UILayer));
            Array.Sort(layers, (a, b) => UILayerConfig.LayerRank(a).CompareTo(UILayerConfig.LayerRank(b)));

            // 按打开顺序排列存活窗口。每层独立预留 50 个主窗口槽，
            // 超出预留或附属项扩宽槽位时，后续窗口从 nextOrder 顺延，保持全局无碰撞。
            foreach (var layer in layers)
            {
                var nextOrder = Math.Max(UILayerConfig.SortingOrder(layer, 0),
                    previousLayerEnd + UILayerConfig.OrderInterval);
                var mainIndex = 0;

                var roots = alive.Where(r => r.Instance.Layer == layer && !attachedNames.Contains(r.ModuleName)).ToList();
                foreach (var root in roots)
                {
                    var rootOrder = Math.Max(UILayerConfig.SortingOrder(layer, mainIndex++), nextOrder);
                    sortingOrders[root.ModuleName] = rootOrder;
                    assigned.Add(root.ModuleName);

                    var childSlot = 0;
                    AssignAttachedChildren(root.ModuleName, rootOrder, attachedByParent,
                        assigned, sortingOrders, ref childSlot);
                    var slotCount = Math.Max(UILayerConfig.AttachedSlotsPerWindow, childSlot + 1);
                    nextOrder = rootOrder + slotCount * UILayerConfig.OrderInterval;
                }

                // 关系图若存在附属环且没有根节点，选打开最早者作为槽位根，防止不赋序。
                while (true)
                {
                    var orphan = alive.FirstOrDefault(r => r.Instance.Layer == layer && !assigned.Contains(r.ModuleName));
                    if (orphan == null) break;

                    var rootOrder = Math.Max(UILayerConfig.SortingOrder(layer, mainIndex++), nextOrder);
                    sortingOrders[orphan.ModuleName] = rootOrder;
                    assigned.Add(orphan.ModuleName);
                    var childSlot = 0;
                    AssignAttachedChildren(orphan.ModuleName, rootOrder, attachedByParent,
                        assigned, sortingOrders, ref childSlot);
                    var slotCount = Math.Max(UILayerConfig.AttachedSlotsPerWindow, childSlot + 1);
                    nextOrder = rootOrder + slotCount * UILayerConfig.OrderInterval;
                }

                if (mainIndex > 0) previousLayerEnd = nextOrder - UILayerConfig.OrderInterval;
            }

            // Unity stores Canvas/SortingGroup orders as signed shorts. Build one
            // mapping for every live window so compression never reverses the
            // cross-window order. All window render targets remain above UIRoot's
            // fixed 0/70/140/210 canvases.
            var logicalOrders = new List<int>();
            foreach (var record in alive)
            {
                if (!sortingOrders.TryGetValue(record.ModuleName, out var logicalOrder))
                    logicalOrder = record.Instance.SortingOrder;
                record.Instance.CollectNativeSortingOrders(logicalOrder, logicalOrders);
            }

            NativeSortingOrderMap nativeOrderMap = null;
            try
            {
                nativeOrderMap = NativeSortingOrderMapper.Create(logicalOrders,
                    UILayerConfig.MinWindowNativeSortingOrder,
                    UILayerConfig.MaxNativeSortingOrder);
            }
            catch (InvalidOperationException exception)
            {
                NovaLog.Error(LogChannel.Ui, "ui.sorting_order.mapping_capacity_exceeded",
                    new[]
                    {
                        new LogField("targetCount", logicalOrders.Count),
                        new LogField("capacity", UILayerConfig.MaxNativeSortingOrder -
                            UILayerConfig.MinWindowNativeSortingOrder + 1),
                        new LogField("error", exception.Message),
                    });
                // Keep the previous logical and native assignments together. Applying
                // only one side would make visibility and actual rendering disagree.
                return;
            }

            foreach (var record in alive)
            {
                if (!sortingOrders.TryGetValue(record.ModuleName, out var logicalOrder))
                    logicalOrder = record.Instance.SortingOrder;
                record.Instance.ApplySortingOrder(logicalOrder, nativeOrderMap);
            }

            // 最高排序值的全屏窗口压制它下面所有窗口。
            // 不能使用列表下标，因为不同大层的 sortingOrder 区间并不连续。
            var maxFullScreenOrder = int.MinValue;
            foreach (var record in alive)
                if (record.Instance.IsFullScreen && !record.Instance.IsManuallyHidden &&
                    !record.Instance.IsRelationSuppressed && record.Instance.SortingOrder > maxFullScreenOrder)
                    maxFullScreenOrder = record.Instance.SortingOrder;

            for (var i = 0; i < alive.Count; i++)
            {
                var record = alive[i];
                var shouldSuppress = maxFullScreenOrder != int.MinValue &&
                                     !record.Instance.IsFullScreen &&
                                     record.Instance.SortingOrder < maxFullScreenOrder;

                if (shouldSuppress == record.SuppressedByFullScreen) continue;

                record.SuppressedByFullScreen = shouldSuppress;

                record.Instance.SetFullScreenSuppressed(shouldSuppress);
            }
        }

        private static void AssignAttachedChildren(string parentModule, int rootOrder,
            IReadOnlyDictionary<string, List<WindowRecord>> attachedByParent,
            ISet<string> assigned, IDictionary<string, int> sortingOrders, ref int childSlot)
        {
            if (!attachedByParent.TryGetValue(parentModule, out var children)) return;

            foreach (var child in children)
            {
                if (!assigned.Add(child.ModuleName)) continue;
                childSlot++;
                sortingOrders[child.ModuleName] = rootOrder + childSlot * UILayerConfig.OrderInterval;
                AssignAttachedChildren(child.ModuleName, rootOrder, attachedByParent,
                    assigned, sortingOrders, ref childSlot);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            // 缓存池里的实例也要销毁，否则 GameObject 泄漏
            ClearCache();

            foreach (var record in _records.Values)
            {
                record.Cts?.Cancel();
                record.Cts?.Dispose();
                record.Cts = null;

                record.Instance?.CloseAndDisposeInternal();
                record.Instance = null;
            }

            _records.Clear();
        }
    }
}
