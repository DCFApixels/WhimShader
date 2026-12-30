using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // A marker describes the choice we can actually know in the editor. A connected
    // predicate can vary per pixel / primitive, and a material can override a keyword.
    internal readonly struct WhimShaderBranchChoice
    {
        internal readonly int? input;
        internal readonly int? predicate;
        internal readonly string title, hint;
        WhimShaderBranchChoice(int? input, string title, string hint, int? predicate = null)
        {
            this.input = input;
            this.title = title;
            this.hint = hint;
            this.predicate = predicate;
        }

        internal static WhimShaderBranchChoice Read(AbstractMaterialNode node, WhimCustomPass automatic = null)
        {
            switch (node)
            {
                case WhimShaderRerouteNode reroute:
                    return new(reroute.Selected, "Manual", "Click a dot to select the source for this graph.");
                case BranchNode:
                    var condition = node.FindInputSlot<BooleanMaterialSlot>(0);
                    return new(condition == null || Connected(condition) ? null : condition.value ? 1 : 2,
                        "Runtime", "Predicate selects True or False when the shader runs.", 0);
                case WhimGeometryBranchNode:
                    var scalar = node.FindInputSlot<Vector1MaterialSlot>(3);
                    return new(scalar == null || Connected(scalar) ? null : scalar.value > 0 ? 1 : 2,
                        "Geometry", "A positive Predicate emits True. Zero or negative emits False.", 3);
                case KeywordNode { keyword: { } keyword }:
                    int? id = keyword.keywordType == KeywordType.Boolean ? (keyword.value == 1 ? 1 : 2) :
                        keyword.value >= 0 && keyword.value < keyword.entries.Count ? keyword.entries[keyword.value].id : null;
                    return new(id, "Keyword default", "The graph default is shown. The material or active keyword can select another variant.");
                case DropdownNode { dropdown: { } dropdown }:
                    return new(dropdown.value >= 0 && dropdown.value < dropdown.entries.Count ?
                        dropdown.entries[dropdown.value].id : null, "Dropdown default",
                        "The graph default is shown. Each Sub Graph instance chooses its own input.");
                case WhimShaderPassSwitchNode { Geometry: true }:
                    return new(null, "Per pass", "The rendering pass selects geometry. Empty overrides use Default.");
                case WhimShaderPassSwitchNode pass:
                    string label = pass.PreviewPass == "default" ? "Default" : "Forward";
                    if (pass.PreviewPass == WhimShaderPassSwitchNode.Auto) label = automatic?.name ?? "Forward";
                    else if (pass.PreviewPass != "1" && pass.PreviewPass != "default")
                        foreach (var choice in WhimShaderPassSwitchNode.Choices(pass.owner))
                            if (choice.Key == pass.PreviewPass) { label = choice.Label; break; }
                    return new(pass.owner == null ? WhimShaderPassSwitchNode.Default : pass.ResolvePreviewInput(automatic),
                        label + " preview", "Set the pass in Node Settings → Preview. Auto follows Shader Preview, using Forward for Combined. Empty overrides use Default.");
                default:
                    return default;
            }

            static bool Connected(MaterialSlot slot) => slot.owner?.owner != null && slot.isConnected;
        }

        internal string Description(AbstractMaterialNode node)
        {
            string value = input.HasValue ? node.FindInputSlot<MaterialSlot>(input.Value)?.RawDisplayName() :
                predicate.HasValue ? "Predicate" : null;
            return string.IsNullOrEmpty(value) ? title : title + " · " + value;
        }

        internal static VisualElement Marker(string name)
        {
            var dot = new VisualElement { name = name, pickingMode = PickingMode.Ignore };
            dot.AddToClassList("whimshader-choice-dot");
            return dot;
        }

        internal static void Paint(VisualElement dot, bool active, Color color)
        {
            dot.EnableInClassList("whimshader-selected", active);
            dot.style.backgroundColor = active ? color : Color.clear;
        }
    }
}
