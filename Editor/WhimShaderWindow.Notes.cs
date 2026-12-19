// Adapted from WhimTex ShaderGraphWindow.Annotations.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEngine;
using UnityEngine.UIElements;
using NoteView = UnityEditor.ShaderGraph.Drawing.StickyNote;
using Presentation = DCFApixels.WhimShader.WhimShaderNodePresentationMetadata;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        readonly Dictionary<NoteView, NoteBinding> noteBindings = new();

        void RefreshNotes()
        {
            var metadata = Graph.GetNodes<Presentation>().FirstOrDefault();
            metadata?.noteHues?.RemoveAll(h => h == null || !Graph.stickyNotes.Any(n => n.objectId == h.noteId));
            var notes = editor.graphView.Query<NoteView>().ToList();
            foreach (var old in noteBindings.Keys.Except(notes).ToList()) noteBindings.Remove(old);
            foreach (var note in notes)
            {
                if (!noteBindings.TryGetValue(note, out var binding))
                    noteBindings.Add(note, binding = new NoteBinding(note));
                binding.Set(metadata?.noteHues?.Find(h => h.noteId == note.userData.objectId)?.shift ?? 0);
            }
        }

        bool TryNoteMenu(ContextualMenuPopulateEvent evt, VisualElement target)
        {
            var note = target as NoteView ?? target?.GetFirstAncestorOfType<NoteView>();
            if (note == null || !noteBindings.TryGetValue(note, out var binding)) return false;
            evt.menu.AppendAction("Hue…", _ => UnityEditor.PopupWindow.Show(note.worldBound,
                new NoteHuePopup(this, note.userData.objectId, binding)),
                Editable ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            return true;
        }

        void SetNoteHue(string id, float degrees)
        {
            if (!Editable || !float.IsFinite(degrees) || !Graph.stickyNotes.Any(n => n.objectId == id)) return;
            degrees = Mathf.Clamp(degrees, -180, 180);
            var item = Graph.GetNodes<Presentation>().FirstOrDefault()?.noteHues?.Find(h => h.noteId == id);
            if ((item?.shift ?? 0) == degrees) return;
            graphObject.RegisterCompleteObjectUndo("Change Note Hue");
            var metadata = Presentation.GetOrCreate(Graph);
            metadata.noteHues ??= new();
            if (degrees == 0) metadata.noteHues.Remove(item);
            else if (item != null) item.shift = degrees;
            else metadata.noteHues.Add(new Presentation.NoteHue { noteId = id, shift = degrees });
            metadata.Dirty(ModificationScope.Layout);
            foreach (var pair in noteBindings)
                if (pair.Key.userData.objectId == id) pair.Value.Set(degrees);
            graphObject.isDirty = localEdit = true;
            nextUpdate = 0;
        }

        sealed class NoteBinding
        {
            readonly NoteView note;
            readonly VisualElement[] colorSurfaces;
            readonly NoteColors[] nativeColors;
            int theme;
            bool colorsReady;
            internal float Degrees { get; private set; }
            internal NoteBinding(NoteView view)
            {
                note = view;
                var surfaces = new List<VisualElement> { note };
                void Collect(VisualElement element)
                { if (element == null) return; surfaces.Add(element); foreach (var child in element.Children()) Collect(child); }
                Collect(note.Q("node-border"));
                colorSurfaces = surfaces.ToArray();
                nativeColors = new NoteColors[colorSurfaces.Length];
                theme = (int)note.theme;
                note.RegisterCallback<GeometryChangedEvent>(_ => { if (!colorsReady) { ReadNativeColors(); ApplyHue(); } });
                note.generateVisualContent += _ =>
                {
                    if (theme != (int)note.theme)
                    {
                        theme = (int)note.theme;
                        colorsReady = false;
                        note.schedule.Execute(() => { Clear(); note.MarkDirtyRepaint(); });
                    }
                    else if (!colorsReady) { ReadNativeColors(); note.schedule.Execute(ApplyHue); }
                };
            }
            internal void Set(float degrees)
            {
                if (Degrees == degrees) return;
                Degrees = degrees;
                ApplyHue();
            }
            void Clear() { foreach (var surface in colorSurfaces) NoteColors.Clear(surface); }
            void ReadNativeColors()
            {
                for (int i = 0; i < colorSurfaces.Length; i++) nativeColors[i] = new NoteColors(colorSurfaces[i].resolvedStyle);
                colorsReady = true;
            }
            internal float NativeHue
            {
                get { Color.RGBToHSV(colorsReady ? nativeColors[0].background : note.resolvedStyle.backgroundColor, out float h, out _, out _); return h; }
            }
            void ApplyHue()
            {
                if (Degrees == 0) { Clear(); return; }
                if (!colorsReady || note.panel == null) return;
                for (int i = 0; i < colorSurfaces.Length; i++) nativeColors[i].Apply(colorSurfaces[i], Degrees);
            }
            readonly struct NoteColors
            {
                internal readonly Color background;
                readonly Color foreground, left, right, top, bottom;
                internal NoteColors(IResolvedStyle style)
                {
                    background = style.backgroundColor; foreground = style.color;
                    left = style.borderLeftColor; right = style.borderRightColor;
                    top = style.borderTopColor; bottom = style.borderBottomColor;
                }
                static Color Shift(Color color, float degrees)
                {
                    Color.RGBToHSV(color, out float h, out float s, out float v);
                    if (s == 0) return color;
                    var result = Color.HSVToRGB(Mathf.Repeat(h + degrees / 360f, 1), s, v); result.a = color.a; return result;
                }
                internal void Apply(VisualElement element, float degrees)
                {
                    var style = element.style;
                    style.backgroundColor = Shift(background, degrees); style.color = Shift(foreground, degrees);
                    style.borderLeftColor = Shift(left, degrees); style.borderRightColor = Shift(right, degrees);
                    style.borderTopColor = Shift(top, degrees); style.borderBottomColor = Shift(bottom, degrees);
                }
                internal static void Clear(VisualElement element)
                {
                    var style = element.style;
                    style.backgroundColor = StyleKeyword.Null; style.color = StyleKeyword.Null;
                    style.borderLeftColor = StyleKeyword.Null; style.borderRightColor = StyleKeyword.Null;
                    style.borderTopColor = StyleKeyword.Null; style.borderBottomColor = StyleKeyword.Null;
                }
            }
        }

        sealed class NoteHuePopup : PopupWindowContent
        {
            readonly WhimShaderWindow window;
            readonly string id;
            readonly NoteBinding binding;
            internal NoteHuePopup(WhimShaderWindow window, string id, NoteBinding binding)
            { this.window = window; this.id = id; this.binding = binding; }
            public override Vector2 GetWindowSize() => new Vector2(300, 2 * EditorGUIUtility.singleLineHeight + 4 * EditorGUIUtility.standardVerticalSpacing);
            public override void OnGUI(Rect rect) { }
            public override void OnOpen()
            {
                var root = editorWindow.rootVisualElement;
                var slider = new Slider(-180, 180) { showInputField = true, name = "note-hue" };
                slider.SetValueWithoutNotify(binding.Degrees);
                slider.RegisterValueChangedCallback(e => { if (window != null) window.SetNoteHue(id, e.newValue); });
                root.Add(slider);
                var ramp = new VisualElement { pickingMode = PickingMode.Ignore };
                ramp.style.height = EditorGUIUtility.standardVerticalSpacing * 2;
                ramp.generateVisualContent += context =>
                {
                    var painter = context.painter2D;
                    float width = ramp.contentRect.width / 72f;
                    for (int i = 0; i < 72; i++)
                    {
                        painter.strokeColor = Color.HSVToRGB(Mathf.Repeat(binding.NativeHue + i / 72f - .5f, 1), 1, 1);
                        painter.lineWidth = width + 1;
                        painter.BeginPath();
                        painter.MoveTo(new Vector2((i + .5f) * width, 0));
                        painter.LineTo(new Vector2((i + .5f) * width, ramp.contentRect.height));
                        painter.Stroke();
                    }
                };
                root.Add(ramp);
                root.Add(new Button(() => slider.value = 0) { text = "Reset Hue" });
            }
        }
    }
}
