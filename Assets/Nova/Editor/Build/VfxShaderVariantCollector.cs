#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.PackageManager;
using PackageManagerInfo = UnityEditor.PackageManager.PackageInfo;
using UnityEngine;
using UnityEngine.Rendering;

namespace Nova.Editor.Build
{
    /// <summary>
    /// Generates a deterministic baseline ShaderVariantCollection from materials referenced by
    /// particle and trail prefabs. It captures material keyword states and pass types that can be
    /// inferred from ShaderLab LightMode tags. Runtime keyword combinations still need explicit
    /// representative capture or a project-specific collection.
    /// </summary>
    public static class VfxShaderVariantCollector
    {
        private const string GeneratedRoot = "Assets/Nova/Generated/Rendering/ShaderVariants";
        private static readonly Regex LightModeRegex = new Regex(
            "\\\"LightMode\\\"\\s*=\\s*\\\"(?<mode>[^\\\"]+)\\\"",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex RenderPipelineRegex = new Regex(
            "\\\"RenderPipeline\\\"\\s*=\\s*\\\"(?<pipeline>[^\\\"]*)\\\"",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public sealed class CollectionResult
        {
            public int VfxPrefabs;
            public int Materials;
            public int Shaders;
            public int VariantsAdded;
            public int UnresolvedShaders;
        }

        public static string GeneratedRootPath(bool scriptablePipeline)
        {
            return GeneratedRoot + "/NovaVfxVariants_" +
                   (scriptablePipeline ? "ScriptableRenderPipeline" : "BuiltIn") + ".shadervariants";
        }

        [MenuItem("Nova/Rendering/Collect VFX Shader Variants")]
        public static void CollectProjectVfx()
        {
            var scriptablePipeline = GraphicsSettings.currentRenderPipeline != null;
            var pipelineName = scriptablePipeline ? "ScriptableRenderPipeline" : "BuiltIn";
            var outputDirectory = GeneratedRoot;
            if (!AssetDatabase.IsValidFolder("Assets/Nova/Generated"))
                AssetDatabase.CreateFolder("Assets/Nova", "Generated");
            if (!AssetDatabase.IsValidFolder("Assets/Nova/Generated/Rendering"))
                AssetDatabase.CreateFolder("Assets/Nova/Generated", "Rendering");
            if (!AssetDatabase.IsValidFolder(outputDirectory))
                AssetDatabase.CreateFolder("Assets/Nova/Generated/Rendering", "ShaderVariants");

            var outputPath = GeneratedRootPath(scriptablePipeline);
            var collection = AssetDatabase.LoadAssetAtPath<ShaderVariantCollection>(outputPath);
            if (!collection)
            {
                collection = new ShaderVariantCollection { name = "NovaVfxVariants_" + pipelineName };
                AssetDatabase.CreateAsset(collection, outputPath);
            }

            // The generated file is owned by this command. Hand-authored variants belong in a separate SVC.
            collection.Clear();
            var paths = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(path => !string.IsNullOrEmpty(path))
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            var result = Collect(paths, collection, scriptablePipeline);
            EditorUtility.SetDirty(collection);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Nova] VFX Shader Variant collection generated at {outputPath}. " +
                      $"VFX prefabs {result.VfxPrefabs}, materials {result.Materials}, shaders {result.Shaders}, " +
                      $"variants added {result.VariantsAdded}, unresolved shaders {result.UnresolvedShaders}. " +
                      "Runtime keyword states outside prefab materials need additional capture.");
            Selection.activeObject = collection;
            EditorGUIUtility.PingObject(collection);
        }

        /// <summary>Collects matching variants from the supplied prefab asset paths into an existing collection.</summary>
        public static CollectionResult Collect(IEnumerable<string> prefabPaths,
            ShaderVariantCollection collection, bool scriptablePipeline)
            => Collect(prefabPaths, collection, scriptablePipeline,
                scriptablePipeline ? GetCurrentRenderPipelineTag() : null);

