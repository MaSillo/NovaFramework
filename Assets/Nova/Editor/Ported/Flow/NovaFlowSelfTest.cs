#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Nova.Editor.Ported
{
    public static class NovaFlowSelfTest
    {
        [MenuItem("Nova/AI/Self-Test WMFlow Subset", false, 231)]
        public static void Run()
        {
            var failures = new List<string>();
            void Check(string name, bool ok) { if (!ok) failures.Add(name); }
            var graph = NovaFlow.Create();
            Check("default_plan", graph.Plan().Count == 1 && graph.Plan()[0] == FlowAction.Assets);
            Check("default_preview", graph.Preview().Contains("资源检查"));
            Check("reuse_nova_asset_nodes", NovaFlow.Describe(FlowAction.ValidateAssets).Contains("资源校验") && NovaFlow.Describe(FlowAction.Bundles).Contains("AssetBundle"));
            var layers = graph.Insert(1, FlowAction.Layers);
            Check("insert_layer", graph.Plan().Count == 2 && graph.Plan()[0] == FlowAction.Layers);
            Check("roundtrip", NovaFlow.Parse(JsonUtility.ToJson(graph)).Plan().Count == 2);
            graph.Remove(layers);
            Check("remove_node", graph.Plan().Count == 1);
            var cycle = NovaFlow.Create();
            cycle.nodes[0].next = cycle.nodes[0].id;
            try { cycle.Plan(); Check("cycle_rejected", false); } catch (InvalidDataException) { Check("cycle_rejected", true); }
            var unreachable = NovaFlow.Create();
            unreachable.nodes.Add(new FlowNode { id = 7, action = FlowAction.Layers, next = 0, position = Vector2.zero });
            try { unreachable.Plan(); Check("unreachable_rejected", false); } catch (InvalidDataException) { Check("unreachable_rejected", true); }
            var duplicate = NovaFlow.Create();
            duplicate.Insert(1, FlowAction.Layers);
            duplicate.Insert(1, FlowAction.Layers);
            try { duplicate.Plan(); Check("duplicate_rejected", false); } catch (InvalidDataException) { Check("duplicate_rejected", true); }
            const int total = 9;
            if (failures.Count == 0) Debug.Log($"[NovaFlowSelfTest] PASS {total}/{total}");
            else Debug.LogError($"[NovaFlowSelfTest] FAIL {total - failures.Count}/{total}\n - " + string.Join("\n - ", failures));
        }
    }
}
#endif
