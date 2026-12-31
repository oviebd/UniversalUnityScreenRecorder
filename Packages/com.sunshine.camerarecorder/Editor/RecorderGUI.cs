using System;
using UnityEditor;
using UnityEngine;

namespace SunShine.CameraRecorder.Editor
{
    /// <summary>The look of the Recorder Window and the Inspector: cards, icons and buttons.</summary>
    static class RecorderGUI
    {
        const float Radius = 6;
        const float HeaderHeight = 28;
        const float IconSize = 16;

        public static readonly Color Red = new Color32(0xD6, 0x3A, 0x3A, 255);
        public static readonly Color Amber = new Color32(0xF2, 0xB1, 0x3C, 255);
        public static readonly Color Green = new Color32(0x4C, 0xC3, 0x7A, 255);
        public static readonly Color Blue = new Color32(0x5B, 0xA8, 0xF5, 255);

        static Color CardColor => EditorGUIUtility.isProSkin ? new Color32(0x40, 0x40, 0x40, 255) : new Color32(0xD6, 0xD6, 0xD6, 255);
        static Color CardBorder => EditorGUIUtility.isProSkin ? new Color32(0x2B, 0x2B, 0x2B, 255) : new Color32(0xAC, 0xAC, 0xAC, 255);
        static Color LineColor => EditorGUIUtility.isProSkin ? new Color(1, 1, 1, 0.07f) : new Color(0, 0, 0, 0.1f);
        static Color HoverColor => EditorGUIUtility.isProSkin ? new Color(1, 1, 1, 0.08f) : new Color(0, 0, 0, 0.08f);

        static GUIStyle s_card, s_closed, s_title, s_subtitle, s_center, s_text;

        // Made at the first use, because Unity allows it only while it draws.
        static GUIStyle Card => s_card ??= new GUIStyle { padding = new RectOffset(12, 12, 0, 10), margin = new RectOffset(0, 0, 0, 8) };
        static GUIStyle ClosedCard => s_closed ??= new GUIStyle { padding = new RectOffset(12, 12, 0, 0), margin = new RectOffset(0, 0, 0, 8) };

        /// <summary>For text in a given color, which is the same in both themes.</summary>
        static GUIStyle Text => s_text ??= new GUIStyle { clipping = TextClipping.Clip };

        /// <summary>A label in the editor's color, in a rectangle of any height.</summary>
        public static void Label(Rect rect, GUIContent content, bool bold = false)
        {
            s_title ??= new GUIStyle { clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, fontSize = 12 };
            s_title.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            s_title.normal.textColor = EditorStyles.label.normal.textColor;
            GUI.Label(rect, content, s_title);
        }

        public static void Subtitle(Rect rect, string text, TextAnchor anchor = TextAnchor.MiddleLeft)
        {
            s_subtitle ??= new GUIStyle { clipping = TextClipping.Clip, fontSize = 11 };
            s_subtitle.alignment = anchor;
            s_subtitle.normal.textColor = EditorGUIUtility.isProSkin ? new Color32(0xA0, 0xA0, 0xA0, 255) : new Color32(0x50, 0x50, 0x50, 255);
            GUI.Label(rect, text, s_subtitle);
        }

        public static void ColoredText(Rect rect, GUIContent content, Color color, int size, TextAnchor anchor, bool bold = false)
        {
            GUIStyle style = Text;
            style.normal.textColor = color;
            style.fontSize = size;
            style.alignment = anchor;
            style.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            GUI.Label(rect, content, style);
        }

        public static void Fill(Rect rect, Color color, float radius = 0) => Draw(rect, color, 0, radius);

        public static void Outline(Rect rect, Color color, float radius) => Draw(rect, color, 1, radius);

        static void Draw(Rect rect, Color color, float border, float radius)
        {
            if (Event.current.type != EventType.Repaint) return;
            color.a *= GUI.color.a;
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, border, radius);
        }

        public static void Line(Rect rect) => Fill(new Rect(rect.x, rect.y, rect.width, 1), LineColor);

        /// <summary>A built-in icon of the editor, in the version for the theme.</summary>
        public static Texture Icon(string name) => EditorGUIUtility.IconContent(name).image;

        public static void DrawIcon(Rect rect, Texture icon)
        {
            if (icon != null) GUI.DrawTexture(rect, icon, ScaleMode.ScaleToFit);
        }

        /// <summary>A button of only an icon, that shows its background under the mouse.</summary>
        public static bool IconButton(Rect rect, string icon, string tooltip)
        {
            if (GUI.enabled && rect.Contains(Event.current.mousePosition)) Fill(rect, HoverColor, 4);
            bool clicked = GUI.Button(rect, new GUIContent("", tooltip), GUIStyle.none);
            if (icon != null) DrawIcon(Middle(rect, IconSize), Icon(icon));
            return clicked;
        }

        /// <summary>Drawn here, because the editor has no trash icon in the style of the others.</summary>
        public static bool TrashButton(Rect rect, string tooltip)
        {
            bool clicked = IconButton(rect, null, tooltip);
            Color color = EditorGUIUtility.isProSkin ? new Color32(0xC4, 0xC4, 0xC4, 255) : new Color32(0x55, 0x55, 0x55, 255);
            Rect icon = Middle(rect, 14);
            Fill(new Rect(icon.x + 5, icon.y, 4, 1.5f), color);
            Fill(new Rect(icon.x + 1, icon.y + 2, 12, 1.5f), color);
            Draw(new Rect(icon.x + 2.5f, icon.y + 3, 9, 11), color, 1.5f, 1.5f);
            Fill(new Rect(icon.x + 5.25f, icon.y + 6, 1, 5), color);
            Fill(new Rect(icon.x + 7.75f, icon.y + 6, 1, 5), color);
            return clicked;
        }