        /// <summary>
        /// Collects variants for the requested render pipeline. Pass a ShaderLab RenderPipeline
        /// tag such as "UniversalPipeline" or "HDRenderPipeline" for a scriptable pipeline.
        /// A null tag selects Built-in when scriptablePipeline is false. For an unknown SRP tag,
        /// only generic SubShaders are inspected and the result reports that limitation.
        /// </summary>
        public static CollectionResult Collect(IEnumerable<string> prefabPaths,
            ShaderVariantCollection collection, bool scriptablePipeline, string renderPipelineTag)
        {
            if (prefabPaths == null) throw new ArgumentNullException(nameof(prefabPaths));
            if (!collection) throw new ArgumentNullException(nameof(collection));

            var result = new CollectionResult();
            var seenMaterials = new HashSet<int>();
            var seenShaders = new HashSet<int>();
            var seenVariants = new HashSet<string>(StringComparer.Ordinal);

            foreach (var path in prefabPaths.Where(path => !string.IsNullOrWhiteSpace(path))
                         .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(path => path, StringComparer.Ordinal))
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (!prefab) continue;
                var hasVfx = prefab.GetComponentInChildren<ParticleSystem>(true) != null ||
                             prefab.GetComponentInChildren<TrailRenderer>(true) != null;
                if (!hasVfx) continue;
                result.VfxPrefabs++;

                foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
                foreach (var material in renderer.sharedMaterials)
                {
                    if (!material || !material.shader)
                    {
                        result.UnresolvedShaders++;
                        continue;
                    }
                    if (seenMaterials.Add(material.GetInstanceID())) result.Materials++;
                    seenShaders.Add(material.shader.GetInstanceID());

                    var keywords = (material.shaderKeywords ?? Array.Empty<string>())
                        .Where(keyword => !string.IsNullOrWhiteSpace(keyword))
                        .Distinct(StringComparer.Ordinal)
                        .OrderBy(keyword => keyword, StringComparer.Ordinal)
                        .ToArray();
                    var expected = GetExpectedVariants(material, scriptablePipeline, renderPipelineTag, out var inferenceNote);
                    if (!string.IsNullOrEmpty(inferenceNote))
                    {
                        result.UnresolvedShaders++;
                        Debug.LogWarning($"[Nova] VFX shader pass coverage for '{material.shader.name}' is partial: " +
                                         inferenceNote, material);
                    }
                    foreach (var variant in expected)
                    {
                        var variantKey = material.shader.GetInstanceID() + "|" + variant.passType + "|" + string.Join(";", keywords);
                        if (!seenVariants.Add(variantKey)) continue;
                        try
                        {
                            if (collection.Add(variant)) result.VariantsAdded++;
                        }
                        catch (Exception exception)
                        {
                            result.UnresolvedShaders++;
                            Debug.LogWarning($"[Nova] Cannot add VFX shader variant for '{material.shader.name}' " +
                                             $"({variant.passType}, {string.Join(",", keywords)}): {exception.Message}", material);
                        }
                    }
                }
            }

            result.Shaders = seenShaders.Count;
            return result;
        }

        public static IEnumerable<ShaderVariantCollection.ShaderVariant> GetExpectedVariants(Material material,
            bool scriptablePipeline) => GetExpectedVariants(material, scriptablePipeline,
                scriptablePipeline ? GetCurrentRenderPipelineTag() : null, out _);

        public static IEnumerable<ShaderVariantCollection.ShaderVariant> GetExpectedVariants(Material material,
            bool scriptablePipeline, out string inferenceNote) => GetExpectedVariants(material,
                scriptablePipeline, scriptablePipeline ? GetCurrentRenderPipelineTag() : null, out inferenceNote);

