// Adapted from WhimTex ShaderGraphWindow.Nodes.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        void ParameterMenu(DropdownMenu menu, PropertyNode current)
        {
            if (current.property == null) return;
            foreach (var property in Graph.properties)
            {
                if (property.GetType() != current.property.GetType()) continue;
                menu.AppendAction("Parameter/" + property.displayName.Replace("/", "∕"),
                    _ => SwitchParameter(current, property.objectId),
                    _ => property == current.property ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
        }

        // Use the same transaction and SG observer registration as a normal
        // replacement. Distinguish Curve/Gradient LUTs from ordinary Texture2D.
        internal bool SwitchParameter(PropertyNode node, string propertyId)
        {
            if (!Editable || node?.property == null) return false;
            var choice = nodePalette.Entries().Select(e => e.userData).OfType<CatalogChoice>().FirstOrDefault(c =>
                c.entry.node is PropertyNode p && p.property?.objectId == propertyId && p.property.GetType() == node.property.GetType());
            return choice != null && ReplaceNode(node, choice);
        }

        bool TryInputMenu(ContextualMenuPopulateEvent evt, VisualElement target)
        {
            // GraphView can promote the event target to the containing node.
            var hit = rootVisualElement.panel?.Pick(evt.mousePosition) ?? target;
            var field = hit as PortInputView ?? hit?.GetFirstAncestorOfType<PortInputView>();
            var port = hit as ShaderPort ?? hit?.GetFirstAncestorOfType<ShaderPort>() ?? field?.parent?.Q<ShaderPort>();
            var slot = port?.slot;
            if (slot == null || !slot.isInputSlot || slot.isConnected || slot.hideConnector) return false;
            var original = DefaultInput(slot);
            if (original == null) return false;
            evt.menu.InsertAction(0, "Reset", _ => ResetInput(port),
                _ => SameInput(slot, original) ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            return true;
        }

        MaterialSlot DefaultInput(MaterialSlot slot)
        {
            if (!Editable || slot?.owner == null || !slot.isInputSlot || slot.isConnected ||
                !ReferenceEquals(Graph.GetNodeFromId(slot.owner.objectId), slot.owner)) return null;
            // Dynamic slots in SG 17.7 can report zero or identity as defaultValue
            // even when their constructor provides a different initial value.
            if (slot.owner is WhimShaderCustomFunctionNode)
                return MaterialSlot.CreateMaterialSlot(slot.valueType, slot.id, slot.RawDisplayName(), slot.shaderOutputName,
                    SlotType.Input, Vector4.zero);
            var node = catalogProvider.CopyNodeForGraph(slot.owner);
            var source = node.FindInputSlot<MaterialSlot>(slot.id);
            return source?.GetType() == slot.GetType() && source.RawDisplayName() == slot.RawDisplayName() ? source : null;
        }

        static bool SameInput(MaterialSlot slot, MaterialSlot initial) => (slot, initial) switch
        {
            (UVMaterialSlot a, UVMaterialSlot b) => a.channel == b.channel,
            (SpaceMaterialSlot a, SpaceMaterialSlot b) => a.space == b.space,
            (ScreenPositionMaterialSlot a, ScreenPositionMaterialSlot b) => a.screenSpaceType == b.screenSpaceType,
            (IMaterialSlotHasValue<float> a, IMaterialSlotHasValue<float> b) => a.value.Equals(b.value),
            (IMaterialSlotHasValue<Vector2> a, IMaterialSlotHasValue<Vector2> b) => a.value.Equals(b.value),
            (IMaterialSlotHasValue<Vector3> a, IMaterialSlotHasValue<Vector3> b) => a.value.Equals(b.value),
            (IMaterialSlotHasValue<Vector4> a, IMaterialSlotHasValue<Vector4> b) => a.value.Equals(b.value),
            (IMaterialSlotHasValue<Matrix4x4> a, IMaterialSlotHasValue<Matrix4x4> b) => a.value.Equals(b.value),
            (Texture2DInputMaterialSlot a, Texture2DInputMaterialSlot b) => a.texture == b.texture,
            (BooleanMaterialSlot a, BooleanMaterialSlot b) => a.value == b.value,
            _ => slot.isDefaultValue
        };

        internal bool ResetInput(ShaderPort port)
        {
            var slot = port?.slot;
            var initial = DefaultInput(slot);
            if (initial == null || SameInput(slot, initial) || port.connected ||
                !ReferenceEquals(slot.owner.FindInputSlot<MaterialSlot>(slot.id), slot)) return false;
            graphObject.RegisterCompleteObjectUndo("Reset Shader Input");
            bool literal = slot is IMaterialSlotSupportsLiteralMode mode && mode.LiteralMode;
            // CopyValuesFrom on texture slots also copies the HLSL signature flag.
            // A reset must never change the signature of a Custom Function.
            bool bare = slot.bareResource;
            slot.CopyValuesFrom(initial);
            slot.bareResource = bare;
            if (slot is IMaterialSlotSupportsLiteralMode numeric) numeric.LiteralMode = literal;
            port.parent?.Q<PortInputView>()?.UpdateSlot(slot);
            slot.owner.Dirty(slot is UVMaterialSlot or ScreenPositionMaterialSlot or SpaceMaterialSlot
                ? ModificationScope.Graph : ModificationScope.Node);
            nextUpdate = 0;
            return true;
        }
    }
}
