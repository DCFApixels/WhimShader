// Adapted from WhimTex ShaderGraphWindow.Replacement.cs and ShaderGraphWindow.Search.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Drawing.Colors;
using UnityEngine;
using UnityEngine.UIElements;
using Node = UnityEditor.Experimental.GraphView.Node;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        static bool CanReplace(AbstractMaterialNode node) => node != null && node.canDeleteNode &&
            node is not BlockNode && WhimShaderArrangement.Visible(node);

        void ReplacementMenu(ContextualMenuPopulateEvent evt)
        {
            var target = evt.target as VisualElement;
            RerouteMenu(evt, target);
            RenameConversionCommands(evt.menu);
            var view = target as Node ?? target?.GetFirstAncestorOfType<Node>();
            if (view is IShaderNodeView item) InterpolatorMenu(evt.menu, item.node);
            if (TryInputMenu(evt, target)) return;
            if (TryNoteMenu(evt, target)) return;
            UseLocalDelete(evt.menu);
            RerouteInputMenu(evt, target);
            var selection = editor.graphView.selection.OfType<IShaderNodeView>().Select(v => v.node).ToArray();
            if (view is IShaderNodeView clicked && !selection.Contains(clicked.node))
                selection = new[] { clicked.node };
            var calculations = selection.Where(WhimShaderExtraction.CanExtract).ToArray();
            if (Editable && calculations.Any(n => n is not WhimShaderRerouteNode) &&
                (calculations.Length > 1 || calculations[0] is not CustomFunctionNode))
            {
                var ids = calculations.Select(n => n.objectId).ToArray();
                evt.menu.InsertAction(0, "Convert to Custom Function", _ => ConvertToFunction(ids));
            }
            if (view is not IShaderNodeView shader || !CanReplace(shader.node)) return;
            var node = shader.node;
            var screen = position.position + rootVisualElement.WorldToLocal(evt.mousePosition);
            evt.menu.InsertAction(0, "Replace Node", _ => ShowReplacementSearch(node, screen));
            if (node is WhimShaderCustomFunctionNode function)
                evt.menu.InsertAction(1, "Expand to Nodes", _ => ExpandFunction(function, view));
            if (node is PropertyNode property) ParameterMenu(evt.menu, property);
        }

        void ConvertToFunction(string[] ids)
        {
            if (!Editable) return;
            GraphData candidate = null;
            try
            {
                AuthoringEnsureReady();
                candidate = WhimShaderExtraction.Prepare(Graph, ids);
                AuthoringApply(candidate, false, undoName: "Convert to Custom Function");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                ShowNotification(new GUIContent(error.Message));
            }
            finally
            {
                if (candidate != null) UnityEngine.Object.DestroyImmediate(candidate.owner);
            }
        }

        void ExpandFunction(WhimShaderCustomFunctionNode function, Node view)
        {
            if (!Editable) return;
            GraphData candidate = null;
            try
            {
                AuthoringEnsureReady();
                if (!ReferenceEquals(Graph.GetNodeFromId(function.objectId), function)) return;
                candidate = WhimShaderExpansion.Prepare(function, AuthoringGeometry());
                AuthoringApply(candidate, false, undoName: "Expand to Nodes");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                view.Q<WhimShaderFunctionEditor>()?.ShowError(error.Message);
                ShowNotification(new GUIContent(error.Message));
            }
            finally
            {
                if (candidate != null) UnityEngine.Object.DestroyImmediate(candidate.owner);
            }
        }

        WhimShaderSearchDropdown ShowReplacementSearch(AbstractMaterialNode node, Vector2 screen)
        {
            if (!Editable || !CanReplace(node) || !ReferenceEquals(Graph.GetNodeFromId(node.objectId), node)) return null;
            // Highlight only in this popup, never in the cached Create Node tree.
            var root = BuildCatalogMenu(nodePalette.Entries(), node, out var path);
            return ShowCreateNode(new NodeCreationContext { screenMousePosition = screen }, null, root, node, path);
        }

        static bool MatchesReplacement(AbstractMaterialNode node, AbstractMaterialNode candidate)
        {
            if (node.GetType() != candidate.GetType() || node.sgVersion != candidate.sgVersion) return false;
            return node switch
            {
                PropertyNode p => p.property == ((PropertyNode)candidate).property,
                KeywordNode k => k.keyword == ((KeywordNode)candidate).keyword,
                DropdownNode d => d.dropdown == ((DropdownNode)candidate).dropdown,
                SubGraphNode s => s.asset == ((SubGraphNode)candidate).asset,
                CustomInterpolatorNode c => c.customBlockNodeName == ((CustomInterpolatorNode)candidate).customBlockNodeName,
                WhimShaderCustomFunctionNode f => candidate is WhimShaderCustomFunctionNode other &&
                    (string.IsNullOrEmpty(other.appliedInclude) ? string.IsNullOrEmpty(f.appliedInclude) :
                        f.appliedInclude == other.appliedInclude && f.functionBody == other.functionBody),
                _ => node.name == candidate.name
            };
        }

        // SG slot ids are private to a node type. Match unique raw names in the
        // same direction. In particular, a position in the slot list is not an id.
        static Dictionary<int, int> MatchingPorts(AbstractMaterialNode old, AbstractMaterialNode next, bool input)
        {
            // The property caption is the parameter name. Its output is always Out.
            string Name(MaterialSlot s) => s.owner is PropertyNode ? s.shaderOutputName : s.RawDisplayName();
            var from = old.GetSlots<MaterialSlot>().Where(s => !s.hidden && s.isInputSlot == input).ToArray();
            var to = next.GetSlots<MaterialSlot>().Where(s => !s.hidden && s.isInputSlot == input).ToArray();
            var result = new Dictionary<int, int>();
            foreach (var slot in from)
            {
                string name = Name(slot);
                if (from.Count(s => Name(s) == name) != 1) continue;
                var matches = to.Where(s => Name(s) == name).ToArray();
                if (matches.Length == 1) result.Add(slot.id, matches[0].id);
            }
            return result;
        }

        static void TransferValue(MaterialSlot from, MaterialSlot to)
        {
            // Multiply stores vector inputs in row zero of a DynamicValue, while
            // Add and most arithmetic nodes use DynamicVector. SG's CopyValuesFrom
            // does not bridge those storage representations.
            if (from is DynamicValueMaterialSlot source && to is not DynamicValueMaterialSlot &&
                from.concreteValueType is ConcreteSlotValueType.Vector1 or ConcreteSlotValueType.Vector2 or
                    ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4)
                to.CopyValuesFrom(new DynamicVectorMaterialSlot { value = source.value.GetRow(0) });
            else if (to is DynamicValueMaterialSlot target && from is not DynamicValueMaterialSlot)
            {
                if (from is IMaterialSlotHasValue<Matrix4x4> matrix) target.value = matrix.value;
                else
                {
                    var vector = new DynamicVectorMaterialSlot();
                    vector.CopyValuesFrom(from);
                    var value = target.value;
                    value.SetRow(0, vector.value);
                    target.value = value;
                }
            }
            else to.CopyValuesFrom(from);
        }

        bool ReplaceNode(AbstractMaterialNode previous, CatalogChoice choice)
        {
            nodePalette?.RefreshIfNeeded();
            if (!Editable || !CanReplace(previous) || !ReferenceEquals(Graph.GetNodeFromId(previous.objectId), previous) ||
                choice?.entry.node == null || choice.entry.node is BlockNode || !nodePalette.choices.Contains(choice)) return false;
            if (MatchesReplacement(previous, choice.entry.node)) return true;
            var next = CopyCatalogNode(catalogProvider, choice.entry.node);
            WhimShaderStages.Prepare(next);
            next.drawState = previous.drawState;
            next.group = previous.group;
            next.previewExpanded = previous.previewExpanded;
            var customColor = new UserColors().GetTitle();
            Color tint = default;
            if (previous.TryGetColor(customColor, ref tint)) next.SetColor(customColor, tint);
            if (next.canSetPrecision && previous.canSetPrecision) next.precision = previous.precision;

            var edges = Graph.GetEdges(previous).ToArray();
            var inputs = MatchingPorts(previous, next, true);
            var outputs = MatchingPorts(previous, next, false);
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            graphObject.RegisterCompleteObjectUndo("Replace Node");
            try
            {
                // Keep the original in place while SG resolves dynamic widths
                // from the new incoming wires. Unrelated nodes keep their identity.
                Graph.AddNode(next, false);
                if (!ReferenceEquals(Graph.GetNodeFromId(next.objectId), next))
                    throw new InvalidOperationException("The replacement is unavailable in this graph.");
                foreach (var edge in edges)
                {
                    if (edge.inputSlot.node != previous || !inputs.TryGetValue(edge.inputSlot.slotId, out int id)) continue;
                    TryConnect(edge.outputSlot.slot, next.FindInputSlot<MaterialSlot>(id));
                }
                foreach (var pair in inputs)
                {
                    var before = previous.FindInputSlot<MaterialSlot>(pair.Key);
                    var after = next.FindInputSlot<MaterialSlot>(pair.Value);
                    if (before == null || after == null) continue;
                    if (before.concreteValueType == after.concreteValueType) TransferValue(before, after);
                    else Graph.RemoveEdges(Graph.GetEdges(after.slotReference).ToArray());
                }
                Graph.ValidateGraph();
                foreach (var pair in outputs.ToArray())
                {
                    var before = previous.FindOutputSlot<MaterialSlot>(pair.Key);
                    var after = next.FindOutputSlot<MaterialSlot>(pair.Value);
                    if (before == null || after == null || before.concreteValueType != after.concreteValueType)
                        outputs.Remove(pair.Key);
                }
                foreach (var edge in edges)
                {
                    if (edge.outputSlot.node != previous || !outputs.TryGetValue(edge.outputSlot.slotId, out int id)) continue;
                    TryConnect(next.FindOutputSlot<MaterialSlot>(id), edge.inputSlot.slot);
                }
                TransferPresentation(previous, next, outputs);
                Graph.RemoveElements(new[] { previous }, Graph.GetEdges(previous).ToArray(),
                    Array.Empty<GroupData>(), Array.Empty<StickyNoteData>());
                graphObject.isDirty = true;
                nextUpdate = 0;
                Undo.CollapseUndoOperations(group);
                return true;
            }
            catch (Exception ex)
            {
                Undo.RevertAllDownToGroup(group);
                nextUpdate = 0;
                Debug.LogException(ex);
                return false;
            }
        }

        void TryConnect(MaterialSlot output, MaterialSlot input)
        {
            if (output != null && input != null && output.IsCompatibleWith(input) && WhimShaderStages.Compatible(output, input))
                Graph.Connect(output.slotReference, input.slotReference);
        }

        void TransferPresentation(AbstractMaterialNode previous, AbstractMaterialNode next, Dictionary<int, int> outputs)
        {
            var metadata = Graph.GetNodes<WhimShaderNodePresentationMetadata>().FirstOrDefault();
            if (metadata == null) return;
            foreach (var alias in metadata.authoringNames)
                if (alias.nodeId == previous.objectId) alias.nodeId = next.objectId;
            var entry = metadata.previews?.FirstOrDefault(p => p?.nodeId == previous.objectId);
            if (entry == null) return;
            entry.nodeId = next.objectId;
            next.m_PreviewMode = entry.settings.NativeMode;
            entry.settings.outputSlotId = outputs.TryGetValue(entry.settings.outputSlotId, out int id)
                ? id : WhimShaderNodePresentation.PreviewSlots(next).FirstOrDefault()?.id ?? 0;
        }
    }
}
