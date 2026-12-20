using System;
using System.Collections.Generic;
using UnityEditor.ShaderGraph;
using UnityEditor.Experimental.GraphView;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // Keep the native PortInputView / ShaderPort hierarchy for FindPort, edge
    // dragging and reconnection. Only the radio buttons and drop gap are ours.
    internal sealed class WhimShaderSwitcherView : IDisposable
    {
        internal readonly MaterialNodeView view;
        internal readonly WhimShaderSwitcherNode model;
        readonly List<Edge> dimmed = new();
        readonly List<Choice> choices = new();
        readonly Label gap = new("+") { name = "switcher-gap", pickingMode = PickingMode.Ignore };
        readonly PickingMode outputPicking;
        readonly StyleEnum<Overflow> originalOverflow;
        readonly int outputIndex;
        internal ShaderPort AddPort { get; private set; }
        internal int Insertion { get; private set; } = -1;

        // A passive target lets GraphView own selection and dragging, including on the dot.
        internal sealed class Choice : VisualElement
        {
            readonly WhimShaderSwitcherView owner;
            readonly int input;
            internal Choice(WhimShaderSwitcherView owner, int input)
            {
                this.owner = owner;
                this.input = input;
                name = "switcher-choice";
                Add(new VisualElement { name = "switcher-dot", pickingMode = PickingMode.Ignore });
            }
            internal void Select() => owner.Choose(input);
        }

        internal struct Press
        {
            Choice target;
            Vector2 start;

            internal void Begin(Choice choice, Vector2 position) { target = choice; start = position; }
            internal void Move(Vector2 position)
            {
                if (target != null && position != start) target = null;
            }
            internal Choice Release(Vector2 position)
            {
                var result = position == start ? target : null;
                target = null;
                return result;
            }
        }

        internal WhimShaderSwitcherView(MaterialNodeView view, WhimShaderSwitcherNode model)
        {
            this.view = view;
            this.model = model;
            // MaterialNodeView overrides GraphView's rounded clip. Restore it on
            // the body only, so the selectors can extend across the centre line.
            originalOverflow = view.mainContainer.style.overflow;
            view.mainContainer.style.overflow = Overflow.Hidden;
            // The output background must be painted before the radio buttons.
            // The matching row-reverse keeps the output on the right.
            outputIndex = view.outputContainer.parent.IndexOf(view.outputContainer);
            view.outputContainer.PlaceBehind(view.inputContainer);
            outputPicking = view.outputContainer.pickingMode;
            view.outputContainer.pickingMode = PickingMode.Ignore;
            view.AddToClassList("whimshader-switcher");
        }

        internal void Refresh()
        {
            RestoreWires();
            choices.RemoveAll(b => b.parent == null || !view.inputContainer.Contains(b));
            foreach (var input in view.inputContainer.Query<ShaderPort>().ToList())
            {
                var row = input.parent;
                row.AddToClassList("whimshader-switcher-row");
                int id = input.slot.id;
                bool active = id == model.Selected;
                var radio = row.Q<Choice>("switcher-choice");
                if (radio == null)
                {
                    radio = new Choice(this, id);
                    row.Add(radio);
                    choices.Add(radio);
                }
                radio.tooltip = input.slot.isConnected ? "Use this input" : "Connect a source";
                radio.EnableInClassList("whimshader-selected", active && input.slot.isConnected);
                radio.Q("switcher-dot").style.backgroundColor = active && input.slot.isConnected
                    ? input.portColor : Color.clear;
                if (!active)
                    foreach (var edge in input.connections)
                    {
                        edge.AddToClassList("whimshader-switcher-inactive");
                        dimmed.Add(edge);
                    }
            }
        }

        void Choose(int id)
        {
            if (model.owner?.owner == null || model.Selected == id ||
                model.FindInputSlot<UnityEditor.ShaderGraph.MaterialSlot>(id)?.isConnected != true) return;
            model.owner.owner.RegisterCompleteObjectUndo("Select Switcher Input");
            model.Select(id);
            Refresh();
        }

        void RestoreWires()
        {
            foreach (var edge in dimmed) edge.RemoveFromClassList("whimshader-switcher-inactive");
            dimmed.Clear();
        }

        // Coordinates are local to #input, independent of canvas zoom and pan.
        // The 24px rows and 48px body match WhimShaderWindow.uss Reroute.
        internal int InsertionAt(Vector2 local)
        {
            const float row = 24;
            int count = choices.Count;
            int visible = count + (gap.parent != null ? 1 : 0);
            if (count == 0 || local.x < -12 || local.x > 48 ||
                local.y < -row / 2 || local.y > visible * row + row / 2) return -1;
            int line = Mathf.FloorToInt(local.y / row);
            if (gap.parent != null && line == Insertion) return Insertion;
            // Include the inset Reroute socket (6px margin + 8px connector) and the
            // approach from the left. The selector starts at x = 16.
            if (line >= 0 && line < visible && local.x >= -6 && local.x < 16 &&
                Mathf.Abs(local.y - (line + .5f) * row) <= 6) return -1;
            if (gap.parent != null && line > Insertion) local.y -= row;
            return Mathf.Clamp(Mathf.FloorToInt(local.y / row + .5f), 0, count);
        }

        // Register a real destination before GraphView asks for compatible ports.
        // It borrows the selected slot's type and stage, but is outside the native
        // input list. A new model slot is allocated only on a successful drop.
        internal bool BeginWire(MaterialSlot source, IEdgeConnectorListener listener)
        {
            if (choices.Count == 0 || !model.CanInsert(source)) return false;
            var slot = model.FindInputSlot<MaterialSlot>(model.Selected);
            if (!slot.isConnected) return false;
            if (AddPort == null)
            {
                AddPort = ShaderPort.Create(slot, listener);
                AddPort.name = "switcher-add-port";
                AddPort.userData = this;
                AddPort.portName = "";
                AddPort.portColor = new Color32(153, 213, 255, 255);
            }
            else AddPort.slot = slot;
            view.inputContainer.parent.Add(AddPort);
            ShowGap(choices.Count);
            return true;
        }

        internal void ShowGap(int index)
        {
            if (choices.Count == 1 && !model.FindInputSlot<UnityEditor.ShaderGraph.MaterialSlot>(model.Selected).isConnected)
            {
                Insertion = 0;
                return;
            }
            if (Insertion == index) return;
            gap.RemoveFromHierarchy();
            Insertion = index;
            view.inputContainer.Insert(index, gap);
            if (AddPort != null) AddPort.style.top = 24 * index;
        }

        internal void HideGap()
        {
            gap.RemoveFromHierarchy();
            AddPort?.RemoveFromHierarchy();
            Insertion = -1;
        }

        public void Dispose()
        {
            HideGap();
            AddPort?.Dispose();
            view.mainContainer.style.overflow = originalOverflow;
            var parent = view.outputContainer.parent;
            if (parent != null && outputIndex >= 0)
                parent.Insert(Math.Min(outputIndex, parent.childCount), view.outputContainer);
            view.outputContainer.pickingMode = outputPicking;
            RestoreWires();
            foreach (var choice in choices) choice.RemoveFromHierarchy();
            view.RemoveFromClassList("whimshader-switcher");
        }
    }
}
