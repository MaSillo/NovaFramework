#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using Nova.Editor.Build;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Ported
{
    public sealed class NovaFlowWindow : EditorWindow
    {
        private NovaFlow _graph = NovaFlow.Create();
        private string _path;
        private Vector2 _scroll;
        private FlowAction _insert = FlowAction.Layers;

        [MenuItem("Nova/AI/WMFlow Subset")]
        public static void Open() => GetWindow<NovaFlowWindow>("Nova WMFlow");

        private void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                if (GUILayout.Button("新建", EditorStyles.toolbarButton))
                {
                    _graph = NovaFlow.Create();
                    _path = null;
                }
                if (GUILayout.Button("打开", EditorStyles.toolbarButton)) OpenFile();
                if (GUILayout.Button("保存", EditorStyles.toolbarButton)) SaveFile(false);
                if (GUILayout.Button("另存", EditorStyles.toolbarButton)) SaveFile(true);
                GUILayout.Space(8);
                _insert = (FlowAction)EditorGUILayout.EnumPopup(_insert, EditorStyles.toolbarPopup, GUILayout.Width(110));
                if (GUILayout.Button("插入操作", EditorStyles.toolbarButton))
                {
                    try { _graph.InsertAction(_insert); }
                    catch (Exception ex) { EditorUtility.DisplayDialog("插入失败", ex.Message, "关闭"); }
                }
                if (GUILayout.Button("预览", EditorStyles.toolbarButton)) Preview();
                if (GUILayout.Button("执行", EditorStyles.toolbarButton)) Execute();
            }
            EditorGUILayout.LabelField(string.IsNullOrEmpty(_path) ? "未保存流程" : _path, EditorStyles.miniLabel);
            try
            {
                EditorGUILayout.HelpBox("执行顺序预览，仅 Bundles 节点会重建 AssetBundle。\n" + _graph.Preview(), MessageType.Info);
            }
            catch (Exception ex)
            {
                EditorGUILayout.HelpBox("流程无效：" + ex.Message, MessageType.Error);
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var node in _graph.nodes.Where(n => n != null).OrderBy(n => n.id))
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    GUILayout.Label("#" + node.id, GUILayout.Width(30));
                    GUILayout.Label(node.action.ToString(), EditorStyles.boldLabel, GUILayout.Width(105));
                    GUILayout.Label(NovaFlow.Describe(node.action), GUILayout.ExpandWidth(true));
                    if (node.action != FlowAction.Start && node.action != FlowAction.End &&
                        GUILayout.Button("删除", GUILayout.Width(46)))
                    {
                        _graph.Remove(node);
                        GUIUtility.ExitGUI();
                    }
                }
                EditorGUILayout.LabelField("  后继 → " + (node.next == 0 ? "<none>" : "#" + node.next), EditorStyles.miniLabel);
            }
            EditorGUILayout.EndScrollView();
        }

        private void Preview()
        {
            try { EditorUtility.DisplayDialog("NovaFlow 预览", _graph.Preview(), "关闭"); }
            catch (Exception ex) { EditorUtility.DisplayDialog("NovaFlow", ex.Message, "关闭"); }
        }

        private void Execute()
        {
            try
            {
                var target = EditorUserBuildSettings.activeBuildTarget;
                var plan = _graph.Plan();
                var description = _graph.Preview();
                string output = null;
                if (plan.Contains(FlowAction.Bundles))
                    description += "\n将重建并替换 " + AssetBundleBuilder.OutputFolder;
                if (plan.Contains(FlowAction.Build))
                {
                    output = ResolveOutput(target);
                    description += $"\n{target} · {PlayerBuilder.DefaultStartupScene} → {output}";
                }
                if (!EditorUtility.DisplayDialog("确认执行流程", description, "执行", "取消")) return;
                // AB 由显式 Bundles 节点负责，Player 节点不得隐式重复打包。
                var result = _graph.RunWithResult(target, requested =>
                    PlayerBuilder.BuildWithResult(requested, output, PlayerBuilder.DefaultScenes,
                        development: requested == BuildTarget.Android || requested == BuildTarget.WebGL));
                if (!result.Succeeded)
                    throw new InvalidDataException($"{NovaFlow.Describe(result.Action)}失败。{result.Error}\n" +
                        string.Join("\n", result.ActionResults.Select(item =>
                            $"{NovaFlow.Describe(item.Action)} {(item.Succeeded ? "成功" : "失败")} {item.DurationMs:F0}ms {item.Error}")));
                Debug.Log("[NovaFlow] 流程执行完成\n" + string.Join("\n", result.ActionResults.Select(item =>
                    $"{NovaFlow.Describe(item.Action)} 成功 {item.DurationMs:F0}ms")));
            }
            catch (Exception ex)
            {
                Debug.LogError("[NovaFlow] " + ex);
                EditorUtility.DisplayDialog("NovaFlow 执行失败", ex.Message, "关闭");
            }
        }

        private static string ResolveOutput(BuildTarget target)
        {
            switch (target)
            {
                case BuildTarget.Android: return PlayerBuilder.AndroidOutput;
                case BuildTarget.WebGL: return PlayerBuilder.WebGLOutput;
                case BuildTarget.StandaloneWindows:
                case BuildTarget.StandaloneWindows64:
                    return "Builds/Windows/NovaStartup-Release.exe";
                default: throw new NotSupportedException($"NovaFlow 尚未配置 {target} 的 Player 输出路径。");
            }
        }

        private void OpenFile()
        {
            var path = EditorUtility.OpenFilePanel("打开 NovaFlow", Application.dataPath, "json");
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                _graph = NovaFlow.Parse(File.ReadAllText(path));
                _path = path;
            }
            catch (Exception ex) { EditorUtility.DisplayDialog("打开失败", ex.Message, "关闭"); }
        }

        private void SaveFile(bool choose)
        {
            var path = choose || string.IsNullOrEmpty(_path)
                ? EditorUtility.SaveFilePanelInProject("保存 NovaFlow", "NovaFlow", "json", "选择 Assets 下的保存位置")
                : _path;
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                _graph.Plan();
                File.WriteAllText(path, JsonUtility.ToJson(_graph, true));
                AssetDatabase.Refresh();
                _path = path;
            }
            catch (Exception ex) { EditorUtility.DisplayDialog("保存失败", ex.Message, "关闭"); }
        }
    }
}
#endif
