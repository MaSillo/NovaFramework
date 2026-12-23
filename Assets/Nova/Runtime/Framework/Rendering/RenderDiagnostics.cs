using System;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using UnityEngine;
using UnityEngine.Profiling;

namespace Nova.Framework.Rendering
{
    /// <summary>Immutable point-in-time render and device diagnostics.</summary>
    public readonly struct RenderDiagnosticsSnapshot
    {
        public readonly float AverageFrameTimeMilliseconds;
        public readonly float PeakFrameTimeMilliseconds;
        public readonly float FramesPerSecond;
        public readonly float CpuMainThreadFrameTimeMilliseconds;
        public readonly float GpuFrameTimeMilliseconds;
        public readonly long TotalAllocatedMemoryBytes;
        public readonly long ManagedUsedMemoryBytes;
        public readonly long ManagedHeapBytes;
        public readonly long TotalReservedMemoryBytes;
        public readonly long DrawCalls;
        public readonly long SetPassCalls;
        public readonly long Batches;
        public readonly long Triangles;
        public readonly long Vertices;
        public readonly int ScreenWidth;
        public readonly int ScreenHeight;
        public readonly float Dpi;
        public readonly int CameraCount;
        public readonly int QualityLevel;
        public readonly string QualityName;
        public readonly int AntiAliasing;
        public readonly ShadowResolution ShadowResolution;
        public readonly int TargetFrameRate;
        public readonly int SystemMemoryMegabytes;
        public readonly int GraphicsMemoryMegabytes;
        public readonly string DeviceModel;
        public readonly string GraphicsDevice;
        public readonly string GraphicsApi;

        public bool HasDrawCallCounter => DrawCalls >= 0;
        public bool HasSetPassCounter => SetPassCalls >= 0;
        public bool HasCpuFrameTime => CpuMainThreadFrameTimeMilliseconds >= 0f;
        public bool HasGpuFrameTime => GpuFrameTimeMilliseconds >= 0f;

        internal RenderDiagnosticsSnapshot(
            float averageFrameTimeMilliseconds,
            float peakFrameTimeMilliseconds,
            float framesPerSecond,
            float cpuMainThreadFrameTimeMilliseconds,
            float gpuFrameTimeMilliseconds,
            long totalAllocatedMemoryBytes,
            long managedUsedMemoryBytes,
            long managedHeapBytes,
            long totalReservedMemoryBytes,
            long drawCalls,
            long setPassCalls,
            long batches,
            long triangles,
            long vertices,
            int screenWidth,
            int screenHeight,
            float dpi,
            int cameraCount,
            int qualityLevel,
            string qualityName,
            int antiAliasing,
            ShadowResolution shadowResolution,
            int targetFrameRate,
            int systemMemoryMegabytes,
            int graphicsMemoryMegabytes,
            string deviceModel,
            string graphicsDevice,
            string graphicsApi)
        {
            AverageFrameTimeMilliseconds = averageFrameTimeMilliseconds;
            PeakFrameTimeMilliseconds = peakFrameTimeMilliseconds;
            FramesPerSecond = framesPerSecond;
            CpuMainThreadFrameTimeMilliseconds = cpuMainThreadFrameTimeMilliseconds;
            GpuFrameTimeMilliseconds = gpuFrameTimeMilliseconds;
            TotalAllocatedMemoryBytes = totalAllocatedMemoryBytes;
            ManagedUsedMemoryBytes = managedUsedMemoryBytes;
            ManagedHeapBytes = managedHeapBytes;
            TotalReservedMemoryBytes = totalReservedMemoryBytes;
            DrawCalls = drawCalls;
            SetPassCalls = setPassCalls;
            Batches = batches;
            Triangles = triangles;
            Vertices = vertices;
            ScreenWidth = screenWidth;
            ScreenHeight = screenHeight;
            Dpi = dpi;
            CameraCount = cameraCount;
            QualityLevel = qualityLevel;
            QualityName = qualityName ?? string.Empty;
            AntiAliasing = antiAliasing;
            ShadowResolution = shadowResolution;
            TargetFrameRate = targetFrameRate;
            SystemMemoryMegabytes = systemMemoryMegabytes;
            GraphicsMemoryMegabytes = graphicsMemoryMegabytes;
            DeviceModel = deviceModel ?? string.Empty;
            GraphicsDevice = graphicsDevice ?? string.Empty;
            GraphicsApi = graphicsApi ?? string.Empty;
        }
    }

    /// <summary>
    /// Samples frame pacing and reads Unity's memory, quality, display, and optional render counters.
    /// Call <see cref="Tick(float)"/> once per frame from a central update loop.
    /// Unsupported profiler counters are reported as -1 and do not fail collection.
    /// </summary>
    public sealed class RenderDiagnosticsService : IDisposable
    {
        private const int FrameSampleCapacity = 60;
        private readonly float[] _frameTimes = new float[FrameSampleCapacity];
        private int _sampleCount;
        private int _nextSample;
        private bool _disposed;
        private ProfilerRecorder _drawCalls;
        private ProfilerRecorder _setPassCalls;
        private ProfilerRecorder _batches;
        private ProfilerRecorder _triangles;
        private ProfilerRecorder _vertices;
        private ProfilerRecorder _cpuMainThreadTime;
        private ProfilerRecorder _gpuFrameTime;

