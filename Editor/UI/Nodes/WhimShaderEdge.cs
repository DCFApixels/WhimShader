// Adapted from WhimTex ShaderGraphWindow.Edges.cs.
// Copyright (c) 2026 Mikhail. MIT. See ../Workspace/LICENSE.WhimTex.md.
using System.Linq;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using Edge = UnityEditor.Experimental.GraphView.Edge;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimShaderEdge : Edge
    {
        protected override EdgeControl CreateEdgeControl() =>
            new WireControl(this) { capRadius = 4, interceptWidth = 6 };

        public override void OnPortChanged(bool isInput)
        {
            ((WireControl)edgeControl).RefreshPorts();
            base.OnPortChanged(isInput);
        }

        // GraphEditorView creates its own Edge, with no factory hook. Swap only a
        // newly committed input's view, leaving the model and live drag alone.
        internal static void Bind(GraphView canvas, ShaderPort input)
        {
            if (input.direction != Direction.Input || !input.connected) return;
            var original = input.connections.FirstOrDefault();
            if (original == null || original.GetType() != typeof(Edge) || original.userData is not IEdge ||
                original.output is not ShaderPort output || original.input != input || original.parent == null) return;
            var edge = new WhimShaderEdge { userData = original.userData, output = output, input = input };
            bool selected = original.selected;
            var inputDisconnected = input.OnDisconnect;
            var outputDisconnected = output.OnDisconnect;
            try
            {
                // SG refreshes a node's expanded state on disconnect. Neither port
                // actually changed, so avoid briefly showing disconnected controls.
                input.OnDisconnect = output.OnDisconnect = null;
                if (selected) canvas.RemoveFromSelection(original);
                output.Disconnect(original);
                input.Disconnect(original);
                original.output = null;
                original.input = null;
                canvas.RemoveElement(original);
                output.Connect(edge);
                input.Connect(edge);
                canvas.AddElement(edge);
                if (selected) canvas.AddToSelection(edge);
            }
            finally
            {
                input.OnDisconnect = inputDisconnected;
                output.OnDisconnect = outputDisconnected;
            }
        }

        sealed class WireControl : EdgeControl
        {
            readonly WhimShaderEdge edge;
            internal WireControl(WhimShaderEdge edge) => this.edge = edge;
            internal void RefreshPorts() => PointsChanged();

            protected override void ComputeControlPoints()
            {
                base.ComputeControlPoints();
                if (controlPoints == null) return;
                const float turn = 16, lead = 12;
                float reach = Mathf.Clamp(Vector2.Distance(from, to) * 2, turn, turn + lead);
                controlPoints[1] = from + (outputOrientation == Orientation.Horizontal ? Vector2.right : Vector2.up) * Reach(edge.output);
                controlPoints[2] = to - (inputOrientation == Orientation.Horizontal ? Vector2.right : Vector2.up) * Reach(edge.input);

                float Reach(Port port)
                {
                    float outset = port?.node switch
                    {
                        IShaderNodeView n when WhimShaderPill.Supports(n.node) => 20,
                        MaterialNodeView { node: not WhimShaderRerouteNode } => 12,
                        _ => 0
                    };
                    return Mathf.Min(reach, Mathf.Max(turn, reach - outset) * 1.15f);
                }
            }
        }
    }
}
