using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using Choice = DCFApixels.WhimShader.WhimShaderPassSwitchNode.Choice;

namespace DCFApixels.WhimShader
{
    [Serializable]
    internal sealed class WhimGeometryBlock : BlockNode
    {
        public override void ValidateNode()
        {
            base.ValidateNode();
            if (owner != null && FindInputSlot<WhimGeometrySlot>(0) is { } slot)
                WhimGeometryProgram.Validate(slot);
        }
    }

    // The editor owns one optional source block. Only a private generator graph needs
    // the numeric Position dependency used by URP's vertex traversal.
    internal static class WhimGeometryStack
    {
        internal static BlockNode Block(GraphData graph) => graph.vertexContext.blocks
            .Select(r => r.value).FirstOrDefault(b => b.descriptor == WhimSurfaceBlocks.Geometry);

        internal static bool NeedsGenerationCopy(AbstractMaterialNode node) =>
            node is WhimVertexToFragmentNode or WhimGeometryStageNode ||
            node is BlockNode b && b.descriptor == WhimSurfaceBlocks.Geometry;

        // MultiJson includes slot IDs in the revision. Two reads of the same old
        // file must agree even before the upgrade has been saved to disk.
        static void SetIds(AbstractMaterialNode node, string seed, string role)
        {
            node.OverrideObjectId(seed, role);
            // JsonData caches the ID when the slot is added. Rebind the
            // constructor's slots before attaching this node to the graph.
            foreach (var slot in node.GetSlots<MaterialSlot>().ToArray())
            {
                node.RemoveSlot(slot.id);
                slot.OverrideObjectId(node.objectId, "slot-" + slot.id);
                node.AddSlot(slot);
            }
        }

        internal static void AddBlock(GraphData graph, BlockNode block, ContextData context, string migrationId = null)
        {
            bool source = block.descriptor == WhimSurfaceBlocks.Geometry;
            if (source) block.AddSlot(new WhimGeometrySlot(0, "Source", SlotType.Input), false, false);
            if (migrationId != null) SetIds(block, migrationId, "geometry-block");
            graph.AddBlock(block, context, source ? 0 : -1);
        }

        internal static WhimGeometrySlot Ensure(GraphData graph) =>
            WhimSurfaceSubTarget.EnsureBlock(graph, WhimSurfaceBlocks.Geometry).FindInputSlot<WhimGeometrySlot>(0);

        static void Connect(GraphData graph, MaterialSlot output, MaterialSlot input)
        {
            if (graph.Connect(output.slotReference, input.slotReference) == null)
                throw new InvalidOperationException("Could not preserve " + input.owner.name + "." + input.displayName);
        }

        static T Place<T>(GraphData graph, T node, Vector2 point, string seed) where T : AbstractMaterialNode
        {
            SetIds(node, seed, node.GetType().Name);
            var draw = node.drawState;
            draw.position = new Rect(point, Vector2.zero);
            node.drawState = draw;
            graph.AddNode(node);
            return node;
        }

        static MaterialSlot ObjectPosition(GraphData graph, Vector2 point, string seed)
        {
            var position = new PositionNode();
            var popup = position.spacePopup;
            popup.selectedEntry = (int)CoordinateSpace.Object;
            position.spacePopup = popup;
            return Place(graph, position, point, seed).GetOutputSlots<MaterialSlot>().First();
        }

        // Resolve the default independently of today's passes. A newly added pass
        // must inherit the original fallback even if every existing pass overrides it.
        static void Route<T>(GraphData graph, MaterialSlot destination, Func<Choice, T> resolve,
            Action<T, MaterialSlot> bind, Vector2 point) where T : class
        {
            var fallback = resolve(default);
            var groups = WhimShaderPassSwitchNode.Choices(graph).Select(pass => (pass, value: resolve(pass)))
                .Where(p => p.value != fallback).GroupBy(p => p.value).ToArray();
            if (groups.Length == 0) { bind(fallback, destination); return; }
            var route = Place(graph, destination is WhimGeometrySlot ?
                WhimShaderPassSwitchNode.ForGeometry() : new WhimShaderPassSwitchNode(), point, destination.objectId);
            bind(fallback, route.FindInputSlot<MaterialSlot>(WhimShaderPassSwitchNode.Default));
            foreach (var group in groups)
            {
                var row = route.AddPass(group.First().pass);
                foreach (var entry in group.Skip(1)) route.Toggle(row, entry.pass);
                bind(group.Key, route.FindInputSlot<MaterialSlot>(row.id));
            }
            Connect(graph, route.FindOutputSlot<MaterialSlot>(0), destination);
        }

