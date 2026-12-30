using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;
using Mode = DCFApixels.WhimShader.WhimShaderLabImport.ImportMode;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckBranchChoices(string monitor) =>
            CheckGraphView(monitor, "Branch Choices", host => host.CheckChoices(monitor));

        async Task<object> CheckChoices(string monitor)
        {
            var folder = Directory.CreateDirectory(Path.GetFullPath("Temp/WhimShader/BranchChoices/" + monitor)).FullName;
            var checks = new List<string>();
            void Check(bool ok, string message)
            {
                validationGuard.Check();
                if (!ok) throw new InvalidOperationException(message + " · " + folder);
                checks.Add(message);
            }
            async Task Layout()
            {
                nextUpdate = nextEdit = 0;
                Update();
                Repaint();
                await Task.Delay(170);
                validationGuard.Check();
            }
            var keyword = new ShaderKeyword(KeywordType.Boolean) { value = 1 };
            Graph.AddGraphInput(keyword);
            var key = new KeywordNode { keyword = keyword };
            var branch = new BranchNode();
            var geometry = new WhimGeometryBranchNode();
            var pass = new WhimShaderPassSwitchNode();
            int shadow = pass.AddPass(2).id;
            var source = new BooleanNode();
            void Put(AbstractMaterialNode node, float x, float y)
            {
                var state = node.drawState;
                state.position = new Rect(x, y, 0, 0);
                node.drawState = state;
                node.previewExpanded = false;
                Graph.AddNode(node, usePreviewPref: false);
            }
            Put(branch, -1200, -460);
            Put(key, -1200, -230);
            Put(geometry, -1200, 0);
            Put(pass, -1200, 230);
            Put(source, -1800, -470);
            Graph.ValidateGraph();
            layout.hidePreview = true;
            CreateGUI();
            await Layout();
            var canvas = editor.graphView;
            MaterialNodeView View(AbstractMaterialNode node) => canvas.nodes.OfType<MaterialNodeView>().Single(v => v.node == node);
            VisualElement Mark(AbstractMaterialNode node, int slot) => View(node).Query<ShaderPort>().ToList()
                .Single(p => p.slot.id == slot).Q("branch-choice");
            bool Active(AbstractMaterialNode node, int slot) => Mark(node, slot).ClassListContains("whimshader-selected");
            async Task Picture(AbstractMaterialNode node, string name)
            {
                var at = node.drawState.position.position;
                canvas.UpdateViewTransform(new Vector3(404 - at.x, 120 - at.y, 0), Vector3.one);
                await Layout();
                CaptureRoutingNode(View(node), Path.Combine(folder, name + ".png"));
            }
            await Picture(branch, "Branch");
            Check(Mark(branch, 0) == null && Active(branch, 2) && !Active(branch, 1) &&
                Mark(branch, 2).worldBound.width > 0, "Boolean default highlights False, no predicate dot");
            branch.FindInputSlot<BooleanMaterialSlot>(0).value = true;
            branch.Dirty(ModificationScope.Node);
            await Layout();
            Check(Active(branch, 1) && !Active(branch, 2), "Boolean edit selects True");
            var edge = Graph.Connect(source.GetOutputSlots<MaterialSlot>().Single().slotReference, branch.GetSlotReference(0));
            await Layout();
            Check(edge != null && !Active(branch, 1) && !Active(branch, 2), "Wired predicate is dynamic");
            Graph.RemoveEdge(edge);
            await Layout();
            Check(Active(branch, 1), "Disconnect restores the predicate value");
            await Picture(key, "Keyword");
            Check(Active(key, 1) && !Active(key, 2), "Boolean keyword On");
            keyword.value = 0;
            Graph.OnKeywordChanged();
            await Layout();
            Check(Active(key, 2) && !Active(key, 1), "Boolean keyword Off");
            await Picture(geometry, "Geometry");
            Check(Mark(geometry, 3) == null && Active(geometry, 1), "Positive geometry predicate");
            geometry.FindInputSlot<Vector1MaterialSlot>(3).value = -1;
            geometry.Dirty(ModificationScope.Node);
            await Layout();
            Check(Active(geometry, 2), "Negative geometry predicate");
            pass.SetPreviewPass("2");
            await Picture(pass, "Fallback");
            Check(Active(pass, WhimShaderPassSwitchNode.Default) && !Active(pass, shadow), "Empty pass falls back to Default");
            Graph.Connect(branch.GetOutputSlots<MaterialSlot>().Single().slotReference, pass.GetSlotReference(shadow));
            await Layout();
            Check(Active(pass, shadow), "Connected pass override");
            pass.SetPreviewPass("1");
            await Layout();
            Check(!Active(pass, shadow) && Active(pass, WhimShaderPassSwitchNode.Default), "Pass change updates markers");
            var dropdown = new ShaderDropdown { value = 1 };
            var option = new DropdownNode { dropdown = dropdown };
            Check(WhimShaderBranchChoice.Read(option).input == option.GetSlotIdForActiveSelection(), "Sub Graph dropdown default");
            var entries = new ShaderKeyword(KeywordType.Enum) { value = 2 };
            Check(WhimShaderBranchChoice.Read(new KeywordNode { keyword = entries }).input == entries.entries[2].id, "Enum keyword entry ID");
            Check(previewService.RawRenderCount == 0 && previewService.ShaderBuildCount == 0, "No shader preview work");
            return new { passed = true, checks, folder };
        }
    }

    public static partial class WhimShaderExpansionValidation
    {
        // One in-memory comparison at the importer's normal display resolution.
        public static async Task<object> CheckImportUI(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            var checks = new List<string>();
            var folder = Directory.CreateDirectory(Path.GetFullPath("Temp/WhimShader/ImportUI/" + monitor)).FullName;
            var window = ScriptableObject.CreateInstance<WhimShaderImportWindow>();
            var ui = window.rootVisualElement;
            Shader shader = null;
            Material material = null;
            void Check(bool ok, string message)
            {
                guard.Check();
                if (!ok) throw new InvalidOperationException(message + " · " + folder);
                checks.Add(message);
            }
            void Click(string id)
            {
                using var evt = NavigationSubmitEvent.GetPooled();
                evt.target = ui.Q<Button>(id);
                ui.Q<Button>(id).SendEvent(evt);
            }
            void Input(string code, Material selected = null)
            {
                guard.Check();
                window.Review("Assets/Review.shader", selected, () => code, () => shader, () => guard.Check());
            }
            async Task Picture(string id)
            {
                guard.Check();
                window.Repaint();
                await Task.Delay(220);
                guard.Check();
                WhimShaderWindow.CaptureRoutingNode(ui, Path.Combine(folder, id + ".png"));
            }
            try
            {
                window.ShowUtility();
                window.position = new Rect(80, 70, 800, 600);
                string Plain(string flags) => ForwardLit.Replace("NAME", "Review").Replace("FLAGS", flags).Replace("SURFACE", Copper);
                var code = Plain("");
                shader = ShaderUtil.CreateShaderAsset(code, false);
                shader.hideFlags = HideFlags.HideAndDontSave;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                Input(code, material);
                await Picture("Ready");
                Check(ui.Q<Label>("import-ready") != null && ui.Q<EnumField>("import-mode") == null &&
                    ui.Q<Toggle>("keep-bindings") == null, "Lighting pragmas do not expose the mode");
                Check(ui.Q<UnityEditor.UIElements.ObjectField>("source-material").value == material &&
                    ui.Q<Label>("import-counts").text.Contains("0 keywords") &&
                    ui.Q<Button>("create-graph").enabledSelf, "Material preselection and graph counts");
                Check(!ui.Q<Foldout>("import-details").value && !ui.Q<Foldout>("import-warnings").value,
                    "Collapsed diagnostic sections");
                List<Image> Images() => ui.Q("import-comparison").Query<Image>().ToList();
                Check(Images().Count == 3 && Images().All(i => i.image == null), "No automatic comparison");
                Click("compare");
                await Picture("Comparison");
                Check(Images().All(i => i.image != null && i.worldBound.height > 0), "Three comparison panels on demand");
                var textures = Images().Select(i => i.image).ToArray();
                Input(VariantShader("States", "", "", Copper, true));
                Check(ui.Q<EnumField>("import-mode") == null && ui.Q<Toggle>("keep-bindings").value &&
                    textures.All(t => t == null), "State-only shader and comparison cleanup");
                ui.Q<Toggle>("keep-bindings").value = false;
                Check(!ui.Q<Toggle>("keep-bindings").value && ui.Q<Label>("import-ready") != null,
                    "State-only shader can bake bindings");
                ui.Q<Toggle>("keep-bindings").value = true;
                const string flag = "#pragma shader_feature_local _ WARM";
                Input(Plain(flag));
                Check(ui.Q<EnumField>("import-mode")?.value.Equals(Mode.PreserveKeywords) == true &&
                    ui.Q<Label>("import-counts").text.Contains("1 keyword"), "Editable keyword count");
                string many = string.Join("\n", Enumerable.Range(0, 5).Select(i => flag + i));
                Input(Plain(many));
                await Picture("Limit");
                Check(ui.Q<Button>("bake-variant") != null && ui.Q<Foldout>("import-details").value &&
                    !ui.Q<Button>("create-graph").enabledSelf, "Variant overflow offers Bake with details");
                Click("bake-variant");
                await Picture("Baked");
                Check(ui.Q<Button>("create-graph").enabledSelf && ui.Q<EnumField>("import-mode").value.Equals(Mode.BakeVariant)
                    && ui.Q<Label>("import-counts").text.Contains("0 keywords"), "Bake recovers the import");
                Input("not shaderlab");
                Check(ui.Q<HelpBox>("import-error") != null && ui.Q<Button>("bake-variant") == null &&
                    !ui.Q<Button>("create-graph").enabledSelf, "Parse errors do not offer Bake");
                return new { passed = true, checks, folder };
            }
            finally
            {
                window.Close();
                if (material != null) UnityEngine.Object.DestroyImmediate(material);
                if (shader != null) UnityEngine.Object.DestroyImmediate(shader);
            }
        }
    }
}
