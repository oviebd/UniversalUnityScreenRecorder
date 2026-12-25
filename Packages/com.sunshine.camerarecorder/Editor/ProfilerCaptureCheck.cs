using System;
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEditor.Profiling;
using UnityEditorInternal;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// Reads a saved Profiler capture and reports managed allocations inside the SSCR markers.
    /// Usage: -executeMethod SunShine.CameraRecorder.Editor.ProfilerCaptureCheck.Run -sscr-capture FILE
    /// </summary>
    public static class ProfilerCaptureCheck
    {
        const string CameraMarker = "SSCR.CameraRender";

        public static void Run()
        {
            int exitCode = 1;
            try
            {
                string[] args = Environment.GetCommandLineArgs();
                exitCode = Check(args[Array.IndexOf(args, "-sscr-capture") + 1]) ? 0 : 1;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
            if (Application.isBatchMode) EditorApplication.Exit(exitCode);
        }

        static bool Check(string path)
        {
            if (!ProfilerDriver.LoadProfile(path, false)) throw new Exception($"Cannot load {path}");

            // Time and bytes per marker. Work inside the camera render is Unity's, so it is kept apart.
            long ours = 0, camera = 0;
            int frames = 0, captures = 0, allocatingFrames = 0;
            var details = new StringBuilder();
            var parents = new List<int>();
            var children = new List<int>();

            for (int f = ProfilerDriver.firstFrameIndex; f <= ProfilerDriver.lastFrameIndex; f++)
            {
                using HierarchyFrameDataView view = ProfilerDriver.GetHierarchyFrameDataView(f, 0,
                    HierarchyFrameDataView.ViewModes.Default, HierarchyFrameDataView.columnGcMemory, false);
                if (view == null || !view.valid) continue;
                frames++;
                long frameBytes = 0;
                parents.Clear();
                parents.Add(view.GetRootItemID());
                while (parents.Count > 0)
                {
                    int item = parents[parents.Count - 1];
                    parents.RemoveAt(parents.Count - 1);
                    string name = view.GetItemName(item);
                    if (name == "SSCR.Capture" || name == "SSCR.Poll")
                    {
                        captures += name == "SSCR.Capture" ? 1 : 0;
                        long total = Bytes(view, item);
                        long inCamera = Find(view, item, CameraMarker);
                        camera += inCamera;
                        frameBytes += total - inCamera;
                        continue;
                    }
                    view.GetItemChildren(item, children);
                    parents.AddRange(children);
                }
                ours += frameBytes;
                if (frameBytes <= 0) continue;
                allocatingFrames++;
                if (allocatingFrames <= 5)
                {
                    details.Append($"\n  frame {f}: {frameBytes} B");
                    Describe(view, view.GetRootItemID(), "", details);
                }
            }

            Debug.Log($"SSCR_GC: frames {frames}, captures {captures}, our bytes {ours} in {allocatingFrames} frames," +
                      $" Unity camera render bytes {camera}.{details}");
            if (captures == 0) throw new Exception("The capture contains no SSCR.Capture marker.");
            // Starting and finishing a recording may each allocate once. Anything more is per-frame work.
            return allocatingFrames <= 2;
        }

        /// <summary>Lists the deepest allocating items below the SSCR markers.</summary>
        static void Describe(HierarchyFrameDataView view, int item, string path, StringBuilder details)
        {
            string name = view.GetItemName(item);
            if (name == CameraMarker || Bytes(view, item) == 0) return;
            if (path.Length > 0 || name.StartsWith("SSCR.")) path += "/" + name;
            var children = new List<int>();
            view.GetItemChildren(item, children);
            if (path.Length > 0 && !children.Exists(child => Bytes(view, child) > 0))
                details.Append($"\n    {path}: {Bytes(view, item)} B\n{view.ResolveItemCallstack(item)}");
            foreach (int child in children) Describe(view, child, path, details);
        }

        static long Bytes(HierarchyFrameDataView view, int item) =>
            (long)view.GetItemColumnDataAsDouble(item, HierarchyFrameDataView.columnGcMemory);

        static long Find(HierarchyFrameDataView view, int item, string marker)
        {
            var children = new List<int>();
            view.GetItemChildren(item, children);
            long total = 0;
            foreach (int child in children)
                total += view.GetItemName(child) == marker ? Bytes(view, child) : Find(view, child, marker);
            return total;
        }
    }
}
