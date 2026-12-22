#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.U2D;
using UnityEngine;
using UnityEngine.U2D;

namespace Nova.Editor.Build
{
    /// <summary>
    /// SpriteAtlas 的读取与重建封装。
    ///
    /// 踩过的坑（实测 Unity 2022.3.62f3c1）：
    ///   1. SpriteAtlas 没有公开的 GetPackables() 方法。
    ///   2. 也没有 m_Packables 序列化字段（数据在原生层，GetFields 返回空）。
    ///   3. Add()/Remove() 是 UnityEditor.U2D 的扩展方法，必须 using 该命名空间。
    ///
    /// 因此读取 packable 只有一个可靠途径：
    ///   AssetDatabase.GetDependencies(atlasPath, recursive:false)
    /// 它返回图集直接依赖的资源（即 packable），已实测可用。
    ///
    /// 注意：Add() 是异步生效的——调用后需 SaveAssets + Refresh，
    /// 立刻读 GetDependencies 才能看到结果。
    /// </summary>
    public static class SpriteAtlasAccess
    {
        /// <summary>
        /// 读取图集包含的资源路径。
        ///
        /// recursive:false 只拿直接依赖，避免把图片自身引用的贴图算进来。
        /// </summary>
        public static List<string> GetPackablePaths(SpriteAtlas atlas)
        {
            var result = new List<string>();

            if (atlas == null) return result;

            var atlasPath = AssetDatabase.GetAssetPath(atlas);

            if (string.IsNullOrEmpty(atlasPath)) return result;

            var deps = AssetDatabase.GetDependencies(atlasPath, false);

            foreach (var dep in deps)
            {
                if (string.IsNullOrEmpty(dep)) continue;
                if (string.Equals(dep, atlasPath, StringComparison.OrdinalIgnoreCase)) continue;
                if (dep.EndsWith(".spriteatlas", StringComparison.OrdinalIgnoreCase)) continue;

                result.Add(dep);
            }

            return result;
        }

        /// <summary>读取图集包含的资源对象。</summary>
        public static List<UnityEngine.Object> GetPackables(SpriteAtlas atlas)
        {
            var result = new List<UnityEngine.Object>();

            foreach (var path in GetPackablePaths(atlas))
            {
                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);

                if (obj != null) result.Add(obj);
            }

            return result;
        }

        /// <summary>
        /// 重建图集内容：先清空再装入。
        ///
        /// 已包含的资源会被跳过，避免无谓的 Remove/Add 触发重新导入。
        /// </summary>
        public static void ResetPackables(SpriteAtlas atlas, IEnumerable<UnityEngine.Object> objects)
        {
            if (atlas == null) return;

            var existing = GetPackablePaths(atlas);
            var toAdd = new List<UnityEngine.Object>();

            if (objects != null)
            {
                foreach (var o in objects)
                {
                    if (o == null) continue;

                    var path = AssetDatabase.GetAssetPath(o);

                    // 已在图集里就不重复添加
                    if (!string.IsNullOrEmpty(path) && existing.Contains(path)) continue;

                    toAdd.Add(o);
                }
            }

            // 清掉图集里有但不在目标列表中的
            var removals = new List<UnityEngine.Object>();

            foreach (var path in existing)
            {
                var keep = false;

                if (objects != null)
                {
                    foreach (var o in objects)
                    {
                        if (o == null) continue;

                        if (string.Equals(AssetDatabase.GetAssetPath(o), path, StringComparison.Ordinal))
                        {
                            keep = true;
                            break;
                        }
                    }
                }

                if (keep) continue;

                var obj = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
                if (obj != null) removals.Add(obj);
            }

            if (removals.Count > 0) atlas.Remove(removals.ToArray());

            if (toAdd.Count > 0) atlas.Add(toAdd.ToArray());

            EditorUtility.SetDirty(atlas);
        }

        /// <summary>图集里实际的精灵数量（由 Unity 烘焙后统计）。</summary>
        public static int GetSpriteCount(SpriteAtlas atlas) => atlas != null ? atlas.spriteCount : 0;

        /// <summary>诊断字符串。</summary>
        public static string Describe(SpriteAtlas atlas)
        {
            if (atlas == null) return "atlas=null";

            var paths = GetPackablePaths(atlas);

            return $"packables={paths.Count} sprites={GetSpriteCount(atlas)}";
        }
    }
}
#endif