        public static Rect Middle(Rect rect, float size) =>
            new Rect(Mathf.Round(rect.center.x - size / 2), Mathf.Round(rect.center.y - size / 2), size, size);

        /// <summary>
        /// A card with a header that opens and closes it. Remembers that per user. Use it in a using
        /// block and draw the content only when it is open.
        /// </summary>
        public readonly struct Section : IDisposable
        {
            public readonly bool IsOpen;

            /// <summary>Free space for a button at the right end of the header.</summary>
            public readonly Rect Corner;

            public Section(string title, string icon, bool openAtFirst = true, bool hasCorner = false, string note = null)
            {
                string key = "SunShine.CameraRecorder.Open." + title;
                IsOpen = EditorPrefs.GetBool(key, openAtFirst);

                Rect card = EditorGUILayout.BeginVertical(IsOpen ? Card : ClosedCard);
                Fill(card, CardColor, Radius);
                Outline(card, CardBorder, Radius);

                Rect header = GUILayoutUtility.GetRect(0, HeaderHeight, GUILayout.ExpandWidth(true));
                Corner = new Rect(header.xMax - 20, header.y + 4, 24, 20);
                bool enabled = GUI.enabled;
                GUI.enabled = true; // a card opens also when its settings are locked
                var click = new Rect(card.x, header.y, (hasCorner ? Corner.x : card.xMax) - card.x, header.height);
                if (GUI.Button(click, GUIContent.none, GUIStyle.none))
                {
                    EditorPrefs.SetBool(key, !IsOpen);
                    GUIUtility.keyboardControl = 0; // a field that is hidden now must not keep the focus
                    GUIUtility.ExitGUI(); // the layout of this event was made for the old state
                }
                EditorGUIUtility.AddCursorRect(click, MouseCursor.Link);

                if (Event.current.type == EventType.Repaint)
                    EditorStyles.foldout.Draw(new Rect(header.x - 4, header.y + 6, 14, IconSize), GUIContent.none, false, false, IsOpen, false);
                DrawIcon(new Rect(header.x + 13, header.y + 6, IconSize, IconSize), Icon(icon));
                var text = new Rect(header.x + 35, header.y, click.xMax - header.x - 43, header.height);
                Label(text, new GUIContent(title), true);
                if (note != null) Subtitle(text, note, TextAnchor.MiddleRight);
                GUI.enabled = enabled;
                if (!IsOpen) return;
                Line(new Rect(card.x + 1, header.yMax, card.width - 2, 1));
                GUILayout.Space(8);
            }

            public void Dispose() => EditorGUILayout.EndVertical();
        }

        /// <summary>A wide button with a symbol, for the dark panel. It looks the same in both themes.</summary>
        public static bool PanelButton(Rect rect, string label, Symbol symbol, bool enabled, bool primary)
        {
            Color color = primary ? Red : new Color32(0x45, 0x45, 0x45, 255);
            Event current = Event.current;
            if (enabled && rect.Contains(current.mousePosition)) color = Color.Lerp(color, Color.white, 0.12f);
            Color text = Color.white;
            if (!enabled)
            {
                color.a = primary ? 0.35f : 0.5f;
                text.a = 0.4f;
            }

            bool clicked;
            using (new EditorGUI.DisabledScope(!enabled)) clicked = GUI.Button(rect, GUIContent.none, GUIStyle.none);
            if (enabled) EditorGUIUtility.AddCursorRect(rect, MouseCursor.Link);
            Fill(rect, color, 5);

            const float symbolSize = 10, gap = 8;
            var content = new GUIContent(label);
            Text.fontSize = 12;
            Text.fontStyle = FontStyle.Bold;
            float width = Text.CalcSize(content).x + 2;
            float x = Mathf.Round(rect.center.x - (symbolSize + gap + width) / 2);
            DrawSymbol(new Rect(x, Mathf.Round(rect.center.y - symbolSize / 2), symbolSize, symbolSize), symbol, text);
            ColoredText(new Rect(x + symbolSize + gap, rect.y, width, rect.height), content, text, 12, TextAnchor.MiddleLeft, true);
            return clicked;
        }

        public enum Symbol
        {
            Record,
            Stop,
            Pause,
            Resume
        }

        static void DrawSymbol(Rect rect, Symbol symbol, Color color)
        {
            switch (symbol)
            {
                case Symbol.Record:
                    Fill(rect, color, rect.width / 2);
                    break;
                case Symbol.Stop:
                    Fill(rect, color, 2);
                    break;
                case Symbol.Pause:
                    Fill(new Rect(rect.x + 1, rect.y, 3, rect.height), color, 1);
                    Fill(new Rect(rect.xMax - 4, rect.y, 3, rect.height), color, 1);
                    break;
                case Symbol.Resume:
                    for (int i = 0; i < 9; i++) // a triangle of columns
                        Fill(new Rect(rect.x + 1 + i, rect.y + i * 0.55f, 1, rect.height - i * 1.1f), color);
                    break;
            }
        }
    }
}
