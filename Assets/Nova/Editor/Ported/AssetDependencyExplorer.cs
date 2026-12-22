#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Ported
{
    /// <summary>
    /// AssetDatabase-based dependency and reverse-reference browser. It uses the
    /// built-in dependency graph without changing serialization mode, scanning raw GUID text,
    /// or copying project files to a hard-coded directory.
    /// </summary>
    public sealed class AssetDependencyExplorer : EditorWindow
    {
        private UnityEngine.Object _root;
        private Vector2 _scroll;
        private string _filter = string.Empty;
        private bool _includeTransitive = true;
        private bool _scanPackages;
        private bool _scanning;
        private int _scanIndex;
        private string[] _candidates = Array.Empty<string>();
        private readonly List<string> _outgoing = new List<string>();
        private readonly List<string> _incoming = new List<string>();
        private readonly List<string> _errors = new List<string>();
        private string _selectedPath;

        [MenuItem("Nova/Resources/Dependency Explorer", false, 210)]
        public static void Open()
        {
            var window = GetWindow<AssetDependencyExplorer>("Asset Dependencies");
            window.minSize = new Vector2(500, 360);
            window.UseSelectionIfValid();
        }

        private void OnEnable()
        {
            UseSelectionIfValid();
        }

        private void OnDisable()
        {
            StopScan();
        }

        private void UseSelectionIfValid()
        {
            var path = AssetDatabase.GetAssetPath(Selection.activeObject);
            if (!string.IsNullOrEmpty(path))
            {
                _root = Selection.activeObject;
                _selectedPath = path;
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.HelpBox(
                "查看选中资源的直接/传递依赖，并扫描哪些 Prefab、Scene、Material、Animator Controller 或 ScriptableObject 引用了它。扫描只读，不改变序列化模式、不复制或修改资产。",
                MessageType.Info);

            using (new EditorGUILayout.HorizontalScope())
            {
                var next = (UnityEngine.Object)EditorGUILayout.ObjectField("目标资源", _root, typeof(UnityEngine.Object), false);
                if (next != _root)
                {
                    _root = next;
                    _selectedPath = AssetDatabase.GetAssetPath(_root);
                    ClearResults();
                }
                if (GUILayout.Button("使用当前选中", GUILayout.Width(105)))
                {
                    UseSelectionIfValid();
                    ClearResults();
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                _includeTransitive = EditorGUILayout.ToggleLeft("包含传递依赖", _includeTransitive, GUILayout.Width(120));
                _scanPackages = EditorGUILayout.ToggleLeft("包含 Packages", _scanPackages, GUILayout.Width(120));
                GUILayout.FlexibleSpace();
                using (new EditorGUI.DisabledScope(_scanning || string.IsNullOrEmpty(_selectedPath)))
                    if (GUILayout.Button("分析", GUILayout.Width(90))) Analyze();
                using (new EditorGUI.DisabledScope(_scanning || _incoming.Count + _outgoing.Count == 0))
                    if (GUILayout.Button("导出 CSV", GUILayout.Width(90))) ExportCsv();
            }

            if (_scanning)
            {
                var progress = _candidates.Length == 0 ? 0 : (float)_scanIndex / _candidates.Length;
                EditorGUILayout.HelpBox($"正在检查引用 {_scanIndex}/{_candidates.Length}… 可取消，不会改动资源。", MessageType.None);
                EditorGUI.ProgressBar(EditorGUILayout.GetControlRect(false, 18), progress, "扫描反向引用");
                if (GUILayout.Button("取消扫描")) StopScan();
            }

            if (!string.IsNullOrEmpty(_selectedPath))
                EditorGUILayout.LabelField("路径", _selectedPath, EditorStyles.miniLabel);

            _filter = EditorGUILayout.TextField("筛选", _filter);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            DrawSection("直接 / 传递依赖", _outgoing);
            DrawSection("引用此资源的资产", _incoming);
            if (_errors.Count > 0)
            {
                EditorGUILayout.Space(8);
                EditorGUILayout.LabelField($"扫描提示（{_errors.Count}）", EditorStyles.boldLabel);
                foreach (var error in _errors.Take(30)) EditorGUILayout.HelpBox(error, MessageType.Warning);
                if (_errors.Count > 30) EditorGUILayout.LabelField($"另有 {_errors.Count - 30} 条提示。", EditorStyles.miniLabel);
            }
            EditorGUILayout.EndScrollView();
        }

        private void Analyze()
        {
            ClearResults();
            _selectedPath = AssetDatabase.GetAssetPath(_root);
            if (string.IsNullOrEmpty(_selectedPath))
            {
                _errors.Add("目标不是 Project 中的资源。请从 Project 窗口选择一个资产。");
                return;
            }
            if (AssetDatabase.IsValidFolder(_selectedPath))
            {
                _errors.Add("目标是文件夹。请从 Project 窗口选择具体资源，再分析它的依赖。");
                return;
            }

            try
            {
                var dependencies = AssetDatabase.GetDependencies(_selectedPath, _includeTransitive);
                foreach (var path in dependencies)
                    if (!string.Equals(path, _selectedPath, StringComparison.OrdinalIgnoreCase)) _outgoing.Add(path);
                _outgoing.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                _errors.Add($"无法读取依赖关系：{ex.Message}");
            }

            _candidates = AssetDatabase.GetAllAssetPaths()
                .Where(IsReferenceCandidate)
                .Where(path => _scanPackages || path.StartsWith("Assets/", StringComparison.Ordinal))
                .Where(path => !string.Equals(path, _selectedPath, StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            if (_candidates.Length == 0)
            {
                Repaint();
                return;
            }

            _scanning = true;
            _scanIndex = 0;
            EditorApplication.update += ScanBatch;
        }

        private void ScanBatch()
        {
            if (!_scanning) return;
            const int batchSize = 12;
            var stopAt = Math.Min(_scanIndex + batchSize, _candidates.Length);

            try
            {
                while (_scanIndex < stopAt)
                {
                    var candidate = _candidates[_scanIndex++];
                    try
                    {
                        var dependencies = AssetDatabase.GetDependencies(candidate, _includeTransitive);
                        if (ContainsDependency(dependencies, _selectedPath))
                            _incoming.Add(candidate);
                    }
                    catch (Exception ex)
                    {
                        _errors.Add($"跳过 {candidate}，依赖读取失败：{ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                _errors.Add($"扫描中断：{ex.Message}");
                StopScan();
            }

            if (_scanIndex >= _candidates.Length) StopScan();
            Repaint();
        }

        private void StopScan()
        {
            EditorApplication.update -= ScanBatch;
            if (_scanning && _scanIndex < _candidates.Length)
                _errors.Add($"用户取消扫描，已检查 {_scanIndex}/{_candidates.Length} 个候选资源。当前结果为部分结果。");
            _scanning = false;
            EditorUtility.ClearProgressBar();
            Repaint();
        }

        internal static bool IsReferenceCandidate(string path)
        {
            if (string.IsNullOrEmpty(path) || path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase)) return false;
            var extension = Path.GetExtension(path).ToLowerInvariant();
            switch (extension)
            {
                case ".prefab": case ".unity": case ".mat": case ".asset":
                case ".controller": case ".anim": case ".overridecontroller":
                case ".spriteatlas": case ".playable": case ".mask":
                    return true;
                default:
                    return false;
            }
        }

        internal static bool ContainsDependency(IEnumerable<string> dependencies, string targetPath)
        {
            return dependencies != null && dependencies.Any(path =>
                string.Equals(path, targetPath, StringComparison.OrdinalIgnoreCase));
        }

        internal static string Csv(string value) => "\"" + (value ?? string.Empty).Replace("\"", "\"\"") + "\"";

        private void DrawSection(string title, List<string> paths)
        {
            EditorGUILayout.Space(8);
            EditorGUILayout.LabelField($"{title}（{paths.Count}）", EditorStyles.boldLabel);
            var visible = paths.Where(path => string.IsNullOrEmpty(_filter) || path.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            foreach (var path in visible)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    var asset = AssetDatabase.LoadMainAssetAtPath(path);
                    if (GUILayout.Button(path, EditorStyles.linkLabel))
                    {
                        if (asset != null) { Selection.activeObject = asset; EditorGUIUtility.PingObject(asset); }
                        else _errors.Add($"找不到资源对象：{path}");
                    }
                    GUILayout.Label(asset == null ? "缺失" : asset.GetType().Name, EditorStyles.miniLabel, GUILayout.Width(130));
                }
            }
            if (visible.Count == 0) EditorGUILayout.LabelField(paths.Count == 0 ? "无" : "没有符合筛选条件的结果。", EditorStyles.miniLabel);
        }

        private void ExportCsv()
        {
            var file = EditorUtility.SaveFilePanel("导出资源依赖", "", "asset-dependencies.csv", "csv");
            if (string.IsNullOrEmpty(file)) return;
            try
            {
                var sb = new StringBuilder("关系,资源路径\r\n");
                foreach (var path in _outgoing) sb.Append("依赖,").Append(Csv(path)).Append("\r\n");
                foreach (var path in _incoming) sb.Append("被引用,").Append(Csv(path)).Append("\r\n");
                File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
                EditorUtility.RevealInFinder(file);
            }
            catch (Exception ex) { Debug.LogError($"[Nova/EditorTools] CSV 导出失败：{ex}"); }
        }

        private void ClearResults()
        {
            StopScan();
            _outgoing.Clear(); _incoming.Clear(); _errors.Clear(); _candidates = Array.Empty<string>(); _scanIndex = 0;
        }
    }
}
#endif
