using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.ShaderGraph;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimCustomPassSettings : VisualElement
    {
        readonly GraphData graph;
        readonly List<WhimCustomPass> passes;
        readonly Action changed;
        readonly Action<string> undo;
        readonly Foldout list = new() { name = "custom-passes", value = false };
        readonly HashSet<string> expanded = new();
        readonly HashSet<string> advanced = new();

        internal WhimCustomPassSettings(GraphData graph, Action changed, Action<string> undo)
        {
            this.graph = graph;
            this.changed = changed;
            this.undo = undo;
            passes = WhimCustomPass.Target(graph).customPasses;
            Add(list);
            list.contentContainer.style.marginLeft = 0;
            list.Q<Toggle>().style.marginRight = EditorGUIUtility.singleLineHeight * 1.5f;
            Add(new Button(() =>
            {
                var menu = new GenericMenu();
                foreach (var option in WhimCustomPass.Presets)
                    menu.AddItem(new GUIContent(option.label), false, () => AddPass(null, option.value));
                menu.ShowAsContext();
            })
            {
                text = "+", name = "add-custom-pass", tooltip = "Add Custom Pass",
                style = { position = Position.Absolute, right = 0, top = 0, height = EditorGUIUtility.singleLineHeight }
            });
            Refresh();
        }

        internal void AddPass(WhimCustomPass source, WhimCustomPass.Preset preset = WhimCustomPass.Preset.Default)
        {
            undo(source == null ? "Add Custom Pass" : "Duplicate Custom Pass");
            var pass = WhimCustomPass.Add(passes, source, preset);
            RevealPass(pass);
            changed?.Invoke();
        }

        internal void RevealPass(WhimCustomPass pass)
        {
            list.value = true;
            expanded.Add(pass.id);
            Refresh();
            var added = list.Children().Last();
            // Scroll only after layout. A newly inserted foldout initially has
            // no bounds and can be taller than the dock's entire viewport.
            added.RegisterCallback<GeometryChangedEvent>(Reveal);
            void Reveal(GeometryChangedEvent evt)
            {
                if (evt.newRect.height <= 0) return;
                added.UnregisterCallback<GeometryChangedEvent>(Reveal);
                added.schedule.Execute(() =>
                {
                    var scroll = added.GetFirstAncestorOfType<ScrollView>();
                    if (scroll != null)
                        scroll.scrollOffset = added.ChangeCoordinatesTo(scroll.contentContainer, Vector2.zero);
                });
            }
        }

        void Menu(WhimCustomPass pass)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Duplicate"), false, () => AddPass(pass));
            menu.AddItem(new GUIContent("Remove"), false, () =>
            {
                bool connected = graph.GetNodes<WhimShaderPassSwitchNode>().Any(n => n.For(pass) is { } row &&
                    row.Only(pass) && n.FindInputSlot<MaterialSlot>(row.id).isConnected);
                if (connected && !EditorUtility.DisplayDialog("Remove Custom Pass",
                    $"Remove '{pass.name}' and disconnect its exclusive Pass Switch inputs? Shared inputs will be kept.",
                    "Remove", "Cancel")) return;
                undo("Remove Custom Pass");
                WhimCustomPass.Remove(graph, pass);
                expanded.Remove(pass.id);
                advanced.Remove(pass.id);
                Refresh();
                changed?.Invoke();
            });
            menu.ShowAsContext();
        }

        void Refresh()
        {
            list.text = passes.Count == 0 ? "Custom Passes" : $"Custom Passes ({passes.Count})";
            list.Clear();
            foreach (var pass in passes)
            {
                var group = new VisualElement();
                var fold = new Foldout { name = "custom-pass-" + pass.id, text = pass.name, value = expanded.Contains(pass.id) };
                fold.Q<Toggle>().style.marginRight = EditorGUIUtility.singleLineHeight * 1.5f;
                fold.RegisterValueChangedCallback(evt =>
                {
                    if (evt.target != fold) return;
                    if (evt.newValue)
                    {
                        expanded.Add(pass.id);
                        if (fold.childCount == 0) BuildFields(fold, pass);
                    }
                    else expanded.Remove(pass.id);
                });
                group.Add(fold);
                group.Add(new Button(() => Menu(pass))
                {
                    text = "⋮", tooltip = "Custom Pass Options",
                    style = { position = Position.Absolute, right = 0, top = 0, height = EditorGUIUtility.singleLineHeight }
                });
                list.Add(group);
                if (fold.value) BuildFields(fold, pass);
            }
        }

        void BuildFields(Foldout fold, WhimCustomPass pass)
        {
            var fields = new TargetPropertyGUIContext(graph.ValidateGraph);
            fold.Add(fields);
            var warning = new HelpBox("", HelpBoxMessageType.Warning);
            warning.style.display = DisplayStyle.None;
            TextField mode = null;
            Text("Name", pass.name, false);
            mode = Text("Light Mode", pass.lightMode, true);
            mode.style.flexGrow = 1;
            mode.style.flexBasis = 0;
            mode.style.minWidth = 0;
            // SG PropertyRow owns a separate #content element beside its label.
            // Only its content should flow horizontally.
            var row = mode.hierarchy.parent;
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.Add(new Button(() =>
            {
                EditorGUIUtility.systemCopyBuffer = pass.lightMode;
                if (!pass.followName) return;
                undo("Keep Custom Pass Light Mode");
                pass.followName = false;
                changed?.Invoke();
            })
            {
                name = "copy-light-mode", tooltip = "Copy Light Mode for Render Objects → Pass Names",
                text = "Copy", style = { flexShrink = 0, marginRight = 0, height = EditorGUIUtility.singleLineHeight }
            });
            fields.Add(warning);
            Options("Render Face", pass.faces, v => pass.faces = v);
            Options("Blend", pass.blend, v => pass.blend = v);
            var extra = new Foldout { text = "Advanced", name = "pass-advanced", value = advanced.Contains(pass.id) };
            extra.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != extra) return;
                if (evt.newValue) advanced.Add(pass.id);
                else advanced.Remove(pass.id);
            });
            fold.Add(extra);
            extra.contentContainer.style.marginLeft = 0;
            fields = new TargetPropertyGUIContext(graph.ValidateGraph);
            extra.Add(fields);
            Options("ZWrite", pass.zWrite, v => pass.zWrite = v);
            Options("ZTest", pass.zTest, v => pass.zTest = v);
            Field<Enum>("Color Mask", new EnumFlagsField(pass.colorMask),
                v => pass.colorMask = (WhimCustomPass.Channels)v & WhimCustomPass.Channels.RGBA);
            var details = new TargetPropertyGUIContext(graph.ValidateGraph);
            details.style.display = pass.stencil ? DisplayStyle.Flex : DisplayStyle.None;
            Field("Stencil", new Toggle { value = pass.stencil }, enabled =>
            {
                pass.stencil = enabled;
                details.style.display = enabled ? DisplayStyle.Flex : DisplayStyle.None;
            });
            extra.Add(details);
            fields = details;
            ByteField("Reference", pass.reference, v => pass.reference = v);
            ByteField("Read Mask", pass.readMask, v => pass.readMask = v);
            ByteField("Write Mask", pass.writeMask, v => pass.writeMask = v);
            Options("Compare", pass.compare, v => pass.compare = v);
            Options("Pass", pass.pass, v => pass.pass = v);
            Options("Fail", pass.fail, v => pass.fail = v);
            Options("ZFail", pass.zFail, v => pass.zFail = v);

            TextField Text(string label, string initial, bool tag)
            {
                var field = new TextField { value = initial, isDelayed = true, name = tag ? "pass-light-mode" : "pass-name" };
                field.tooltip = tag ? "Match this value in Render Objects → Pass Names." : "Name in ShaderLab and Pass Switch.";
                fields.AddProperty<string>(label, field, evt =>
                {
                    string value = evt.newValue?.Trim() ?? "";
                    string error = WhimCustomPass.Error(passes, pass, value, tag);
                    field.SetValueWithoutNotify(error == null ? value : evt.previousValue);
                    warning.text = error ?? "";
                    warning.style.display = error == null ? DisplayStyle.None : DisplayStyle.Flex;
                    if (error != null || value == evt.previousValue) return;
                    undo("Change Custom Pass " + label);
                    if (tag)
                    {
                        pass.lightMode = value;
                        pass.followName = false;
                    }
                    else
                    {
                        pass.Rename(passes, value);
                        fold.text = pass.name;
                        mode.SetValueWithoutNotify(pass.lightMode);
                        foreach (var node in graph.GetNodes<WhimShaderPassSwitchNode>())
                            if (node.For(pass) != null) node.RefreshLabels();
                    }
                    changed?.Invoke();
                });
                return field;
            }

            void ByteField(string label, int value, Action<int> set)
            {
                var field = new IntegerField { value = value, isDelayed = true };
                Field(label, field, v =>
                {
                    v = Mathf.Clamp(v, 0, 255);
                    field.SetValueWithoutNotify(v);
                    set(v);
                });
            }

            void Options<T>(string label, T value, Action<T> set) where T : Enum =>
                Field<Enum>(label, new EnumField(value), v => set((T)v));

            void Field<T>(string label, BaseField<T> field, Action<T> set)
            {
                field.style.flexGrow = 1;
                fields.AddProperty<T>(label, field, evt =>
                {
                    undo("Change Custom Pass " + label);
                    set(evt.newValue);
                    changed?.Invoke();
                });
            }
        }
    }
}