        /// <summary>
        /// Infers pass types for a specific ShaderLab render-pipeline tag. For an SRP, SubShaders
        /// with that exact tag take precedence. Untagged SubShaders are considered only when no
        /// exact-tag SubShader exists. Built-in considers untagged SubShaders only.
        /// </summary>
        public static IEnumerable<ShaderVariantCollection.ShaderVariant> GetExpectedVariants(Material material,
            bool scriptablePipeline, string renderPipelineTag, out string inferenceNote)
        {
            inferenceNote = string.Empty;
            if (!material || !material.shader)
            {
                inferenceNote = "Material or Shader is missing.";
                return Array.Empty<ShaderVariantCollection.ShaderVariant>();
            }
            var keywords = (material.shaderKeywords ?? Array.Empty<string>())
                .Where(keyword => !string.IsNullOrWhiteSpace(keyword))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(keyword => keyword, StringComparer.Ordinal)
                .ToArray();
            var variants = new List<ShaderVariantCollection.ShaderVariant>();
            var passTypes = ResolvePassTypes(material.shader, scriptablePipeline, renderPipelineTag, out inferenceNote);
            foreach (var passType in passTypes)
            {
                ShaderVariantCollection.ShaderVariant variant;
                try { variant = new ShaderVariantCollection.ShaderVariant(material.shader, passType, keywords); }
                catch (Exception exception)
                {
                    inferenceNote = AppendNote(inferenceNote,
                        $"PassType {passType} could not create a ShaderVariant ({exception.GetType().Name}: {exception.Message}).");
                    continue;
                }
                variants.Add(variant);
            }
            return variants;
        }

