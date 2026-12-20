using System;
using System.Linq;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;
using EdgeView = UnityEditor.Experimental.GraphView.Edge;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        readonly System.Collections.Generic.List<WhimShaderSwitcherView> wireTargets = new();
        WhimShaderSwitcherView.Press switcherPress;
        ShaderPort switcherDrag;
        Vector2? switcherRelease;

        void BindSwitcher()
        {
            var canvas = editor.graphView;
            // Register insertion ports before EdgeConnector collects compatible inputs.
            // Leave selection and node movement to GraphView.
            canvas.RegisterCallback<MouseDownEvent>(evt =>
            {
                EndSwitcherDrag();
                if (evt.button != 0 || evt.target is not VisualElement target) return;
                if (target is WhimShaderSwitcherView.Choice choice)
                {
                    if (!evt.actionKey && !evt.shiftKey && !evt.altKey)
                        switcherPress.Begin(choice, evt.mousePosition);
                    return;
                }
                var port = target as ShaderPort ?? target.GetFirstAncestorOfType<ShaderPort>();
                if (port?.direction == Direction.Output) BeginSwitcherDrag(port);
            }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<MouseMoveEvent>(evt => switcherPress.Move(evt.mousePosition), TrickleDown.TrickleDown);
            canvas.RegisterCallback<MouseUpEvent>(evt =>
            {
                if (evt.button != 0) return;
                var choice = switcherPress.Release(evt.mousePosition);
                if (choice?.panel != null && choice.worldBound.Contains(evt.mousePosition)) choice.Select();
            }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape) EndSwitcherDrag();
            }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<PointerCancelEvent>(_ => EndSwitcherDrag(), TrickleDown.TrickleDown);
        }

        void BeginSwitcherDrag(ShaderPort source)
        {
            var targets = previewService?.SwitcherViews;
            if (targets == null || targets.Count == 0) return;
            var listener = new CatalogEdgeListener(this);
            foreach (var target in targets)
                if (target.view.panel != null && target.view.visible && target.BeginWire(source.slot, listener))
                    wireTargets.Add(target);
            if (wireTargets.Count == 0) return;
            switcherDrag = source;
            // EdgeConnector captures the source port. During capture a move or release
            // can go directly to the port without travelling through the canvas.
            source.RegisterCallback<MouseMoveEvent>(MoveSwitcherWire, TrickleDown.TrickleDown);
            source.RegisterCallback<MouseUpEvent>(ReleaseSwitcherWire, TrickleDown.TrickleDown);
            source.RegisterCallback<MouseCaptureOutEvent>(LostSwitcherCapture);
        }

        void MoveSwitcherWire(MouseMoveEvent evt)
        {
            if (switcherDrag?.edgeConnector?.edgeDragHelper?.edgeCandidate != null)
                PlaceSwitcherPort(evt.mousePosition);
        }

        void ReleaseSwitcherWire(MouseUpEvent evt)
        {
            if (evt.button != 0) return;
            switcherRelease = evt.mousePosition;
            ScheduleSwitcherCleanup();
        }

        void LostSwitcherCapture(MouseCaptureOutEvent evt) => ScheduleSwitcherCleanup();

        void ScheduleSwitcherCleanup()
        {
            // OnDrop runs during this event. A deferred cleanup also handles a short
            // click or cancellation, for which GraphView never calls the listener.
            var source = switcherDrag;
            if (source == null) return;
            editor.graphView.schedule.Execute(() =>
            {
                if (source == switcherDrag && !source.HasMouseCapture()) EndSwitcherDrag();
            });
        }

        void EndSwitcherDrag()
        {
            switcherPress = default;
            if (switcherDrag != null)
            {
                switcherDrag.UnregisterCallback<MouseMoveEvent>(MoveSwitcherWire, TrickleDown.TrickleDown);
                switcherDrag.UnregisterCallback<MouseUpEvent>(ReleaseSwitcherWire, TrickleDown.TrickleDown);
                switcherDrag.UnregisterCallback<MouseCaptureOutEvent>(LostSwitcherCapture);
            }
            foreach (var target in wireTargets) target.HideGap();
            wireTargets.Clear();
            switcherDrag = null;
            switcherRelease = null;
        }

        WhimShaderSwitcherView PlaceSwitcherPort(Vector2 point)
        {
            foreach (var target in wireTargets)
            {
                if (target.view.panel == null) continue;
                int index = target.InsertionAt(target.view.inputContainer.WorldToLocal(point));
                if (index < 0) continue;
                var hit = target.view.panel.Pick(point);
                if (hit is ShaderGraphFloatingPanel || hit?.GetFirstAncestorOfType<ShaderGraphFloatingPanel>() != null)
                    break;
                var top = hit as Node ?? hit?.GetFirstAncestorOfType<Node>();
                if (top != null && top != target.view) continue;
                target.ShowGap(index);
                return target;
            }
            return null;
        }

        bool DropSwitcher(ShaderPort source, Vector2 position, Port input = null)
        {
            if (source?.slot?.isOutputSlot != true || source.slot.owner?.owner != Graph) return false;
            // Native snap can cover the whole row. An explicit hit on + always
            // wins, even if the drag helper suggests the occupied input instead.
            var target = input?.userData as WhimShaderSwitcherView;
            if (target == null && source == switcherDrag)
                target = PlaceSwitcherPort(switcherRelease ?? position);
            int index = target?.Insertion ?? -1;
            EndSwitcherDrag();
            if (target == null) return false;
            if (index >= 0 && target.model.owner == Graph && target.model.CanInsert(source.slot))
                EditSwitcher("Insert Switcher Input", () => target.model.Insert(source.slot, index));
            return true;
        }

        void EditSwitcher(string label, Action edit)
        {
            // Unlike a wire-only edit this can add/remove ports and change selection.
            graphObject.RegisterCompleteObjectUndo(label);
            edit();
            nextUpdate = 0;
        }

        void CompactSwitchers()
        {
            foreach (var node in Graph.removedEdges.Select(e => e.inputSlot.node)
                .Concat(Graph.addedNodes).OfType<WhimShaderSwitcherNode>().Distinct().ToArray())
                if (ReferenceEquals(Graph.GetNodeFromId(node.objectId), node)) node.Compact();
        }

        static bool Numeric(MaterialSlot slot) => slot?.concreteValueType is ConcreteSlotValueType.Vector1
            or ConcreteSlotValueType.Vector2 or ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4;

        void SwitcherMenu(ContextualMenuPopulateEvent evt, VisualElement target)
        {
            if (!Editable || target == null) return;
            var wire = target as EdgeView ?? target.GetFirstAncestorOfType<EdgeView>();
            if (wire?.userData is IEdge edge && Numeric(edge.outputSlot.slot))
            {
                var point = editor.graphView.contentViewContainer.WorldToLocal(evt.mousePosition);
                evt.menu.InsertAction(0, "Insert Switcher", _ =>
                {
                    if (!Graph.edges.Contains(edge)) return;
                    EditSwitcher("Insert Switcher", () =>
                    {
                        var node = new WhimShaderSwitcherNode();
                        var draw = node.drawState;
                        draw.position = new Rect(point - new Vector2(24, 12), Vector2.zero);
                        node.drawState = draw;
                        Graph.AddNode(node);
                        Graph.Connect(edge.outputSlot, node.GetSlotReference(node.Selected));
                        Graph.Connect(node.GetSlotReference(WhimShaderSwitcherNode.Output), edge.inputSlot);
                    });
                });
                return;
            }
            var view = target as Node ?? target.GetFirstAncestorOfType<Node>();
            if (view is not IShaderNodeView shader) return;
            if (shader.node is RedirectNodeData redirect && Numeric(redirect.FindOutputSlot<MaterialSlot>(RedirectNodeData.kOutputSlotID)))
                evt.menu.InsertAction(0, "Convert to Switcher", _ => ConvertSwitcher(redirect));
            if (shader.node is WhimShaderSwitcherNode selector)
                evt.menu.InsertAction(0, selector.Inputs.Count == 1 ? "Convert to Reroute" :
                    "Convert to Reroute (Keep Selected Input)", _ => ConvertSwitcher(selector));
        }

        void ConvertSwitcher(AbstractMaterialNode previous)
        {
            if (!ReferenceEquals(Graph.GetNodeFromId(previous.objectId), previous)) return;
            int input = previous is WhimShaderSwitcherNode sw ? sw.Selected : RedirectNodeData.kInputSlotID;
            var edges = Graph.GetEdges(previous).ToArray();
            var producer = edges.FirstOrDefault(e => e.inputSlot.node == previous && e.inputSlot.slotId == input);
            AbstractMaterialNode next;
            if (previous is RedirectNodeData) next = new WhimShaderSwitcherNode();
            else
            {
                next = new RedirectNodeData();
                next.AddSlot(new DynamicVectorMaterialSlot(RedirectNodeData.kInputSlotID, "", "", SlotType.Input, Vector4.zero, literalMode: true));
                next.AddSlot(new DynamicVectorMaterialSlot(RedirectNodeData.kOutputSlotID, "", "", SlotType.Output, Vector4.zero, literalMode: true));
            }
            next.drawState = previous.drawState;
            next.group = previous.group;
            EditSwitcher("Convert to " + next.name, () =>
            {
                Graph.RemoveElements(new[] { previous }, edges, Array.Empty<GroupData>(), Array.Empty<StickyNoteData>());
                Graph.AddNode(next, false);
                if (producer != null) Graph.Connect(producer.outputSlot, next.GetInputSlots<MaterialSlot>().Single().slotReference);
                var output = next.GetOutputSlots<MaterialSlot>().Single().slotReference;
                foreach (var e in edges)
                    if (e.outputSlot.node == previous) Graph.Connect(output, e.inputSlot);
            });
        }
    }
}
