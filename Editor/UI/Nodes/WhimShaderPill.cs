using UnityEditor.Experimental.GraphView;
using UnityEditor.ShaderGraph;
using UnityEngine.UIElements;
using Node = UnityEditor.Experimental.GraphView.Node;
using Changes = DCFApixels.WhimShader.WhimShaderNodePresentation.Changes;

namespace DCFApixels.WhimShader
{
    // The model and native port remain owned by Shader Graph. Share GraphView's
    // actual Pill (including its sliced background) with the detached drag view.
    internal static class WhimShaderPill
    {
        internal const string HighlightClass = "whimshader-pill-highlight";
        internal static bool Supports(AbstractMaterialNode node) => node is PropertyNode or CustomInterpolatorNode;

        internal static void Bind(Node view, Changes changes)
        {
            if (view is not TokenNode)
                Mount(view, changes);
            changes.Class(view, "whimshader-pill");
            changes.Class(view.Q("icon"), "whimshader-presentation-hidden");
            changes.Class(view.Q("title-label"), "whimshader-presentation-hidden");
        }

        static void Mount(Node view, Changes changes)
        {
            // The stock Node stylesheet also paints #output without a .node
            // qualifier. Remove it before installing TokenNode's skin.
            for (int i = 0; i < view.styleSheets.count; ++i)
            {
                var sheet = view.styleSheets[i];
                if (sheet.name != "Node") continue;
                view.styleSheets.Remove(sheet);
                changes.Record(() => view.styleSheets.Add(sheet));
                break;
            }

            // MaterialNodeView is sealed. Reuse TokenNode's native template and
            // keep the original containers for FindPort, inspector and Undo.
            var token = new TokenNode(null, null);
            for (int i = 0; i < token.styleSheets.count; ++i)
                AddSheet(view, token.styleSheets[i], changes);
            var pill = token.Q<Pill>("pill");
            var body = pill.Q("node-border").parent;
            var selection = view.Q("selection-border");
            pill.Q("node-border").RemoveFromHierarchy();
            pill.Q("selection-border").RemoveFromHierarchy();
            pill.AddToClassList("has-right");
            view.Insert(0, pill);
            changes.Record(pill.RemoveFromHierarchy);
            changes.Move(selection, body);
            changes.Move(view.mainContainer, body);
            changes.Class(view, "token-node");
            changes.RemoveClass(view, "node");
            changes.RemoveClass(view, "graphElement");
        }

        static void AddSheet(Node view, StyleSheet sheet, Changes changes)
        {
            if (sheet == null || view.styleSheets.Contains(sheet)) return;
            view.styleSheets.Add(sheet);
            changes.Record(() => view.styleSheets.Remove(sheet));
        }
    }
}