        private static PassType[] ResolvePassTypes(Shader shader, bool scriptablePipeline,
            string renderPipelineTag, out string inferenceNote)
        {
            var passTypes = new SortedSet<PassType>();
            inferenceNote = string.Empty;
            var path = AssetDatabase.GetAssetPath(shader);
            string source = null;
            if (!string.IsNullOrEmpty(path) && path.EndsWith(".shader", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var absolutePath = ResolveShaderSourcePath(path);
                    if (File.Exists(absolutePath))
                        source = File.ReadAllText(absolutePath);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            if (source == null)
            {
                // A fallback candidate keeps the workflow useful for generated and internal
                // shaders, but the audit must surface that the source could not be inspected.
                passTypes.Add(scriptablePipeline ? PassType.ScriptableRenderPipelineDefaultUnlit : PassType.Normal);
                inferenceNote = "ShaderLab source is unavailable. A pipeline default pass candidate was used, " +
                                "so this collection does not prove the actual pass or Player compilation.";
                return passTypes.ToArray();
            }

            var subShaders = ParseSubShaders(source);
            var selectedSubShaders = SelectSubShaders(subShaders, scriptablePipeline, renderPipelineTag,
                out var selectionNote);
            inferenceNote = AppendNote(inferenceNote, selectionNote);
            var unmapped = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var passCount = 0;
            foreach (var subShader in selectedSubShaders)
            foreach (var pass in subShader.Passes)
            {
                passCount++;
                var headerEnd = FindFirstKeyword(source, new[] { "HLSLPROGRAM", "CGPROGRAM" },
                    pass.OpenBrace + 1, pass.CloseBrace);
                var header = source.Substring(pass.OpenBrace + 1,
                    (headerEnd < 0 ? pass.CloseBrace : headerEnd) - pass.OpenBrace - 1);
                header = StripComments(header);
                var lightModes = LightModeRegex.Matches(header);
                if (lightModes.Count == 0)
                {
                    passTypes.Add(scriptablePipeline
                        ? PassType.ScriptableRenderPipelineDefaultUnlit
                        : PassType.Normal);
                    continue;
                }
                foreach (Match match in lightModes)
                {
                    var lightMode = match.Groups["mode"].Value;
                    if (IsEditorOnlyLightMode(lightMode)) continue;
                    var passType = MapLightMode(lightMode, scriptablePipeline);
                    if (passType.HasValue) passTypes.Add(passType.Value);
                    else unmapped.Add(lightMode);
                }
            }

            if (passCount == 0 && unmapped.Count == 0)
            {
                if (selectedSubShaders.Count == 0)
                    inferenceNote = AppendNote(inferenceNote, "No SubShader matches the requested render pipeline.");
                else
                {
                    passTypes.Add(scriptablePipeline
                        ? PassType.ScriptableRenderPipelineDefaultUnlit
                        : PassType.Normal);
                    inferenceNote = AppendNote(inferenceNote,
                        "Selected SubShader has no directly inspectable Pass block. A pipeline default pass candidate was used.");
                }
            }
            else if (unmapped.Count > 0)
            {
                inferenceNote = "These LightMode tags have no ShaderVariantCollection PassType mapping: " +
                                string.Join(", ", unmapped) + ". Their variants are not audited.";
            }
            if (passTypes.Count == 0 && unmapped.Count > 0)
                inferenceNote = AppendNote(inferenceNote, "No supported pass variant could be constructed from this source.");
            return passTypes.ToArray();
        }

        private sealed class ShaderLabBlock
        {
            public int OpenBrace;
            public int CloseBrace;
        }

        private sealed class ParsedSubShader
        {
            public string RenderPipelineTag;
            public readonly List<ShaderLabBlock> Passes = new List<ShaderLabBlock>();
        }

        private static List<ParsedSubShader> ParseSubShaders(string source)
        {
            var result = new List<ParsedSubShader>();
            var searchIndex = 0;
            while (TryFindBlock(source, "SubShader", searchIndex, source.Length, out var subShader, out var nextIndex))
            {
                var parsed = new ParsedSubShader();
                var tagBlock = FindDirectChildBlock(source, subShader, "Tags");
                if (tagBlock != null)
                {
                    var tagText = StripComments(source.Substring(tagBlock.OpenBrace + 1,
                        tagBlock.CloseBrace - tagBlock.OpenBrace - 1));
                    var tagMatch = RenderPipelineRegex.Match(tagText);
                    if (tagMatch.Success) parsed.RenderPipelineTag = tagMatch.Groups["pipeline"].Value.Trim();
                }
                parsed.Passes.AddRange(FindDirectChildBlocks(source, subShader, "Pass"));
                result.Add(parsed);
                searchIndex = nextIndex;
            }
            return result;
        }

        private static List<ParsedSubShader> SelectSubShaders(IReadOnlyList<ParsedSubShader> subShaders,
            bool scriptablePipeline, string renderPipelineTag, out string selectionNote)
        {
            selectionNote = string.Empty;
            if (!scriptablePipeline)
            {
                var builtIn = subShaders.Where(subShader => string.IsNullOrEmpty(subShader.RenderPipelineTag)).ToList();
                if (builtIn.Count == 0 && subShaders.Count > 0)
                    selectionNote = "No Built-in-compatible untagged SubShader was found. Pipeline-tagged SRP SubShaders were skipped.";
                return builtIn;
            }

            if (string.IsNullOrWhiteSpace(renderPipelineTag))
            {
                selectionNote = "The active SRP tag could not be identified. Only untagged generic SubShaders were inspected.";
                return subShaders.Where(subShader => string.IsNullOrEmpty(subShader.RenderPipelineTag)).ToList();
            }

            var matching = subShaders.Where(subShader => string.Equals(subShader.RenderPipelineTag,
                renderPipelineTag.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (matching.Count > 0) return matching;

            var generic = subShaders.Where(subShader => string.IsNullOrEmpty(subShader.RenderPipelineTag)).ToList();
            if (generic.Count > 0)
            {
                selectionNote = $"No SubShader tagged '{renderPipelineTag}' was found. Untagged generic SubShaders were used as fallback.";
                return generic;
            }

            if (subShaders.Count > 0)
                selectionNote = $"No SubShader tagged '{renderPipelineTag}' or untagged fallback was found.";
            return generic;
        }

        private static List<ShaderLabBlock> FindDirectChildBlocks(string source, ShaderLabBlock parent, string keyword)
        {
            var result = new List<ShaderLabBlock>();
            var depth = 1;
            var index = parent.OpenBrace + 1;
            while (index < parent.CloseBrace)
            {
                if (TryReadComment(source, ref index, parent.CloseBrace) || TryReadQuotedString(source, ref index, parent.CloseBrace))
                    continue;
                if (source[index] == '{') { depth++; index++; continue; }
                if (source[index] == '}') { depth--; index++; continue; }
                if (depth == 1 && IsKeywordAt(source, keyword, index, parent.CloseBrace) &&
                    TryFindBlock(source, keyword, index, parent.CloseBrace, out var block, out var nextIndex))
                {
                    result.Add(block);
                    index = nextIndex;
                    continue;
                }
                index++;
            }
            return result;
        }

        private static ShaderLabBlock FindDirectChildBlock(string source, ShaderLabBlock parent, string keyword)
            => FindDirectChildBlocks(source, parent, keyword).FirstOrDefault();

        private static bool TryFindBlock(string source, string keyword, int startIndex, int endIndex,
            out ShaderLabBlock block, out int nextIndex)
        {
            block = null;
            nextIndex = endIndex;
            var keywordIndex = FindKeyword(source, keyword, startIndex, endIndex);
            while (keywordIndex >= 0)
            {
                var openBrace = keywordIndex + keyword.Length;
                while (openBrace < endIndex && char.IsWhiteSpace(source[openBrace])) openBrace++;
                if (openBrace < endIndex && source[openBrace] == '{')
                {
                    var closeBrace = FindMatchingBrace(source, openBrace, endIndex);
                    if (closeBrace >= 0)
                    {
                        block = new ShaderLabBlock { OpenBrace = openBrace, CloseBrace = closeBrace };
                        nextIndex = closeBrace + 1;
                        return true;
                    }
                    return false;
                }
                keywordIndex = FindKeyword(source, keyword, keywordIndex + keyword.Length, endIndex);
            }
            return false;
        }

        private static int FindFirstKeyword(string source, IEnumerable<string> keywords, int startIndex, int endIndex)
        {
            var first = -1;
            foreach (var keyword in keywords)
            {
                var found = FindKeyword(source, keyword, startIndex, endIndex);
                if (found >= 0 && (first < 0 || found < first)) first = found;
            }
            return first;
        }

        private static int FindKeyword(string source, string keyword, int startIndex, int endIndex)
        {
            var index = Math.Max(0, startIndex);
            endIndex = Math.Min(source.Length, endIndex);
            while (index < endIndex)
            {
                if (TryReadComment(source, ref index, endIndex) || TryReadQuotedString(source, ref index, endIndex))
                    continue;
                if (IsKeywordAt(source, keyword, index, endIndex)) return index;
                index++;
            }
            return -1;
        }

        private static bool IsKeywordAt(string source, string keyword, int index, int endIndex)
        {
            if (index + keyword.Length > endIndex ||
                string.Compare(source, index, keyword, 0, keyword.Length, StringComparison.OrdinalIgnoreCase) != 0)
                return false;
            var before = index == 0 ? '\0' : source[index - 1];
            var afterIndex = index + keyword.Length;
            var after = afterIndex >= endIndex ? '\0' : source[afterIndex];
            return !IsIdentifierCharacter(before) && !IsIdentifierCharacter(after);
        }

        private static bool IsIdentifierCharacter(char value) => char.IsLetterOrDigit(value) || value == '_';

        private static int FindMatchingBrace(string source, int openBrace, int endIndex)
        {
            var depth = 0;
            var index = openBrace;
            while (index < endIndex)
            {
                if (TryReadComment(source, ref index, endIndex) || TryReadQuotedString(source, ref index, endIndex))
                    continue;
                if (source[index] == '{') depth++;
                else if (source[index] == '}' && --depth == 0) return index;
                index++;
            }
            return -1;
        }

        private static bool TryReadComment(string source, ref int index, int endIndex)
        {
            if (index + 1 >= endIndex || source[index] != '/') return false;
            if (source[index + 1] == '/')
            {
                index += 2;
                while (index < endIndex && source[index] != '\n') index++;
                return true;
            }
            if (source[index + 1] == '*')
            {
                index += 2;
                while (index + 1 < endIndex && !(source[index] == '*' && source[index + 1] == '/')) index++;
                index = Math.Min(endIndex, index + 2);
                return true;
            }
            return false;
        }

        private static bool TryReadQuotedString(string source, ref int index, int endIndex)
        {
            if (source[index] != '"') return false;
            index++;
            while (index < endIndex)
            {
                if (source[index] == '\\') { index = Math.Min(endIndex, index + 2); continue; }
                if (source[index++] == '"') break;
            }
            return true;
        }

        private static string StripComments(string source)
        {
            var chars = source.ToCharArray();
            var index = 0;
            while (index < chars.Length)
            {
                if (chars[index] == '"')
                {
                    index++;
                    while (index < chars.Length)
                    {
                        if (chars[index] == '\\') { index = Math.Min(chars.Length, index + 2); continue; }
                        if (chars[index++] == '"') break;
                    }
                    continue;
                }
                if (index + 1 < chars.Length && chars[index] == '/' && chars[index + 1] == '/')
                {
                    while (index < chars.Length && chars[index] != '\n') chars[index++] = ' ';
                    continue;
                }
                if (index + 1 < chars.Length && chars[index] == '/' && chars[index + 1] == '*')
                {
                    chars[index++] = ' ';
                    chars[index++] = ' ';
                    while (index + 1 < chars.Length && !(chars[index] == '*' && chars[index + 1] == '/'))
                    {
                        if (chars[index] != '\n') chars[index] = ' ';
                        index++;
                    }
                    if (index < chars.Length && chars[index] == '*') chars[index++] = ' ';
                    if (index < chars.Length && chars[index] == '/') chars[index++] = ' ';
                    continue;
                }
                index++;
            }
            return new string(chars);
        }

        private static string GetCurrentRenderPipelineTag()
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            if (!pipeline) return null;
            var type = pipeline.GetType();
            var name = type.Name;
            if (string.Equals(name, "UniversalRenderPipelineAsset", StringComparison.Ordinal) ||
                string.Equals(type.FullName, "UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset", StringComparison.Ordinal))
                return "UniversalPipeline";
            if (string.Equals(name, "HDRenderPipelineAsset", StringComparison.Ordinal) ||
                string.Equals(type.FullName, "UnityEngine.Rendering.HighDefinition.HDRenderPipelineAsset", StringComparison.Ordinal))
                return "HDRenderPipeline";
            return null;
        }

        private static string ResolveShaderSourcePath(string assetPath)
        {
            var projectPath = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), assetPath));
            if (File.Exists(projectPath)) return projectPath;
            if (!assetPath.StartsWith("Packages/", StringComparison.Ordinal)) return projectPath;
            var package = PackageManagerInfo.FindForAssetPath(assetPath);
            if (package == null || string.IsNullOrEmpty(package.resolvedPath)) return projectPath;
            var relative = assetPath.Substring("Packages/".Length);
            var slash = relative.IndexOf('/');
            if (slash < 0 || slash + 1 >= relative.Length) return projectPath;
            return Path.Combine(package.resolvedPath, relative.Substring(slash + 1).Replace('/', Path.DirectorySeparatorChar));
        }