        internal static void Migrate(GraphData graph)
        {
            if (graph.isSubGraph) return;
            var old = graph.GetNodes<WhimGeometryStageNode>().ToArray();
            if (old.Length == 0) return;
            var anchor = old[0].drawState.position.position;
            if (Block(graph) == null && (WhimGeometryProgram.Active(graph, default) != null ||
                WhimShaderPassSwitchNode.Choices(graph).Any(p => WhimGeometryProgram.Active(graph, p) != null)))
            {
                var source = WhimSurfaceSubTarget.EnsureBlock(graph, WhimSurfaceBlocks.Geometry, old[0].objectId)
                    .FindInputSlot<WhimGeometrySlot>(0);
                Route(graph, source, p => WhimGeometryProgram.Active(graph, p), Bind, anchor);
            }

            void Bind(WhimGeometryStageNode legacy, MaterialSlot destination)
            {
                var input = (WhimGeometrySlot)destination;
                if (legacy == null)
                {
                    if (input.id != WhimShaderPassSwitchNode.Default)
                        Connect(graph, Place(graph, new WhimSourceMeshNode(), anchor + new Vector2(-235, -105), input.objectId)
                            .FindOutputSlot<MaterialSlot>(0), input);
                    return;
                }
                input.primitive = legacy.Primitive;
                input.stream = legacy.Stream;
                input.copies = legacy.Copies;
                Connect(graph, graph.GetEdges(legacy.GetSlotReference(1)).Single().outputSlot.slot, input);
            }

            // Legacy Position was an identity operation. Preserve every consumer,
            // including branches that did not contribute to the active pass.
            foreach (var stage in old)
            {
                var upstream = graph.GetEdges(stage.GetSlotReference(2)).FirstOrDefault()?.outputSlot.slot;
                foreach (var edge in graph.GetEdges(stage.GetSlotReference(0)).ToArray())
                {
                    var destination = edge.inputSlot.slot;
                    if (upstream == null && destination.owner is BlockNode b &&
                        b.descriptor == BlockFields.VertexDescription.Position) continue;
                    upstream ??= ObjectPosition(graph, stage.drawState.position.position + Vector2.up * 152, stage.objectId);
                    Connect(graph, upstream, destination);
                }
                graph.RemoveNode(stage);
            }
        }

        internal static WhimGeometrySlot Select(WhimGeometrySlot input, Choice pass)
        {
            while (input?.owner.GetInputNodeFromSlot(input.id) is WhimShaderPassSwitchNode route)
                input = route.FindInputSlot<WhimGeometrySlot>(route.Selected(pass));
            return input?.owner.GetInputNodeFromSlot(input.id) is WhimCommandNode ? input : null;
        }

        // Run only on the importer graph or a private copy. The original graph,
        // switch masks, dangling branches and material properties stay untouched.
        internal static void Lower(GraphData graph)
        {
            var block = Block(graph);
            if (block == null) return;
            var source = block.FindInputSlot<WhimGeometrySlot>(0);
            if (source == null) throw new InvalidOperationException("Missing Geometry source port.");
            if (Select(source, default) != null || WhimShaderPassSwitchNode.Choices(graph).Any(p => Select(source, p) != null))
            {
                var position = WhimSurfaceSubTarget.EnsureBlock(graph, BlockFields.VertexDescription.Position)
                    .FindInputSlot<MaterialSlot>(0);
                var original = graph.GetEdges(position.slotReference).FirstOrDefault()?.outputSlot.slot;
                Route(graph, position, p => Select(source, p), Bind, Vector2.zero);
                void Bind(WhimGeometrySlot input, MaterialSlot destination)
                {
                    if (input == null)
                    {
                        Connect(graph, original ??= ObjectPosition(graph, Vector2.zero, position.objectId), destination);
                        return;
                    }
                    var stage = new WhimGeometryStageNode { Primitive = input.primitive, Stream = input.stream, Copies = input.copies };
                    SetIds(stage, input.objectId, "geometry-adapter");
                    graph.AddNode(stage);
                    Connect(graph, graph.GetEdges(input.slotReference).Single().outputSlot.slot, stage.FindInputSlot<MaterialSlot>(1));
                    if (original != null) Connect(graph, original, stage.FindInputSlot<MaterialSlot>(2));
                    if (!stage.ValidProgram()) return;
                    Connect(graph, stage.FindOutputSlot<MaterialSlot>(0), destination);
                }
            }
            graph.RemoveNode(block);
        }
    }
}
