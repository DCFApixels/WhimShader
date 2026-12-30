using System;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;
using BlendMode = UnityEngine.Rendering.BlendMode;
using CompareFunction = UnityEngine.Rendering.CompareFunction;

namespace DCFApixels.WhimShader
{
    // Keep the native URP fields, including conditional controls, validation and Undo.
    // Only their location and the presentation of imported overrides belong to the dock.
    internal sealed class WhimShaderSettings : ScrollView
    {
        internal sealed class Sections { internal bool advanced, imports; }

        readonly GraphData graph;
        readonly UniversalTarget target;
        readonly WhimSurfaceSubTarget surface;
        readonly Action changed;
        readonly Action<string> undo;
        readonly VisualElement primary = new() { name = "shader-surface" };
        readonly Foldout advanced = new() { name = "shader-advanced", text = "Advanced" };
        readonly Foldout imports = new() { name = "shader-imports", text = "Import Settings" };
        readonly WhimCustomPassSettings passes;
        bool showingImported;

        internal WhimShaderSettings(GraphData graph, UniversalTarget target, WhimSurfaceSubTarget surface,
            Action changed, Action passesChanged, Action<string> undo, Sections sections) : base(ScrollViewMode.Vertical)
        {
            this.graph = graph;
            this.target = target;
            this.surface = surface;
            this.changed = changed;
            this.undo = undo;
            sections ??= new Sections();
            style.flexGrow = 1;
            style.minHeight = 0;
            AddToClassList("whimshader-urp-settings");
            primary.AddToClassList("whimshader-surface-section");
            advanced.AddToClassList("whimshader-surface-section");
            imports.AddToClassList("whimshader-surface-section");
            advanced.value = sections.advanced;
            imports.value = sections.imports;
            advanced.RegisterValueChangedCallback(e => { if (e.target == advanced) sections.advanced = e.newValue; });
            imports.RegisterValueChangedCallback(e => { if (e.target == imports) sections.imports = e.newValue; });
            advanced.contentContainer.style.marginLeft = imports.contentContainer.style.marginLeft = 0;
            Add(primary);
            Add(advanced);
            Add(imports);
            showingImported = surface.UseImportedStates;
            passes = new WhimCustomPassSettings(graph, passesChanged, undo, this);
            Add(passes);
            RefreshSurface();
        }

        internal void RefreshSurface()
        {
            primary.Clear();
            advanced.Clear();
            var fields = new TargetPropertyGUIContext(graph.ValidateGraph);
            surface.AddSurfaceOptions(ref fields, changed, undo);
            // SG 17.7 uses stable labels for these rows. Keep any extra controls
            // (including URP warnings and dependent stencil fields) under Advanced.
            foreach (var row in fields.Children().ToList())
            {
                string title = ((row as PropertyRow)?.label as Label)?.text;
                var section = title is "Surface Type" or "Blending Mode" or "Render Face" or
                    "Alpha Clipping" or "Cast Shadows" or "Receive Shadows" ? primary : (VisualElement)advanced;
                section.Add(row);
                if (title != null && row.childCount != 0) BindImportedField(title, row[0]);
            }
            // URP omits the editors in these modes. An imported pass can still
            // specify the literal state or a property binding independently.
            if (surface.UseImportedStates)
            {
                var states = surface.importedStates;
                if (target.surfaceType == SurfaceType.Opaque && !string.IsNullOrEmpty(states.blend))
                    AddOverride(primary, "Blending Mode", "Blend", states.blend);
                if (!target.overrideDepthState)
                {
                    AddOverride(advanced, "Write Depth", "ZWrite", states.zWrite);
                    AddOverride(advanced, "Depth Test", "ZTest", states.zTest);
                }
            }
            if (showingImported != surface.UseImportedStates)
            {
                showingImported = surface.UseImportedStates;
                if (surface.customPasses.Any(p => p.importedStates.Any)) passes.Refresh();
            }
            RefreshImports();
        }

        void AddOverride(VisualElement section, string label, string state, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            var row = new PropertyRow(new Label(label));
            row.Add(new Binding(this, state, value, null));
            section.Add(row);
        }

        internal void BindImportedField(string title, VisualElement field, WhimCustomPass pass = null)
        {
            if (!surface.UseImportedStates) return;
            var states = pass?.importedStates ?? surface.importedStates;
            var (state, value) = title switch
            {
                "Render Face" => ("Cull", states.cull),
                "Blending Mode" or "Blend" => ("Blend", states.blend),
                "Write Depth" or "ZWrite" => ("ZWrite", states.zWrite),
                "Depth Test" or "ZTest" => ("ZTest", states.zTest),
                _ => (null, null)
            };
            if (string.IsNullOrEmpty(value)) return;
            var parent = field.hierarchy.parent;
            field.RemoveFromHierarchy();
            parent.Add(new Binding(this, state, value, pass));
        }