        private static PassType? MapLightMode(string lightMode, bool scriptablePipeline)
        {
            switch ((lightMode ?? string.Empty).ToLowerInvariant())
            {
                case "always": return scriptablePipeline ? (PassType?)null : PassType.Normal;
                case "forwardbase": return scriptablePipeline ? (PassType?)null : PassType.ForwardBase;
                case "forwardadd": return scriptablePipeline ? (PassType?)null : PassType.ForwardAdd;
                case "deferred": return scriptablePipeline ? (PassType?)null : PassType.Deferred;
                case "shadowcaster": return PassType.ShadowCaster;
                case "motionvectors": return PassType.MotionVectors;
                case "vertex": return scriptablePipeline ? (PassType?)null : PassType.Vertex;
                case "vertexlm": return scriptablePipeline ? (PassType?)null : PassType.VertexLM;
                case "meta": return scriptablePipeline ? (PassType?)null : PassType.Meta;
                case "universalforward":
                case "universalforwardonly":
                case "universalgbuffer":
                case "universal2d":
                case "depthonly":
                case "depthnormals":
                case "depthnormalsonly":
                    // ShaderVariantCollection exposes one generic SRP pass category. It does not
                    // persist the individual SRP LightMode string, so runtime SRP passes with the
                    // same shader and keyword state share this representable variant category.
                    return PassType.ScriptableRenderPipeline;
                case "srpdefaultunlit": return PassType.ScriptableRenderPipelineDefaultUnlit;
                default: return null;
            }
        }

        private static bool IsEditorOnlyLightMode(string lightMode)
        {
            switch ((lightMode ?? string.Empty).ToLowerInvariant())
            {
                // These passes serve Scene View picking and selection. They are not used by a Player.
                case "picking":
                case "sceneselectionpass":
                    return true;
                default:
                    return false;
            }
        }

        private static string AppendNote(string current, string addition)
            => string.IsNullOrEmpty(current) ? addition : current + " " + addition;
    }
}
#endif
