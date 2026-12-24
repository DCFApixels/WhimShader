// Adapted from WhimTex ShaderGraphWindow.Nodes.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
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
            static ShaderPort InputAt(VisualElement hit)
            {
                var field = hit as PortInputView ?? hit?.GetFirstAncestorOfType<PortInputView>();
                return hit as ShaderPort ?? hit?.GetFirstAncestorOfType<ShaderPort>() ?? field?.parent?.Q<ShaderPort>();
            }
            var port = InputAt(target) ?? InputAt(rootVisualElement.panel?.Pick(evt.mousePosition));
            var slot = port?.slot;
            if (slot == null || !slot.isInputSlot || slot.hideConnector || slot.owner is WhimShaderRerouteNode) return false;
            if (slot is WhimGeometrySlot geometry) return GeometryPortMenu(evt.menu, port, geometry);
            bool passMenu = PassSwitchMenu(evt.menu, port);
            if (slot.isConnected || slot is WhimPassInputSlot) return passMenu;
            var original = DefaultInput(slot);
            if (original != null)
                evt.menu.InsertAction(0, "Reset", _ => ResetInput(port),
                    _ => SameInput(slot, original) ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            if (!CurrentInput(port) || ParameterForInput(slot) == null) return original != null || passMenu;
            evt.menu.InsertAction(0, "Create Parameter", _ => CreateInputParameter(port));
            return true;
        }

        bool CurrentInput(ShaderPort port) => Editable && port != null && port.enabledInHierarchy &&
            port.slot is { isInputSlot: true, isConnected: false, hideConnector: false } slot &&
            slot.owner != null && ReferenceEquals(Graph.GetNodeFromId(slot.owner.objectId), slot.owner) &&
            ReferenceEquals(slot.owner.FindInputSlot<MaterialSlot>(slot.id), slot) && port.node is IShaderNodeView view &&
            view.FindPort(slot.slotReference, out var current) && ReferenceEquals(current, port);

        // The same snapshot feeds the native concrete node and the blackboard.
        // Built-in geometry bindings have no equivalent constant value.
        static AbstractShaderProperty InputProperty(MaterialSlot input)
        {
            switch (input)
            {
                case WhimGeometrySlot or UVMaterialSlot or SpaceMaterialSlot or ScreenPositionMaterialSlot or VertexColorMaterialSlot
                    or DefaultVector2MaterialSlot or DefaultVector4MaterialSlot:
                    return null;
                case ColorRGBMaterialSlot rgb:
                    return new ColorShaderProperty { value = new Color(rgb.value.x, rgb.value.y, rgb.value.z), colorMode = rgb.colorMode };
                case ColorRGBAMaterialSlot rgba: return new ColorShaderProperty { value = rgba.value };
                case BooleanMaterialSlot b: return new BooleanShaderProperty { value = b.value };
                case Vector1MaterialSlot f: return new Vector1ShaderProperty { value = f.value };
                case Vector2MaterialSlot v: return new Vector2ShaderProperty { value = v.value };
                case Vector3MaterialSlot v: return new Vector3ShaderProperty { value = v.value };
                case Vector4MaterialSlot v: return new Vector4ShaderProperty { value = v.value };
                case Texture2DInputMaterialSlot tex:
                    return new Texture2DShaderProperty { value = { texture = tex.texture }, defaultType = tex.defaultType };
                case Texture2DArrayInputMaterialSlot array: return new Texture2DArrayShaderProperty { value = { textureArray = array.textureArray } };
                case Texture3DInputMaterialSlot volume: return new Texture3DShaderProperty { value = { texture = volume.texture } };
                case CubemapInputMaterialSlot cube: return new CubemapShaderProperty { value = { cubemap = cube.cubemap } };
                case GradientInputMaterialSlot g when g.value != null:
                    var gradient = new Gradient { mode = g.value.mode, colorSpace = g.value.colorSpace };
                    gradient.SetKeys(g.value.colorKeys, g.value.alphaKeys);
                    return new GradientShaderProperty { value = gradient };
                case IMaterialSlotHasValue<Matrix4x4> matrix:
                    switch (input.concreteValueType)
                    {
                        case ConcreteSlotValueType.Matrix2: return new Matrix2ShaderProperty { value = matrix.value };
                        case ConcreteSlotValueType.Matrix3: return new Matrix3ShaderProperty { value = matrix.value };
                        case ConcreteSlotValueType.Matrix4: return new Matrix4ShaderProperty { value = matrix.value };
                    }
                    return Vector(input.concreteValueType, matrix.value.GetRow(0));
                case DynamicVectorMaterialSlot dynamicVector: return Vector(input.concreteValueType, dynamicVector.value);
                default: return null;
            }

            static AbstractShaderProperty Vector(ConcreteSlotValueType type, Vector4 v) => type switch
            {
                ConcreteSlotValueType.Vector1 => new Vector1ShaderProperty { value = v.x },
                ConcreteSlotValueType.Vector2 => new Vector2ShaderProperty { value = v },
                ConcreteSlotValueType.Vector3 => new Vector3ShaderProperty { value = v },
                ConcreteSlotValueType.Vector4 => new Vector4ShaderProperty { value = v },
                _ => null
            };
        }

        AbstractShaderProperty ParameterForInput(MaterialSlot slot)
        {
            var property = InputProperty(slot);
            if (!parameterPanel.CanCreateParameter(property)) return null;
            // Only a Sub Graph's literal float can satisfy a compile-time input.
            if (slot is IMaterialSlotSupportsLiteralMode { LiteralMode: true })
            {
                if (!Graph.isSubGraph || property is not Vector1ShaderProperty scalar) return null;
                scalar.LiteralFloatMode = true;
            }
            return property;
        }

        bool CreateInputParameter(ShaderPort port)
        {
            if (!CurrentInput(port)) return false;
            var input = port.slot;
            var property = ParameterForInput(input);
            if (property == null) return false;
            var label = input.RawDisplayName();
            property.displayName = string.IsNullOrWhiteSpace(label) ? input.owner.name : label;
            var anchor = editor.graphView.contentViewContainer.WorldToLocal(port.Q("connector").worldBound.center);
            parameterPanel.AddProperty(new AddShaderInputAction { shaderInputReference = property }, added =>
            {
                var node = new PropertyNode { property = added, group = input.owner.group };
                var draw = node.drawState;
                draw.position = new Rect(anchor - new Vector2(240, 12), Vector2.zero);
                node.drawState = draw;
                Graph.AddNode(node);
                Graph.Connect(node.GetSlotReference(PropertyNode.OutputSlotId), input.slotReference);
            });
            return input.isConnected;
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
