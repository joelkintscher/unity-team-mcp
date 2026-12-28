using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEditor.Profiling;
using UnityEditorInternal;

namespace UnityMcp
{
    /// <summary>Finds out with Unity's profiler what a frame of the game spends its time on.</summary>
    internal class Hotspots
    {
        private const int MaxFrames = 40; // Reading a frame takes a while.
        private const int MaxEntries = 10;

        private class Cost
        {
            public double Milliseconds;
            public double Garbage;
        }

        private readonly bool wasEnabled = ProfilerDriver.enabled;
        private readonly bool profiledEditor = ProfilerDriver.profileEditor;

        public Hotspots()
        {
            ProfilerDriver.ClearAllFrames();
            ProfilerDriver.profileEditor = false;
            ProfilerDriver.enabled = true;
        }

        public JObject Finish()
        {
            ProfilerDriver.enabled = wasEnabled;
            ProfilerDriver.profileEditor = profiledEditor;

            var scripts = new Dictionary<string, Cost>();
            var engine = new Dictionary<string, Cost>();
            int first = ProfilerDriver.firstFrameIndex, last = ProfilerDriver.lastFrameIndex;
            if (first < 0 || last < first) return new JObject { ["frames"] = 0 };
            var step = Math.Max(1, (last - first + 1) / MaxFrames);
            var frames = 0;
            for (var frame = last; frame >= first && frames < MaxFrames; frame -= step)
            {
                using (var view = ProfilerDriver.GetHierarchyFrameDataView(frame, 0,
                           HierarchyFrameDataView.ViewModes.MergeSamplesWithTheSameName | HierarchyFrameDataView.ViewModes.HideEditorOnlySamples,
                           HierarchyFrameDataView.columnDontSort, false))
                {
                    if (view == null || !view.valid) continue;
                    frames++;
                    Collect(view, view.GetRootItemID(), scripts, engine);
                }
            }
            return new JObject
            {
                ["frames"] = frames,
                ["scripts"] = Top(scripts, frames),
                ["engine"] = Top(engine, frames),
            };
        }

        /// <summary>Scripts count with everything they call, engine parts only with their own time.</summary>
        private static void Collect(HierarchyFrameDataView view, int item, Dictionary<string, Cost> scripts, Dictionary<string, Cost> engine)
        {
            var children = new List<int>();
            view.GetItemChildren(item, children);
            foreach (var child in children)
            {
                var name = view.GetItemName(child);
                if (name.StartsWith("EditorLoop") || name.StartsWith("Profiler.") || name.Contains("GUIUtility") || name == "Idle") continue;
                // Like "Assembly-CSharp.dll!Game::Player.Update() [Invoke]".
                var method = Regex.Replace(name, @"^.*?!|\s*\[Invoke\]$", "").Replace("::", ".").TrimStart('.');
                if ((name.EndsWith("[Invoke]") || name.Contains("[Coroutine:")) && !Regex.IsMatch(method, @"^Unity(Engine|Editor)?(Internal)?\."))
                {
                    Add(scripts, method, view.GetItemColumnDataAsDouble(child, HierarchyFrameDataView.columnTotalTime),
                        view.GetItemColumnDataAsDouble(child, HierarchyFrameDataView.columnGcMemory));
                    continue;
                }
                Add(engine, method, view.GetItemColumnDataAsDouble(child, HierarchyFrameDataView.columnSelfTime), 0);
                Collect(view, child, scripts, engine);
            }
        }

        private static void Add(Dictionary<string, Cost> costs, string name, double milliseconds, double garbage)
        {
            if (!costs.TryGetValue(name, out var cost)) costs[name] = cost = new Cost();
            cost.Milliseconds += milliseconds;
            cost.Garbage += garbage;
        }

        private static JArray Top(Dictionary<string, Cost> costs, int frames) => new JArray(costs
            .Where(c => c.Value.Milliseconds / frames >= 0.01 || c.Value.Garbage / frames >= 100)
            .OrderByDescending(c => c.Value.Milliseconds).Take(MaxEntries).Select(c =>
            {
                var entry = new JObject { ["name"] = c.Key, ["msPerFrame"] = Math.Round(c.Value.Milliseconds / frames, 2) };
                if (c.Value.Garbage > 0) entry["garbageKbPerFrame"] = Math.Round(c.Value.Garbage / frames / 1024, 1);
                return entry;
            }));
    }
}
