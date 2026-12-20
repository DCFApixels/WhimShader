using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        // Executed after the comparable Light samples, in the same disposable graph.
        internal Action PrepareHlslCheck(string folder, AbstractMaterialNode target, out object result)
        {
            validationGuard.Check();
            string path = folder + "/WhimLightCatalog.hlsl";
            const string testSource = @"// Helpers, comments and unmarked functions must stay hidden.
/*
// @whimshader-node Validation/Not A Node
*/
float WhimLightHelper(float x) { return x * 0.25; }
// @whimshader-node Validation/Light Probe
float WhimLightCatalogProbe(float amount) { return 0.25 + WhimLightHelper(amount); }
// @whimshader-node Validation/Other
void WhimLightOther(inout float amount, out float twice) { twice = 2 * amount; amount += twice; }
// @whimshader-node Validation/Other
float2 WhimLightPair(float2 xy) { return xy.yx; }
";
            if (File.Exists(path)) throw new IOException("Occupied HLSL fixture.");
            File.WriteAllText(path, testSource);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            validationGuard.Check();
            string guid = AssetDatabase.AssetPathToGUID(path);
            var watch = Stopwatch.StartNew();
            var files = WhimShaderFunctionCatalog.Entries.Where(e => e.path == path).ToList();
            double indexMs = watch.Elapsed.TotalMilliseconds;
            if (files.Count != 3 || files.Select(e => string.Join("/", e.title)).Distinct().Count() != 3 ||
                files.Any(e => e.menuPath.Contains("Not A Node")) ||
                files.Single(e => e.template.draft.entry.StartsWith("WhimLightOther(")).template.draft.ports.Count != 3)
                throw new InvalidOperationException("Incorrect tagged HLSL discovery or duplicate names.");
            int reads = WhimShaderFunctionCatalog.FilesRead;
            int builds = previewService.ShaderBuildCount;
            var request = new NodeCreationContext { screenMousePosition = position.center };
            var port = editor.graphView.GetNodeByGuid(target.objectId).Query<ShaderPort>().ToList()
                .Single(p => p.slot.isInputSlot && p.slot.RawDisplayName() == "B");

            bool Matches(CatalogChoice choice) => choice.entry.node is WhimShaderCustomFunctionNode f &&
                f.appliedInclude == guid && f.draft.entry.StartsWith("WhimLightCatalogProbe(");
            IEnumerable<CatalogChoice> Leaves(WhimShaderSearchDropdown.Item item)
            {
                if (item.data is SearchTreeEntry { userData: CatalogChoice choice }) yield return choice;
                foreach (var child in item.children)
                    foreach (var leaf in Leaves(child)) yield return leaf;
            }

            watch.Restart();
            var palette = nodePalette.Entries().Select(e => e.userData).OfType<CatalogChoice>().Single(Matches);
            var root = PrepareCreateNode(request, null);
            if (!Leaves(root).Any(Matches) || !palette.entry.title.SequenceEqual(new[] { "HLSL", "Validation", "Light Probe" }))
                throw new InvalidOperationException("Missing Light Probe in Nodes or Create Node.");
            double menuMs = watch.Elapsed.TotalMilliseconds;
            watch.Restart();
            var connected = Leaves(PrepareCreateNode(request, port)).Single(Matches);
            double connectedMs = watch.Elapsed.TotalMilliseconds;
            if (WhimShaderFunctionCatalog.FilesRead != reads || previewService.ShaderBuildCount != builds ||
                !connected.entry.node.FindSlot<MaterialSlot>(connected.entry.compatibleSlotId).isOutputSlot)
                throw new InvalidOperationException("HLSL search reread sources, compiled shaders or selected an input.");
            result = new { tagged = files.Count, indexMs, menuMs, connectedMs, repeatedReads = WhimShaderFunctionCatalog.FilesRead - reads };
            return () =>
            {
                if (!CreateNodeChoice(connected, new Vector2(-1000, -1000), connectedPort: port))
                    throw new InvalidOperationException("HLSL connection was rejected.");
                var node = Graph.GetNodes<WhimShaderCustomFunctionNode>().Single(n => n.appliedInclude == guid);
                node.previewExpanded = false;
                if (ReferenceEquals(node.draft, ((WhimShaderCustomFunctionNode)palette.entry.node).draft))
                    throw new InvalidOperationException("The catalog shared a live draft.");
            };
        }

        internal async Task CheckLightImports(string folder, AbstractMaterialNode target, AbstractMaterialNode alternate,
            string original, Func<string, Action, Task<string>> step, bool compareReconnect)
        {
            var library = folder + "/WhimLightCatalog.hlsl";
            var child = folder + "/WhimLightBias.hlsl";
            if (File.Exists(child)) throw new IOException("Occupied include fixture.");
            var source = File.ReadAllText(library);
            const string bias = "float WhimLightBias() { return 0.375; }\n";
            void Import(string path, string text)
            {
                validationGuard.Check();
                File.WriteAllText(path, text);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                validationGuard.Check();
            }
            void Connect(AbstractMaterialNode node)
            {
                if (!ConnectPorts(node.GetOutputSlots<MaterialSlot>().Single(),
                    target.GetInputSlots<MaterialSlot>().Single(p => p.RawDisplayName() == "B")))
                    throw new InvalidOperationException("Light could not switch the include probe.");
            }
            var same = await step("imports.unrelated", () => Import(child, bias));
            var changed = await step("imports.direct", () => Import(library, "#include \"WhimLightBias.hlsl\"\n" +
                source.Replace("0.25 + WhimLightHelper", "WhimLightBias() + WhimLightHelper")));
            var nested = await step("imports.nested", () => Import(child, bias.Replace("0.375", "0.25")));
            // The new include must affect exactly the one visible consumer, not the final pass.
            if (same != original || nested != original || changed.Substring(0, 64) != original.Substring(0, 64) ||
                Enumerable.Range(0, original.Length / 64).Count(i =>
                    string.CompareOrdinal(changed, i * 64, original, i * 64, 64) != 0) != 1)
                throw new InvalidOperationException("Incorrect pixels after reimporting HLSL or its relative include.");

            Undo.IncrementCurrentGroup();
            var detached = await step("imports.detach", () => Connect(alternate));
            var idle = await step("imports.idle", () => Import(child, bias));
            var restored = await step("imports.restore", () => Connect(Graph.GetNodes<WhimShaderCustomFunctionNode>().Single()));
            if (detached == changed || idle != detached || restored != changed || !HasHlslProbe(target))
                throw new InvalidOperationException("A retired program reused stale include data.");
            EndCycle();
            if (!compareReconnect) return;

            // ABBA, so that each policy sees both directions of the same file edit.
            // Only the disposable Light window participates. No Unity cache purge.
            for (int i = 0; i < 4; ++i)
            {
                bool global = i == 0 || i == 3;
                bool low = i % 2 == 0;
                string name = $"reconnect.{i}." + (global ? "global." : "selective.");
                Undo.IncrementCurrentGroup();
                var off = await step(name + "detach", () => Connect(alternate));
                var idlePixels = await step(name + "idle", () =>
                {
                    Import(child, low ? bias.Replace("0.375", "0.25") : bias);
                    if (global) previewService.LightResetPrograms();
                });
                var on = await step(name + "restore", () => Connect(Graph.GetNodes<WhimShaderCustomFunctionNode>().Single()));
                if (off != detached || idlePixels != detached || on != (low ? original : changed) || !HasHlslProbe(target))
                    throw new InvalidOperationException("Wrong pixels or wire in " + name);
                EndCycle();
            }

            // Control for the cost of reconnecting without changing the header.
            Undo.IncrementCurrentGroup();
            if (await step("reconnect.warm.detach", () => Connect(alternate)) != detached ||
                await step("reconnect.warm.restore", () => Connect(Graph.GetNodes<WhimShaderCustomFunctionNode>().Single())) != changed)
                throw new InvalidOperationException("Reusing the unchanged library returned stale pixels.");
            EndCycle();

            void EndCycle()
            {
                validationGuard.Check();
                Undo.FlushUndoRecordObjects();
                Undo.ClearUndo(Graph.owner);
                ClearLocalUndo();
            }
        }

        internal bool HasHlslProbe(AbstractMaterialNode target)
        {
            var node = Graph.GetNodes<WhimShaderCustomFunctionNode>().SingleOrDefault();
            if (node == null) return false;
            if (node.draft.mode != WhimFunctionSource.File || node.appliedInclude != node.draft.fileGuid ||
                string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(node.appliedInclude)) ||
                !Graph.edges.Any(edge => edge.outputSlot.node == node && edge.inputSlot.node == target))
                throw new InvalidOperationException("Lost the HLSL include or its connection.");
            return true;
        }
    }
}
