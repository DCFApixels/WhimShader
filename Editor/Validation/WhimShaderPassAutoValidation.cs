using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.UIElements;
using Switch = DCFApixels.WhimShader.WhimShaderPassSwitchNode;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckPassAuto(string monitor) =>
            CheckGraphView(monitor, "Pass Auto", host => host.ValidatePassAuto(monitor));

        async Task<object> ValidatePassAuto(string monitor)
        {
            var checks = new List<string>();
            void Check(bool ok, string label)
            {
                validationGuard.Check();
                if (!ok) throw new InvalidOperationException($"Pass Auto ({checks.Count} passed): {label}");
                checks.Add(label);
            }
            async Task Layout()
            {
                validationGuard.Check();
                SyncEdit();
                Repaint();
                await Task.Delay(180);
                validationGuard.Check();
            }

            string path = "Assets/Lumen Bloom.whimshader";
            if (!File.Exists(path)) path = PackagePath + "/Documentation~/Examples/Lumen Bloom.whimshader";
            if (!File.Exists(path)) path = "WhimShader~/Documentation~/Examples/Lumen Bloom.whimshader";
            string original = File.ReadAllText(path);
            var graph = WhimShaderApi.Clone(null, original);
            Undo.ClearUndo(graphObject);
            DestroyImmediate(graphObject);
            graphObject = graph.owner;
            var rim = WhimCustomPass.Target(graph).customPasses.Single(p => p.lightMode == "WhimGoldRim");
            var color = (Switch)graph.GetNodes<BlockNode>().Single(n =>
                n.descriptor == WhimSurfaceBlocks.Color).GetInputNodeFromSlot(0);
            var alpha = graph.GetNodes<Switch>().Single(s => !s.Geometry && s != color && s.For(rim) != null);
            var gold = color.GetInputNodeFromSlot(color.Selected(rim));
            var baseColor = color.GetInputNodeFromSlot(color.Selected(1));
            // A downstream observer on the isolated copy does not feed the final shader.
            var sink = new SineNode();
            graph.AddNode(sink, usePreviewPref: false);
            graph.Connect(color.GetSlotReference(Switch.Output), sink.GetSlotReference(0));
            color.previewExpanded = alpha.previewExpanded = sink.previewExpanded = true;
            graph.ValidateGraph();
            CreateGUI();
            PreviewService.SetFinalPreviewSettings(new WhimShaderNodePreviewSettings { mode = WhimShaderPreviewMode.ThreeD });
            await Layout();
            var menu = PreviewPassMenu();
            var canvas = editor.graphView;
            MaterialNodeView View(Switch node) => canvas.nodes.OfType<MaterialNodeView>().Single(v => v.node == node);
            bool Active(Switch node, int id) => View(node).Query<ShaderPort>().ToList()
                .Single(p => p.slot.id == id).Q("branch-choice").ClassListContains("whimshader-selected");
            DropdownField Choice() => nodeSettings.Q<DropdownField>("switch-preview-pass") ??
                throw new InvalidOperationException("Missing Preview → Pass");
            async Task Select(string name)
            {
                SelectPassItem(menu, name);
                await Layout();
            }
            async Task Pin(string name)
            {
                var field = Choice();
                field.index = field.choices.IndexOf(name);
                await Layout();
                Check(Choice().value == name, "Selected " + name);
            }
            bool UsingGold(bool goldActive) => PreviewService.ValidationDependency(sink, gold) == goldActive &&
                PreviewService.ValidationDependency(sink, baseColor) != goldActive;
            workspace.Reveal(ShaderGraphPanelKind.NodeSettings);
            canvas.ClearSelection();
            canvas.AddToSelection(View(color));
            await Layout();
            nodeSettings.Q<Foldout>("node-preview-settings").value = true;
            Check(color.PreviewPass == Switch.Auto && alpha.PreviewPass == Switch.Auto, "Lumen Bloom defaults to Auto");
            var before = MultiJson.Serialize(graph);
            var folder = Directory.CreateDirectory(Path.GetFullPath($"Temp/WhimShader/Previews/PassAuto-{monitor}")).FullName;
            Texture2D final = null, node = null;
            try
            {
                var labels = new[] { "Forward", rim.name, "Combined" };
                for (int i = 0; i < labels.Length; i++)
                {
                    await Select(labels[i]);
                    bool solo = i == 1;
                    string expected = solo ? rim.name : "Forward";
                    Check(Choice().value == $"Auto ({expected})" && menu.text == labels[i], labels[i] + " Auto label");
                    Check(Active(color, solo ? color.Selected(rim) : color.Selected(1)) &&
                        Active(alpha, solo ? alpha.Selected(rim) : alpha.Selected(1)) && UsingGold(solo),
                        labels[i] + " color, alpha and downstream dependency");
                    Check(!View(color).Query<ShaderPort>().ToList().Any(p => p.slot.id != (solo ? color.Selected(rim) : color.Selected(1)) &&
                        p.Q("branch-choice")?.ClassListContains("whimshader-selected") == true), "One preview input per switch");
                    ReadPreviewColumn(await PreviewService.DrawPassForValidation(), ref final, i);
                    ReadPreviewColumn(await PreviewService.DrawPassForValidation(color), ref node, i);
                }
                int Differences(Texture2D image, int a, int b)
                {
                    var pixels = image.GetPixels32();
                    int width = image.width / 3, changed = 0;
                    for (int y = 0; y < image.height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int i = y * image.width + x;
                        if (!pixels[i + width * a].Equals(pixels[i + width * b])) changed++;
                    }
                    return changed;
                }
                final.Apply(false, false);
                node.Apply(false, false);
                File.WriteAllBytes(Path.Combine(folder, "Shader.png"), final.EncodeToPNG());
                File.WriteAllBytes(Path.Combine(folder, "Switch.png"), node.EncodeToPNG());
                int combined = Differences(final, 0, 2), changed = Differences(node, 0, 1), fallback = Differences(node, 0, 2);
                Check(combined > 0 && Differences(final, 1, 2) > 0, $"Combined differs from both solo passes ({combined} pixels vs Forward)");
                Check(changed > 0 && fallback == 0, $"Switch Gold Rim delta {changed}, Combined delta {fallback}");
                Check(before == MultiJson.Serialize(graph), "Pass navigation does not edit graph data");
                await Pin("Custom · " + rim.name);
                Check(UsingGold(true) && Active(alpha, alpha.Selected(1)) && menu.text == "Combined",
                    "Gold Rim pinned only on color during Combined");
                await Select("Forward");
                Check(UsingGold(true) && Active(color, color.Selected(rim)) && Active(alpha, alpha.Selected(1)), "Custom pin survives Forward");
                await Pin("Forward");
                await Select(rim.name);
                Check(UsingGold(false) && Active(color, color.Selected(1)) && Active(alpha, alpha.Selected(rim)),
                    "Explicit Forward remains pinned, alpha follows Gold Rim");
                var saved = WhimShaderApi.Clone(graph);
                try
                {
                    Check(((Switch)saved.GetNodeFromId(color.objectId)).PreviewPass == "1" &&
                        ((Switch)saved.GetNodeFromId(alpha.objectId)).PreviewPass == Switch.Auto, "Manual and Auto round trip");
                }
                finally { DestroyImmediate(saved.owner); }
                await Pin("Auto (" + rim.name + ")");
                Check(UsingGold(true) && Active(color, color.Selected(rim)), "Rejoin current pass");
                await Select("Combined");
                Check(UsingGold(false) && Active(alpha, alpha.Selected(1)), "Combined fallback restored");
                Check(File.ReadAllText(path) == original, "Source graph untouched");
                return new { passed = true, checks, path, folder };
            }
            finally
            {
                if (node != null) DestroyImmediate(node);
                if (final != null) DestroyImmediate(final);
            }
        }
    }

    internal sealed partial class WhimShaderPreviewService
    {
        internal bool ValidationDependency(AbstractMaterialNode node, AbstractMaterialNode input) =>
            entries.TryGetValue(node, out var entry) && entry.dependencies.Contains(input);
    }
}