        public RenderDiagnosticsService(bool collectProfilerCounters = true)
        {
            if (!collectProfilerCounters) return;
            _drawCalls = TryStartRecorder("Draw Calls Count");
            _setPassCalls = TryStartRecorder("SetPass Calls Count");
            _batches = TryStartRecorder("Batches Count");
            _triangles = TryStartRecorder("Triangles Count");
            _vertices = TryStartRecorder("Vertices Count");
            _cpuMainThreadTime = TryStartRecorder(ProfilerCategory.Internal, "CPU Main Thread Frame Time");
            _gpuFrameTime = TryStartRecorder(ProfilerCategory.Internal, "GPU Frame Time");
            if (!_gpuFrameTime.Valid)
                _gpuFrameTime = TryStartRecorder(ProfilerCategory.Render, "GPU Frame Time");
        }

        public int SampleCount => _sampleCount;
        public bool IsDisposed => _disposed;
        public bool DrawCallCounterAvailable => !_disposed && _drawCalls.Valid;
        public bool SetPassCounterAvailable => !_disposed && _setPassCalls.Valid;

        /// <summary>Records an unscaled frame duration in seconds.</summary>
        public void Tick(float unscaledDeltaTime)
        {
            if (_disposed || float.IsNaN(unscaledDeltaTime) || float.IsInfinity(unscaledDeltaTime) || unscaledDeltaTime <= 0f)
                return;

            _frameTimes[_nextSample] = unscaledDeltaTime;
            _nextSample = (_nextSample + 1) % _frameTimes.Length;
            if (_sampleCount < _frameTimes.Length) _sampleCount++;
        }

        /// <summary>Reads current Unity/device values and the rolling 60-frame timing window.</summary>
        public RenderDiagnosticsSnapshot Capture()
        {
            var totalSeconds = 0f;
            var peakSeconds = 0f;
            for (var i = 0; i < _sampleCount; i++)
            {
                var sample = _frameTimes[i];
                totalSeconds += sample;
                if (sample > peakSeconds) peakSeconds = sample;
            }

            var averageSeconds = _sampleCount > 0 ? totalSeconds / _sampleCount : 0f;
            var level = QualitySettings.GetQualityLevel();
            var names = QualitySettings.names;
            var qualityName = names != null && level >= 0 && level < names.Length ? names[level] : string.Empty;

            return new RenderDiagnosticsSnapshot(
                averageSeconds * 1000f,
                peakSeconds * 1000f,
                averageSeconds > 0f ? 1f / averageSeconds : 0f,
                ReadTimingMilliseconds(_cpuMainThreadTime),
                ReadTimingMilliseconds(_gpuFrameTime),
                Profiler.GetTotalAllocatedMemoryLong(),
                Profiler.GetMonoUsedSizeLong(),
                Profiler.GetMonoHeapSizeLong(),
                Profiler.GetTotalReservedMemoryLong(),
                ReadCounter(_drawCalls),
                ReadCounter(_setPassCalls),
                ReadCounter(_batches),
                ReadCounter(_triangles),
                ReadCounter(_vertices),
                Screen.width,
                Screen.height,
                Screen.dpi,
                Camera.allCamerasCount,
                level,
                qualityName,
                QualitySettings.antiAliasing,
                QualitySettings.shadowResolution,
                Application.targetFrameRate,
                SystemInfo.systemMemorySize,
                SystemInfo.graphicsMemorySize,
                SystemInfo.deviceModel,
                SystemInfo.graphicsDeviceName,
                SystemInfo.graphicsDeviceType.ToString());
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_drawCalls.Valid) _drawCalls.Dispose();
            if (_setPassCalls.Valid) _setPassCalls.Dispose();
            if (_batches.Valid) _batches.Dispose();
            if (_triangles.Valid) _triangles.Dispose();
            if (_vertices.Valid) _vertices.Dispose();
            if (_cpuMainThreadTime.Valid) _cpuMainThreadTime.Dispose();
            if (_gpuFrameTime.Valid) _gpuFrameTime.Dispose();
        }

        private static ProfilerRecorder TryStartRecorder(string counterName)
            => TryStartRecorder(ProfilerCategory.Render, counterName);

        private static ProfilerRecorder TryStartRecorder(ProfilerCategory category, string counterName)
        {
            try
            {
                return ProfilerRecorder.StartNew(category, counterName);
            }
            catch (Exception)
            {
                return default;
            }
        }

        private static long ReadCounter(ProfilerRecorder recorder)
        {
            if (!recorder.Valid || recorder.Count == 0) return -1;
            try { return recorder.LastValue; }
            catch (Exception) { return -1; }
        }

        private static float ReadTimingMilliseconds(ProfilerRecorder recorder)
        {
            if (!recorder.Valid || recorder.Count == 0) return -1f;
            try
            {
                // FrameTimingManager exposes floating-point milliseconds. Duration markers use ns.
                var floating = recorder.DataType == ProfilerMarkerDataType.Double ||
                               recorder.DataType == ProfilerMarkerDataType.Float;
                var value = floating ? recorder.LastValueAsDouble : recorder.LastValue;
                if (recorder.UnitType == ProfilerMarkerDataUnit.TimeNanoseconds) value *= 1e-6;
                return value > 0 && value <= float.MaxValue ? (float)value : -1f;
            }
            catch (Exception)
            {
                return -1f;
            }
        }
    }
}
