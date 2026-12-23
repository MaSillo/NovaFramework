using System;
using System.Collections.Generic;
using UnityEngine;

namespace Nova.Framework.Rendering
{
    /// <summary>Configurable starting budgets for mobile render content and runtime counters.</summary>
    [CreateAssetMenu(fileName = "NovaRenderBudgetProfile", menuName = "Nova/Rendering/Performance Budget")]
    public sealed class NovaRenderBudgetProfile : ScriptableObject
    {
        [Header("Scene content")]
        [SerializeField, Min(0)] private int _maxVfxComponentsPerScene = 80;
        [SerializeField, Min(0)] private int _maxParticleSystemsPerScene = 80;
        [SerializeField, Min(0)] private long _maxConfiguredParticleCapacityPerScene = 12000;
        [SerializeField, Min(0)] private int _maxRenderersPerScene = 180;
        [SerializeField, Min(0)] private int _maxTransparentRenderersPerScene = 80;
        [SerializeField, Min(0)] private int _maxMaterialsPerScene = 128;
        [SerializeField, Min(0)] private long _maxTrianglesPerScene = 350000;
        [SerializeField, Min(0)] private long _maxVerticesPerScene = 500000;

        [Header("Runtime counters")]
        [SerializeField, Min(0)] private int _maxActiveVfx = 32;
        [SerializeField, Min(0)] private int _maxDrawCalls = 180;
        [SerializeField, Min(0)] private int _maxSetPassCalls = 80;

        [Header("Audit behavior")]
        [SerializeField, Range(0.25f, 1f)] private float _warningRatio = 0.8f;
        [SerializeField] private bool _failBuildOnExceeded;

        public int MaxVfxComponentsPerScene => _maxVfxComponentsPerScene;
        public int MaxParticleSystemsPerScene => _maxParticleSystemsPerScene;
        public long MaxConfiguredParticleCapacityPerScene => _maxConfiguredParticleCapacityPerScene;
        public int MaxRenderersPerScene => _maxRenderersPerScene;
        public int MaxTransparentRenderersPerScene => _maxTransparentRenderersPerScene;
        public int MaxMaterialsPerScene => _maxMaterialsPerScene;
        public long MaxTrianglesPerScene => _maxTrianglesPerScene;
        public long MaxVerticesPerScene => _maxVerticesPerScene;
        public int MaxActiveVfx => _maxActiveVfx;
        public int MaxDrawCalls => _maxDrawCalls;
        public int MaxSetPassCalls => _maxSetPassCalls;
        public float WarningRatio => Mathf.Clamp(_warningRatio, 0.25f, 1f);
        public bool FailBuildOnExceeded => _failBuildOnExceeded;

        /// <summary>
        /// Checks measurements available at runtime. Profiler counters reported as -1 are skipped.
        /// This method reports findings only and never changes quality or stops content.
        /// </summary>
        public List<NovaRenderBudgetFinding> EvaluateRuntime(RenderDiagnosticsSnapshot snapshot, int activeVfxCount)
        {
            var findings = new List<NovaRenderBudgetFinding>(6);
            AddRuntimeFinding(findings, "ActiveVfx", activeVfxCount, MaxActiveVfx,
                "Inspect VFX spawn frequency, lifetime, pooling, and gameplay concurrency.");
            AddRuntimeFinding(findings, "DrawCalls", snapshot.DrawCalls, MaxDrawCalls,
                "Reduce visible renderer count, material splits, and transparent layers.");
            AddRuntimeFinding(findings, "SetPassCalls", snapshot.SetPassCalls, MaxSetPassCalls,
                "Reduce shader/material state changes and use compatible shared materials.");
            AddRuntimeFinding(findings, "Triangles", snapshot.Triangles, MaxTrianglesPerScene,
                "Review camera visibility, LODs, and mesh complexity on a target device.");
            AddRuntimeFinding(findings, "Vertices", snapshot.Vertices, MaxVerticesPerScene,
                "Review visible geometry and skinned mesh complexity on a target device.");
            return findings;
        }

        private void AddRuntimeFinding(List<NovaRenderBudgetFinding> findings, string metric, long value,
            long limit, string guidance)
        {
            if (value < 0 || limit <= 0) return;
            var warningThreshold = Math.Max(1L, (long)Math.Ceiling(limit * (double)WarningRatio));
            if (value < warningThreshold) return;
            var exceeded = value > limit;
            findings.Add(new NovaRenderBudgetFinding
            {
                Metric = metric,
                Value = value,
                Limit = limit,
                Level = exceeded && FailBuildOnExceeded ? "Error" : "Warning",
                Message = exceeded
                    ? $"{metric} is {value}, above the configured budget of {limit}. {guidance}"
                    : $"{metric} is {value}, near the configured budget of {limit}. {guidance}"
            });
        }

        private void OnValidate()
        {
            _maxVfxComponentsPerScene = Mathf.Max(0, _maxVfxComponentsPerScene);
            _maxParticleSystemsPerScene = Mathf.Max(0, _maxParticleSystemsPerScene);
            _maxConfiguredParticleCapacityPerScene = Math.Max(0, _maxConfiguredParticleCapacityPerScene);
            _maxRenderersPerScene = Mathf.Max(0, _maxRenderersPerScene);
            _maxTransparentRenderersPerScene = Mathf.Max(0, _maxTransparentRenderersPerScene);
            _maxMaterialsPerScene = Mathf.Max(0, _maxMaterialsPerScene);
            _maxTrianglesPerScene = Math.Max(0, _maxTrianglesPerScene);
            _maxVerticesPerScene = Math.Max(0, _maxVerticesPerScene);
            _maxActiveVfx = Mathf.Max(0, _maxActiveVfx);
            _maxDrawCalls = Mathf.Max(0, _maxDrawCalls);
            _maxSetPassCalls = Mathf.Max(0, _maxSetPassCalls);
            _warningRatio = Mathf.Clamp(_warningRatio, 0.25f, 1f);
        }
    }

    [Serializable]
    public sealed class NovaRenderBudgetFinding
    {
        public string Metric;
        public long Value;
        public long Limit;
        public string Level;
        public string Message;
    }
}