        internal void RefreshImports()
        {
            bool hasStates = surface.HasImportedStates;
            if (!hasStates && !surface.HasImportedLighting)
            {
                imports.RemoveFromHierarchy();
                return;
            }
            if (imports.parent == null) Insert(2, imports);
            imports.Clear();
            var options = new TargetPropertyGUIContext(graph.ValidateGraph);
            surface.AddImportOptions(options, changed, undo);
            imports.Add(options);
            if (!hasStates) return;
            Line(surface.UseImportedStates
                ? "Materials can override bound values. Turn off Use Imported States to edit the graph settings."
                : "Graph settings are active. The imported values are kept.").name = "import-note";
            if (!surface.UseImportedStates) return;
            if (surface.importedQueue >= 0)
                Line("Render Queue  " + surface.importedQueue).name = "import-queue";
            Sources("Forward", surface.importedStates);
            foreach (var pass in surface.customPasses) Sources(pass.name, pass.importedStates);

            Label Line(string text)
            {
                var label = new Label(text) { enableRichText = false };
                label.AddToClassList("whimshader-import-line");
                imports.Add(label);
                return label;
            }

            void Sources(string name, WhimImportedStates states)
            {
                if (!states.Any) return;
                Line(name).AddToClassList("whimshader-import-pass");
                Source("Cull", states.cull);
                Source("Blend", states.blend);
                Source("ZWrite", states.zWrite);
                Source("ZTest", states.zTest);
                Source("AlphaToMask", states.alphaToMask);
                void Source(string state, string value)
                {
                    if (string.IsNullOrEmpty(value)) return;
                    var text = state + " " + value;
                    Line(text).tooltip = text;
                }
            }
        }

        void RevealImports()
        {
            RevealSection(imports, !imports.value);
            imports.value = true;
        }

        internal void RevealSection(VisualElement section, bool waitForLayout)
        {
            // Until the section is laid out, the scroll range still excludes its contents.
            if (waitForLayout) section.RegisterCallback<GeometryChangedEvent>(LaidOut);
            else Scroll();

            void LaidOut(GeometryChangedEvent evt)
            {
                if (evt.newRect.height <= 0) return;
                section.UnregisterCallback<GeometryChangedEvent>(LaidOut);
                section.schedule.Execute(Scroll);
            }
            void Scroll() => scrollOffset = section.ChangeCoordinatesTo(contentContainer, Vector2.zero);
        }

        internal void RefreshBindings(string property = null)
        {
            if (!surface.UseImportedStates || imports.parent == null || !surface.HasImportedStates) return;
            this.Query<Binding>().ForEach(b =>
            {
                if (property == null || b.expression.Contains("[" + property + "]")) b.Refresh(graph);
            });
        }

        sealed class Binding : Button
        {
            internal readonly string expression;
            readonly string state;
            readonly WhimCustomPass pass;

            internal Binding(WhimShaderSettings owner, string state, string expression, WhimCustomPass pass)
                : base(owner.RevealImports)
            {
                this.state = state;
                this.pass = pass;
                this.expression = expression;
                name = "imported-" + state;
                AddToClassList("whimshader-import-binding");
                Refresh(owner.graph);
            }

            internal void Refresh(GraphData graph)
            {
                string Resolve(Match match)
                {
                    string reference = match.Groups[1].Value;
                    if (graph.properties.FirstOrDefault(p => p.referenceName == reference) is not Vector1ShaderProperty field ||
                        !field.generatePropertyBlock) return "Missing";
                    int value = (int)field.value;
                    if (field.value != value) return "Invalid";
                    return state switch
                    {
                        "Cull" => value switch { 0 => "Both", 1 => "Back", 2 => "Front", _ => "Invalid" },
                        "ZWrite" => value switch { 0 => "Off", 1 => "On", _ => "Invalid" },
                        "ZTest" when value is >= 0 and <= 8 => ((CompareFunction)value).ToString(),
                        "Blend" when value is >= 0 and <= 10 => ((BlendMode)value).ToString(),
                        _ => "Invalid"
                    };
                }
                string resolved = Regex.Replace(expression, @"\[(\w+)\]", Resolve);
                string label = state == "Blend" ? resolved.Split(',')[0] switch
                {
                    "One Zero" => "Off",
                    "SrcAlpha OneMinusSrcAlpha" => "Alpha",
                    "One OneMinusSrcAlpha" => "Premultiply",
                    "One One" or "SrcAlpha One" => "Additive",
                    "DstColor Zero" => "Multiply",
                    _ when resolved.Contains("Missing") => "Missing",
                    _ when resolved.Contains("Invalid") => "Invalid",
                    _ => "Custom"
                } : resolved;
                text = label + " · Imported";
                tooltip = (pass?.name ?? "Forward") + " · " + state + " " + expression +
                    "\nGraph default: " + resolved + "\nOpen Import Settings to switch to graph controls.";
            }
        }
    }
}
