using System;
using System.Collections.Generic;
using Nova.Framework.Assets;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Nova.Framework.Rendering
{
    /// <summary>Owns material overrides for one pooled clone. Never mutates a prefab material.</summary>
    internal sealed class VfxMaterialState
    {
        private sealed class State
        {
            internal Renderer Renderer;
            internal Material[] Originals;
            internal MaterialPropertyBlock OriginalBlock;
            internal MaterialPropertyBlock[] OriginalIndexedBlocks;
            internal IAssetHandle<Material>[] Leases;
            internal Material[] Instances;
            internal int[] Requests;
        }

        private readonly Dictionary<Renderer, State> _states = new();
        private readonly MaterialPropertyBlock _block = new();

        internal VfxMaterialState(Renderer[] renderers)
        {
            foreach (var renderer in renderers)
            {
                var materials = renderer.sharedMaterials;
                var state = new State
                {
                    Renderer = renderer,
                    Originals = materials,
                    OriginalBlock = new MaterialPropertyBlock(),
                    OriginalIndexedBlocks = new MaterialPropertyBlock[materials.Length],
                    Leases = new IAssetHandle<Material>[materials.Length],
                    Instances = new Material[materials.Length],
                    Requests = new int[materials.Length],
                };
                renderer.GetPropertyBlock(state.OriginalBlock);
                for (var i = 0; i < materials.Length; i++)
                {
                    state.OriginalIndexedBlocks[i] = new MaterialPropertyBlock();
                    renderer.GetPropertyBlock(state.OriginalIndexedBlocks[i], i);
                }
                _states.Add(renderer, state);
            }
        }

        private bool TrySlot(Renderer renderer, int index, out State state)
        {
            state = null;
            return renderer && _states.TryGetValue(renderer, out state) &&
                   index >= 0 && index < state.Originals.Length &&
                   index < renderer.sharedMaterials.Length;
        }

        internal bool TryBeginRequest(Renderer renderer, int index, out int request)
        {
            request = 0;
            if (!TrySlot(renderer, index, out var state)) return false;
            request = ++state.Requests[index];
            return true;
        }

        // The caller retains the incoming lease until this returns true.
        internal bool TrySetMaterial(Renderer renderer, int index, int request, IAssetHandle<Material> lease)
        {
            if (!TrySlot(renderer, index, out var state) || state.Requests[index] != request) return false;
            var materials = renderer.sharedMaterials;
            materials[index] = lease.Asset;
            renderer.sharedMaterials = materials;
            ReleaseSlot(state, index);
            state.Leases[index] = lease;
            return true;
        }

        internal Material GetMaterialInstance(Renderer renderer, int index)
        {
            if (!TrySlot(renderer, index, out var state)) return null;
            if (state.Instances[index]) return state.Instances[index];
            var materials = renderer.sharedMaterials;
            if (!materials[index]) return null;
            var instance = new Material(materials[index])
            {
                name = materials[index].name + " (Nova VFX)",
                hideFlags = HideFlags.DontSave,
            };
            materials[index] = instance;
            renderer.sharedMaterials = materials;
            state.Instances[index] = instance;
            return instance;
        }

        private bool ReadBlock(Renderer renderer, int index, int property)
        {
            if (!renderer || !_states.ContainsKey(renderer)) return false;
            var materials = renderer.sharedMaterials;
            if (index >= 0)
            {
                if (index >= materials.Length || !materials[index] || !materials[index].HasProperty(property)) return false;
                renderer.GetPropertyBlock(_block, index);
            }
            else
            {
                var found = false;
                foreach (var material in materials)
                    if (material && material.HasProperty(property)) { found = true; break; }
                if (!found) return false;
                renderer.GetPropertyBlock(_block);
            }
            return true;
        }

        private void WriteBlock(Renderer renderer, int index)
        {
            if (index >= 0) renderer.SetPropertyBlock(_block, index);
            else renderer.SetPropertyBlock(_block);
        }

        internal bool SetColor(Renderer renderer, int index, int property, Color value)
        {
            if (!Finite(value.r) || !Finite(value.g) || !Finite(value.b) || !Finite(value.a) ||
                !ReadBlock(renderer, index, property)) return false;
            _block.SetColor(property, value);
            WriteBlock(renderer, index);
            return true;
        }

        internal bool SetFloat(Renderer renderer, int index, int property, float value)
        {
            if (!Finite(value) || !ReadBlock(renderer, index, property)) return false;
            _block.SetFloat(property, value);
            WriteBlock(renderer, index);
            return true;
        }

        internal void Reset()
        {
            foreach (var state in _states.Values)
            {
                if (state.Renderer)
                {
                    state.Renderer.sharedMaterials = state.Originals;
                    state.Renderer.SetPropertyBlock(state.OriginalBlock);
                    for (var i = 0; i < state.OriginalIndexedBlocks.Length; i++)
                        state.Renderer.SetPropertyBlock(state.OriginalIndexedBlocks[i], i);
                }
                for (var i = 0; i < state.Originals.Length; i++)
                {
                    state.Requests[i]++;
                    ReleaseSlot(state, i);
                }
            }
        }

        private static void ReleaseSlot(State state, int index)
        {
            var instance = state.Instances[index];
            state.Instances[index] = null;
            if (instance)
            {
                if (Application.isPlaying) Object.Destroy(instance);
                else Object.DestroyImmediate(instance);
            }
            state.Leases[index]?.Dispose();
            state.Leases[index] = null;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
