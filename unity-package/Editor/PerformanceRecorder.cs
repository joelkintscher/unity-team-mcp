using System;
using Newtonsoft.Json.Linq;
using Unity.Profiling;
using UnityEngine;

namespace UnityMcp
{
    /// <summary>Measures a playtest with the profiler's counters. They include the editor, so they are upper limits.</summary>
    internal class PerformanceRecorder
    {
        private readonly ProfilerRecorder garbage = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame");
        private readonly ProfilerRecorder drawCalls = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count");
        private readonly ProfilerRecorder triangles = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Triangles Count");

        private int lastFrame = -1;
        private int frames;
        private double garbageSum;
        private long mostDrawCalls;
        private long mostTriangles;

        /// <summary>Call as often as you like; counts each frame once.</summary>
        public void Sample()
        {
            if (Time.frameCount == lastFrame) return;
            lastFrame = Time.frameCount;
            frames++;
            garbageSum += garbage.LastValue;
            mostDrawCalls = Math.Max(mostDrawCalls, drawCalls.LastValue);
            mostTriangles = Math.Max(mostTriangles, triangles.LastValue);
        }

        public JObject Finish()
        {
            garbage.Dispose();
            drawCalls.Dispose();
            triangles.Dispose();
            return new JObject
            {
                ["garbageKbPerFrame"] = frames == 0 ? 0 : Math.Round(garbageSum / frames / 1024, 1),
                ["maxDrawCalls"] = mostDrawCalls,
                ["maxTriangles"] = mostTriangles,
            };
        }
    }
}
