using System;
using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>
    /// The dark panel with the time, the state and the buttons. The Recorder Window always shows it, the
    /// Inspector in Play mode.
    /// </summary>
    struct RecorderPanel
    {
        const float Padding = 14;
        const float DigitWidth = 21, PointWidth = 10;

        static readonly Color s_background = new Color32(0x20, 0x21, 0x24, 255);
        static readonly Color s_border = new Color32(0x12, 0x12, 0x14, 255);
        static readonly Color s_line = new Color(1, 1, 1, 0.08f);
        static readonly Color s_bright = new Color32(0xF2, 0xF2, 0xF2, 255);
        static readonly Color s_dim = new Color32(0xA2, 0xA6, 0xAD, 255);

        /// <summary>Null before the first recording.</summary>
        public CameraRecorder Recorder;

        /// <summary>What is recorded, see CameraText. Null when there is no camera.</summary>
        public string Camera;

        /// <summary>For the next recording.</summary>
        public RecorderSettings Settings;

        public string StartLabel;
        public bool CanStart;
        public Action Start, Stop, Pause, Resume;

        RecorderState State => Recorder?.State ?? RecorderState.Idle;
        bool IsActive => State == RecorderState.Recording || State == RecorderState.Paused;

        public static string CameraText(CameraChoice choice, Camera camera, int chosen)
        {
            switch (choice)
            {
                case CameraChoice.All: return "All cameras";
                case CameraChoice.Several: return chosen == 0 ? null : chosen == 1 ? "1 camera" : chosen + " cameras";
                default: return camera != null ? camera.name : null;
            }
        }

        public void Draw()
        {
            Rect panel = GUILayoutUtility.GetRect(0, 208, GUILayout.ExpandWidth(true));
            RecorderGUI.Fill(panel, s_background, 8);
            RecorderGUI.Outline(panel, State == RecorderState.Recording && !EditorApplication.isPaused ? RecorderGUI.Red : s_border, 8);
            GUILayout.Space(8);

            var row = new Rect(panel.x + Padding, panel.y + 12, panel.width - 2 * Padding, 20);
            float badge = DrawBadge(row);
            string camera = Camera ?? "No camera";
            RecorderGUI.ColoredText(new Rect(row.x + badge + 10, row.y, row.width - badge - 10, row.height),
                new GUIContent(camera, "Recorded: " + camera), s_dim, 11, TextAnchor.MiddleRight);

            DrawTime(new Rect(row.x, panel.y + 40, row.width, 42));
            RecorderGUI.ColoredText(new Rect(row.x, panel.y + 84, row.width, 16), new GUIContent(Format()), s_dim, 11, TextAnchor.MiddleCenter);
            DrawCounters(new Rect(row.x, panel.y + 112, row.width, 34));
            DrawButtons(new Rect(row.x, panel.yMax - Padding - 34, row.width, 34));
        }

        /// <returns>The width of the badge.</returns>
        float DrawBadge(Rect row)
        {
            (string text, Color color) = Badge();
            float width = 0;
            if (Event.current.type != EventType.Layout) width = EditorStyles.miniBoldLabel.CalcSize(new GUIContent(text)).x + 28;
            var rect = new Rect(row.x, row.y, width, row.height);
            Color back = color;
            back.a = 0.18f;
            RecorderGUI.Fill(rect, back, row.height / 2);
            RecorderGUI.Fill(new Rect(rect.x + 9, rect.center.y - 3, 6, 6), color, 3);
            RecorderGUI.ColoredText(new Rect(rect.x + 20, rect.y, width - 20, rect.height), new GUIContent(text), color, 10,
                TextAnchor.MiddleLeft, true);
            return width;
        }

        (string, Color) Badge()
        {
            if (IsActive && EditorApplication.isPaused) return ("EDITOR PAUSED", RecorderGUI.Amber);
            switch (State)
            {
                case RecorderState.Recording: return ("RECORDING", new Color32(0xFF, 0x6B, 0x6B, 255));
                case RecorderState.Paused: return ("PAUSED", RecorderGUI.Amber);
                case RecorderState.Stopping: return ("SAVING", RecorderGUI.Blue);
                case RecorderState.Interrupted: return ("INTERRUPTED", RecorderGUI.Amber);
                case RecorderState.Stopped: return ("SAVED", RecorderGUI.Green);
                case RecorderState.Failed: return ("FAILED", new Color32(0xFF, 0x6B, 0x6B, 255));
                default: return ("READY", s_dim);
            }
        }

        // Every digit has the same width, so that the time does not shake.
        void DrawTime(Rect rect)
        {
            string text = FormatTime(Recorder?.ElapsedSeconds ?? 0);
            float width = 0;
            foreach (char c in text) width += WidthOf(c);
            float x = Mathf.Round(rect.center.x - width / 2);
            Color color = IsActive || State == RecorderState.Stopped ? s_bright : s_dim;
            foreach (char c in text)
            {
                RecorderGUI.ColoredText(new Rect(x, rect.y, WidthOf(c), rect.height), new GUIContent(c.ToString()), color, 34, TextAnchor.MiddleCenter);
                x += WidthOf(c);
            }
        }

        static float WidthOf(char c) => char.IsDigit(c) ? DigitWidth : PointWidth;

        /// <summary>Minutes, seconds and tenths, with hours when needed: 01:23.4</summary>
        static string FormatTime(double seconds)
        {
            var tenths = (long)(Math.Max(0, seconds) * 10 + 1e-6);
            string text = $"{tenths / 600 % 60:00}:{tenths / 10 % 60:00}.{tenths % 10}";
            return tenths >= 36000 ? $"{tenths / 36000}:{text}" : text;
        }

        string Format()
        {
            if (Settings == null) return "";
            RecorderCodec codec = IsActive ? Recorder.ActualCodec : Settings.Codec;
            return $"{RecorderSettingsGUI.Describe(Settings, codec)}  ·  {(codec == RecorderCodec.Hevc ? "HEVC" : "H.264")}";
        }

        void DrawCounters(Rect rect)
        {
            RecorderGUI.Fill(new Rect(rect.x, rect.y - 6, rect.width, 1), s_line);
            float width = rect.width / 3;
            DrawCounter(new Rect(rect.x, rect.y, width, rect.height), "Written", Recorder?.CapturedFrames, s_bright, "Frames in the file.");
            DrawCounter(new Rect(rect.x + width, rect.y, width, rect.height), "Dropped", Recorder?.DroppedFrames, RecorderGUI.Amber,
                "Frames lost because the encoder was too slow.");
            DrawCounter(new Rect(rect.x + 2 * width, rect.y, width, rect.height), "Missed", Recorder?.MissedFrames, RecorderGUI.Amber,
                "Frames lost because the game ran slower than the recording, for example because Unity was in the background.");
        }

        static void DrawCounter(Rect rect, string label, long? count, Color color, string tooltip)
        {
            RecorderGUI.ColoredText(new Rect(rect.x, rect.y, rect.width, 18), new GUIContent(count?.ToString() ?? "–", tooltip),
                count > 0 ? color : s_dim, 14, TextAnchor.MiddleCenter, true);
            RecorderGUI.ColoredText(new Rect(rect.x, rect.y + 18, rect.width, 14), new GUIContent(label, tooltip), s_dim, 10, TextAnchor.MiddleCenter);
        }

        void DrawButtons(Rect rect)
        {
            float width = Mathf.Round((rect.width - 8) * 0.6f);
            var left = new Rect(rect.x, rect.y, width, rect.height);
            var right = new Rect(left.xMax + 8, rect.y, rect.width - width - 8, rect.height);
            bool canPause = IsActive && !EditorApplication.isPaused; // the editor's own pause cannot be ended here

            Action clicked = null;
            if (IsActive)
            {
                if (RecorderGUI.PanelButton(left, "Stop", RecorderGUI.Symbol.Stop, true, true)) clicked = Stop;
            }
            else if (RecorderGUI.PanelButton(left, StartLabel, RecorderGUI.Symbol.Record, CanStart, true)) clicked = Start;

            if (State == RecorderState.Paused && canPause)
            {
                if (RecorderGUI.PanelButton(right, "Resume", RecorderGUI.Symbol.Resume, true, false)) clicked = Resume;
            }
            else if (RecorderGUI.PanelButton(right, "Pause", RecorderGUI.Symbol.Pause, canPause, false)) clicked = Pause;
            clicked?.Invoke();
        }
    }
}
