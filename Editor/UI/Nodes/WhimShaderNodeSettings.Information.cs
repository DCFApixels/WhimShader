using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.ProviderSystem;
using UnityEngine.UIElements;
using Mode = DCFApixels.WhimShader.WhimShaderPreviewMode;
using Stages = DCFApixels.WhimShader.WhimShaderWindow.Stages;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderNodeSettings
    {
        readonly List<Action> informationSections = new();
        List<(string name, Dictionary<AbstractMaterialNode, Stages> nodes)> passUsage;

        // Compute once on demand, shared by every selected node. Never generate a shader
        // or temporarily disconnect inputs in the editor graph to inspect a pass.
        void ResolveUsage(AbstractMaterialNode node, Label stage, Label passes)
        {
            var graph = window.Graph;
            if (passUsage == null)
            {
                passUsage = new();
                if (graph.isSubGraph)
                    passUsage.Add(("By caller", WhimShaderWindow.StageUsage(graph)));
                else if (WhimCustomPass.Target(graph) is { } target)
                    foreach (var pass in WhimShaderPassSwitchNode.Choices(graph))
                        if (target.IncludesPass(pass))
                            passUsage.Add((pass.Label, WhimShaderWindow.StageUsage(graph, pass)));
            }

            var stages = Stages.Unused;
            var names = new List<string>();
            var details = new List<string>();
            foreach (var (name, nodes) in passUsage)
            {
                if (!nodes.TryGetValue(node, out var used)) continue;
                stages |= used;
                names.Add(name);
                details.Add(name + " · " + StageText(used));
            }
            stage.text = StageText(stages);
            passes.text = names.Count == 0 ? "None" : string.Join(", ", names);
            stage.tooltip = passes.tooltip = names.Count == 0
                ? "No path to an active output." : string.Join("\n", details);
        }

        static string StageText(Stages stages) => stages switch
        {
            Stages.Caller => "By caller",
            Stages.SourceMesh => "Source Mesh (bypass)",
            _ => (stages & ~Stages.SourceMesh).ToString()
        };

        void AddInformation(VisualElement sheet, AbstractMaterialNode node, WhimShaderPreviewControls controls)
        {
            var group = Section(node, "node-information", "Information");
            Label stage = null, passes = null, precision = null, preview = null, outputs = null;
            Label choice = null;
            if (WhimShaderBranchChoice.Read(node).hint != null)
            {
                group.RegisterCallback<AttachToPanelEvent>(_ => node.RegisterCallback(RefreshChoice));
                group.RegisterCallback<DetachFromPanelEvent>(_ => node.UnregisterCallback(RefreshChoice));
            }
            group.RegisterValueChangedCallback(e =>
            {
                if (e.target != group) return;
                Refresh();
            });
            if (controls != null)
            {
                group.RegisterCallback<AttachToPanelEvent>(_ => controls.StateChanged += RefreshPreview);
                group.RegisterCallback<DetachFromPanelEvent>(_ => controls.StateChanged -= RefreshPreview);
            }
            sheet.Add(group);
            informationSections.Add(Refresh);
            Refresh();

            Label Row(string title, string id)
            {
                var label = new Label { name = "node-info-" + id, enableRichText = false };
                var row = new PropertyRow(new Label(title));
                row.Add(label);
                group.Add(row);
                return label;
            }

            void RefreshChoice(AbstractMaterialNode _, ModificationScope scope)
            {
                if (!group.value || choice == null) return;
                var selected = WhimShaderBranchChoice.Read(node, window.PreviewService?.AutoPass);
                choice.text = selected.Description(node);
                choice.tooltip = selected.hint;
            }

            void Refresh()
            {
                if (!group.value || window.Graph?.GetNodeFromId(node.objectId) != node) return;
                stage ??= Row("Shader Stage", "stage");
                passes ??= Row("Used in Passes", "passes");
                if (WhimShaderBranchChoice.Read(node).hint != null)
                {
                    choice ??= Row("Branch", "branch");
                    RefreshChoice(node, ModificationScope.Node);
                }
                precision ??= Row("Resolved Precision", "precision");
                preview ??= Row("Resolved Preview", "preview");
                outputs ??= Row("Output Type", "outputs");
                ResolveUsage(node, stage, passes);
                var resolved = node.owner.isSubGraph && node.graphPrecision == GraphPrecision.Graph &&
                    node.owner.graphDefaultPrecision == GraphPrecision.Graph ? "By caller" : node.concretePrecision.ToString();
                precision.text = precision.tooltip = node.precision is Precision.Inherit or Precision.Graph
                    ? $"{node.precision} → {resolved}" : resolved;
                RefreshPreview();
                var slots = node.GetOutputSlots<MaterialSlot>().Where(s => !s.hidden).ToList();
                outputs.text = outputs.tooltip = slots.Count switch
                {
                    0 => "None",
                    1 => OutputType(slots[0]),
                    _ => string.Join("\n", slots.Select(s => s.RawDisplayName() + " · " + OutputType(s)))
                };
            }

            void RefreshPreview()
            {
                if (!group.value || preview == null) return;
                if (controls == null || !WhimShaderNodePresentation.SupportsPreview(node))
                {
                    preview.text = preview.tooltip = "None";
                    return;
                }
                var mode = controls.EffectiveMode switch
                {
                    Mode.ThreeD => "3D",
                    Mode.Height => "Height",
                    _ => "Image (2D)"
                };
                preview.text = preview.tooltip = controls.State.mode == Mode.Inherit ? "Inherit → " + mode : mode;
            }
        }

        static string OutputType(MaterialSlot slot)
        {
            if (slot is WhimGeometrySlot) return "Geometry";
            if (slot is ExternalMaterialSlot external) return external.TypeName;
            var type = slot.concreteValueType == ConcreteSlotValueType.Vector1 ? "Float" : slot.concreteValueType.ToString();
            return slot.valueType switch
            {
                SlotValueType.DynamicVector => "Dynamic Vector → " + type,
                SlotValueType.DynamicMatrix => "Dynamic Matrix → " + type,
                SlotValueType.Dynamic => "Dynamic → " + type,
                _ => type
            };
        }
    }
}
