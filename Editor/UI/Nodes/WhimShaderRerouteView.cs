using System;
using System.Collections.Generic;
using UnityEditor.ShaderGraph;
using UnityEditor.Experimental.GraphView;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // Keep native ShaderPort children directly under their containers for FindPort, edge
    // dragging and reconnection. Only the radio buttons and drop gap are ours.
    internal sealed class WhimShaderRerouteView : IDisposable
    {
        internal readonly Node view;
        internal readonly WhimShaderRerouteNode model;
        readonly List<Edge> dimmed = new();
        readonly List<Choice> choices = new();
        VisualElement gap, ghostInput, ghostOutput, ghostSocket;
        const string Above = "whimshader-reroute-above", Below = "whimshader-reroute-below";
        readonly StyleEnum<Overflow> originalOverflow;
        int rows;
        internal int Insertion { get; private set; } = -1;

        // A passive target lets GraphView own selection and dragging, including on the dot.
        internal sealed class Choice : VisualElement
        {
            readonly WhimShaderRerouteView owner;
            internal readonly int input;
            internal Choice(WhimShaderRerouteView owner, int input)
            {
                this.owner = owner;
                this.input = input;
                name = "reroute-choice";
                Add(WhimShaderBranchChoice.Marker("reroute-dot"));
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

        internal WhimShaderRerouteView(Node view, WhimShaderRerouteNode model)
        {
            this.view = view;
            this.model = model;
            // Clip the rounded body, keeping the insertion marker outside its bounds.
            originalOverflow = view.mainContainer.style.overflow;
            view.mainContainer.style.overflow = Overflow.Hidden;
            view.AddToClassList("whimshader-reroute");
        }

        internal void Refresh()
        {
            RestoreWires();
            var ports = view.inputContainer.Query<ShaderPort>().ToList();
            rows = ports.Count;
            for (int i = choices.Count - 1; i >= 0; i--)
            {
                if (rows > 1 && ports.Exists(p => p.slot.id == choices[i].input)) continue;
                choices[i].RemoveFromHierarchy();
                choices.RemoveAt(i);
            }
            if (rows == 1) ports[0].tooltip = model.InputName(ports[0].slot.id);
            if (rows < 2) return;
            var choice = WhimShaderBranchChoice.Read(model);
            for (int i = 0; i < rows; i++)
            {
                var input = ports[i];
                int id = input.slot.id;
                bool active = id == choice.input;
                var radio = choices.Find(c => c.input == id);
                if (radio == null)
                {
                    radio = new Choice(this, id);
                    view.Add(radio);
                    choices.Add(radio);
                }
                radio.style.top = i * Row;
                var label = model.InputName(id);
                input.tooltip = radio.tooltip = !input.slot.isConnected ? "Connect a source" :
                    choice.title + " · " + (label.Length == 0 ? "Input " + (i + 1) : label) +
                    (active ? " (selected)" : "") + "\n" + choice.hint;
                radio.EnableInClassList("whimshader-selected", active && input.slot.isConnected);
                WhimShaderBranchChoice.Paint(radio.Q("reroute-dot"), active && input.slot.isConnected, input.portColor);
                if (!active)
                    foreach (var edge in input.connections)
                    {
                        edge.AddToClassList("whimshader-reroute-inactive");
                        dimmed.Add(edge);
                    }
            }
        }

        void Choose(int id)
        {
            if (model.owner?.owner == null || model.Selected == id ||
                model.FindInputSlot<UnityEditor.ShaderGraph.MaterialSlot>(id)?.isConnected != true) return;
            model.owner.owner.RegisterCompleteObjectUndo("Select Reroute Input");
            model.Select(id);
            Refresh();
        }

        void RestoreWires()
        {
            foreach (var edge in dimmed) edge.RemoveFromClassList("whimshader-reroute-inactive");
            dimmed.Clear();
        }

        // Local coordinates stay relative to real sockets. The insertion hint is
        // an overlay, so neither the row positions nor the output can drift.
        const float Row = 24;
        internal int InsertionAt(Vector2 local)
        {
            if (rows == 0 || local.x < -12 || local.x > 48) return -1;
            // Start near the node, then keep the entire visible extension droppable.
            if (local.y < (Insertion == 0 ? -Row : -Row / 2) ||
                local.y > rows * Row + (Insertion == rows ? Row : Row / 2)) return -1;
            if (local.x >= -6 && local.x < 16 && local.y >= 0 && local.y < rows * Row &&
                Mathf.Abs(local.y % Row - Row / 2) <= 6) return -1;
            return Mathf.Clamp(Mathf.FloorToInt(local.y / Row + .5f), 0, rows);
        }

        internal void InsertBranch(UnityEditor.ShaderGraph.MaterialSlot source, int index)
        {
            // Commit the previewed area. The old first socket stays at its canvas
            // position when adding above it, even at a non-unit graph zoom.
            bool prepend = index == 0 && model.In.isConnected;
            if (!model.Insert(source, index) || !prepend) return;
            var state = model.drawState;
            var rect = state.position;
            rect.y -= Row;
            state.position = rect;
            model.drawState = state;
            var bounds = view.GetPosition();
            bounds.y -= Row;
            view.SetPosition(bounds);
        }

        void CreateGhost()
        {
            gap = new VisualElement { name = "reroute-gap", pickingMode = PickingMode.Ignore };
            ghostInput = new VisualElement { name = "reroute-ghost-input", pickingMode = PickingMode.Ignore };
            ghostOutput = new VisualElement { name = "reroute-ghost-output", pickingMode = PickingMode.Ignore };
            ghostSocket = new VisualElement { name = "reroute-ghost-socket", pickingMode = PickingMode.Ignore };
            ghostInput.Add(ghostSocket);
            gap.Add(ghostInput);
            gap.Add(ghostOutput);
            gap.Add(new Label("+") { name = "reroute-ghost-plus", pickingMode = PickingMode.Ignore });
        }

        internal void ShowGap(int index, Color? wireColor = null)
        {
            if (Insertion == index) return;
            if (gap == null) CreateGhost();
            if (gap.parent == null)
            {
                ghostInput.style.backgroundColor = view.inputContainer.resolvedStyle.backgroundColor;
                ghostOutput.style.backgroundColor = view.outputContainer.resolvedStyle.backgroundColor;
                var color = wireColor ?? Color.white;
                ghostSocket.style.borderLeftColor = ghostSocket.style.borderRightColor =
                    ghostSocket.style.borderTopColor = ghostSocket.style.borderBottomColor = color;
                view.Add(gap);
            }
            Insertion = index;
            bool above = index == 0, below = index == rows;
            view.EnableInClassList(Above, above);
            view.EnableInClassList(Below, below);
            // Between occupied rows only the strip between the two sockets is free.
            gap.style.height = above || below ? Row : Row / 2;
            gap.style.top = index * Row - (above ? Row : below ? 0 : Row / 4);
        }

        internal void HideGap()
        {
            if (Insertion < 0) return;
            gap.RemoveFromHierarchy();
            view.RemoveFromClassList(Above);
            view.RemoveFromClassList(Below);
            Insertion = -1;
        }

        public void Dispose()
        {
            HideGap();
            view.mainContainer.style.overflow = originalOverflow;
            RestoreWires();
            foreach (var choice in choices) choice.RemoveFromHierarchy();
            view.RemoveFromClassList("whimshader-reroute");
        }
    }
}
