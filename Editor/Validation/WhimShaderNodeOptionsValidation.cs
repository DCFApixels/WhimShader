using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.UIElements;
using Node = UnityEditor.Experimental.GraphView.Node;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckNodeOptions(string monitor) =>
            CheckGraphView(monitor, "NodeOptions", host => host.VerifyNodeOptions());

        async Task<object> VerifyNodeOptions()
        {
            var checks = new List<string>();
            void Check(bool ok, string label)
            {
                validationGuard.Check();
                if (!ok) throw new InvalidOperationException(label + " after " + string.Join(", ", checks));
                checks.Add(label);
            }
            async Task Layout()
            {
                SyncEdit();
                Repaint();
                await Task.Delay(150);
                validationGuard.Check();
            }
            Node View(AbstractMaterialNode node) => editor.graphView.nodes.OfType<Node>().Single(v =>
                v is IShaderNodeView model && model.node == node);
            async Task Inspect(AbstractMaterialNode node)
            {
                editor.graphView.ClearSelection();
                editor.graphView.AddToSelection(View(node));
                await Layout();
            }
            T Field<T>(string id) where T : VisualElement => nodeSettings.Q<T>(id) ??
                throw new InvalidOperationException("Missing " + id + " after " + string.Join(", ", checks));
            void Submit(Button button)
            {
                using var evt = NavigationSubmitEvent.GetPooled();
                evt.target = button;
                button.SendEvent(evt);
            }
            void History(string label, Action edit, Func<bool> before, Func<bool> after)
            {
                Undo.IncrementCurrentGroup();
                edit();
                Undo.FlushUndoRecordObjects();
                Check(after() && Undo.GetCurrentGroupName() == label, label);
                Undo.IncrementCurrentGroup();
                Undo.PerformUndo();
                FlushHistory();
                Check(before(), "Undo " + label);
                Undo.PerformRedo();
                FlushHistory();
                Check(after(), "Redo " + label);
            }
            bool Visible(AbstractMaterialNode node, int id)
            {
                var port = View(node).Query<ShaderPort>().ToList().Single(p => p.slot.id == id);
                return (port.slot.isInputSlot ? port.parent : port).resolvedStyle.display != DisplayStyle.None;
            }
            void Fits(string section)
            {
                var bounds = nodeSettings.contentViewport.worldBound;
                var fields = nodeSettings.Q(section).Query<VisualElement>().ToList().Where(v =>
                    v is TextField or Button or DropdownField or EnumField or RadioButton or Toggle).Where(v => v.worldBound.width > 0).ToList();
                Check(fields.Count > 0 && fields.All(v => v.worldBound.xMin >= bounds.xMin - 1 && v.worldBound.xMax <= bounds.xMax + 1),
                    section + " fits 232px panel");
            }
            string pbrId = Graph.GetNodes<UnityPBRNode>().Single().objectId;
            UnityPBRNode Pbr() => (UnityPBRNode)Graph.GetNodeFromId(pbrId);
            SceneLightingNode Scene() => Graph.GetNodes<SceneLightingNode>().Single();
            WhimShaderRerouteNode Route() => Graph.GetNodes<WhimShaderRerouteNode>().Single();
            WhimShaderCustomFunctionNode Fn() => Graph.GetNodes<WhimShaderCustomFunctionNode>().Single();
            var first = new Vector1Node();
            var second = new SineNode();
            foreach (var node in new AbstractMaterialNode[] { new SceneLightingNode(), new WhimShaderRerouteNode(),
                         new WhimShaderCustomFunctionNode(), first, second, new NormalVectorNode() })
                Graph.AddNode(node, usePreviewPref: false);
            Graph.Connect(first.GetSlotReference(Vector1Node.OutputSlotId), Route().In.slotReference);
            Route().Insert(second.GetOutputSlots<MaterialSlot>().Single(), 1);
            Graph.Connect(Route().Out.slotReference, Fn().GetSlotReference(0));
            Graph.Connect(Fn().GetSlotReference(1), Pbr().GetSlotReference(UnityPBRNode.MetallicSlot));
            Graph.Connect(Graph.GetNodes<NormalVectorNode>().Single().GetSlotReference(0), Pbr().GetSlotReference(UnityPBRNode.WorldNormalSlot));
            Graph.Connect(Scene().GetSlotReference(2), Pbr().GetSlotReference(UnityPBRNode.EmissionSlot));
            Graph.ValidateGraph();
            CreateGUI();
            await Layout();
            var tab = nodeSettings.GetFirstAncestorOfType<Tab>();
            tab.GetFirstAncestorOfType<TabView>().activeTab = tab;
            var panel = tab.GetFirstAncestorOfType<ShaderGraphFloatingPanel>();
            panel.Placement.bounds.width = 232;
            panel.Place();

            await Inspect(Route());
            int other = Route().Inputs[1].id;
            Field<TextField>("reroute-name-0").value = "Low";
            Field<TextField>("reroute-name-" + other).value = "High";
            await Layout();
            Fits("reroute-inputs");
            History("Select Reroute Input", () => Field<RadioButton>("reroute-active-" + other).value = true,
                () => Route().GetInputNodeFromSlot(0) is Vector1Node && Route().InputName(0) == "Low",
                () => Route().GetInputNodeFromSlot(0) is SineNode && Route().InputName(0) == "High");
            await Inspect(Route());
            Check(Route().Inputs.Select(s => Route().InputName(s.id)).SequenceEqual(new[] { "Low", "High" }) &&
                Field<RadioButton>("reroute-active-0").value, "names follow physical wires");

            await Inspect(Fn());
            Submit(Field<Button>("function-add-port"));
            await Layout();
            var extra = Fn().draft.ports.Last().id;
            VisualElement Row() => Field<VisualElement>("function-port-" + extra);
            Row().Q<TextField>("port-name").value = "Offset";
            Row().Q<DropdownField>("port-type").value = "Float2";
            Submit(Row().Query<Button>().ToList().First(b => b.tooltip == "Move up"));
            await Layout();
            Fits("function-signature");
            Check(Fn().draft.ports[0].name == "Offset" && Fn().draft.ports[0].type == "Float2" &&
                Fn().FindInputSlot<MaterialSlot>(extra) == null &&
                View(Fn()).Q<WhimShaderFunctionEditor>().Q("function-port-" + extra).Q<TextField>("port-name").value == "Offset",
                "inline and inspector share one unapplied draft");
            bool Wired() => Fn().GetInputNodeFromSlot(0) == Route() && Pbr().GetInputNodeFromSlot(UnityPBRNode.MetallicSlot) == Fn();
            History("Compile Custom Function", () => Submit(Field<Button>("signature-compile")),
                () => Wired() && Fn().FindInputSlot<MaterialSlot>(extra) == null,
                () => Wired() && Fn().GetInputSlots<MaterialSlot>().First().id == extra);
            await Inspect(Fn());
            Row().Q<TextField>("port-name").value = "In";
            Submit(Field<Button>("signature-compile"));
            Check(Wired() && Fn().FindInputSlot<MaterialSlot>(extra).RawDisplayName() == "Offset" &&
                Field<Foldout>("function-signature").Q<HelpBox>().text.Contains("unique"), "invalid draft keeps compiled signature");
            Row().Q<TextField>("port-name").value = "Offset";

            await Inspect(Scene());
            History("Show Scene Lighting Outputs", () => Field<Toggle>("lighting-Main").value = false,
                () => Scene().Shows(1), () => !Scene().Shows(1));
            await Inspect(Scene());
            Check(!Visible(Scene(), 1) && Visible(Scene(), 2) && Visible(Scene(), 5), "connected output pinned");
            Fits("lighting-outputs");
            await Inspect(Pbr());
            Check(Field<DropdownField>("pbr-normal-space").value == "World" && !Visible(Pbr(), UnityPBRNode.SpecularSlot)
                && !Visible(Pbr(), UnityPBRNode.CoatMaskSlot) && Visible(Pbr(), UnityPBRNode.MetallicSlot), "default PBR ports");
            History("Change PBR Workflow", () => Field<DropdownField>("pbr-workflow").value = "Specular",
                () => !Pbr().specularWorkflow && Wired(), () => Pbr().specularWorkflow && Wired());
            await Inspect(Pbr());
            Field<Toggle>("pbr-coat").value = true;
            Field<DropdownField>("pbr-normal-space").value = "Tangent";
            await Layout();
            Fits("whim-stage-settings");
            Check(Visible(Pbr(), UnityPBRNode.SpecularSlot) && Visible(Pbr(), UnityPBRNode.CoatMaskSlot) &&
                Visible(Pbr(), UnityPBRNode.CoatSmoothnessSlot) && !StageUsage(Graph).ContainsKey(Fn()), "coat ports and parked workflow");
            string ShaderCode() => WhimShaderRerouteNode.Generate(Graph, null, GenerationMode.ForReals,
                "Hidden/WhimShader/NodeOptions").generatedShader;
            var source = ShaderCode();
            Check(source.Contains("TransformTangentToWorld(") && source.Contains("IN.WorldSpaceBiTangent") &&
                !source.Contains("WhimFunction_"), "tangent frame and inactive branch excluded");
            CompileOptions(source, "Specular clear coat");
            Field<Toggle>("pbr-highlights").value = false;
            Field<Toggle>("pbr-reflections").value = false;
            Field<DropdownField>("pbr-normal-space").value = "Object";
            await Layout();
            source = ShaderCode();
            Check(source.Contains("TransformObjectToWorldNormal(") && source.Contains(", false, false, "), "object normal and independent switches");
            CompileOptions(source, "No highlights or reflections");
            var reopened = new GraphData { messageManager = new MessageManager() };
            try
            {
                MultiJson.Deserialize(reopened, MultiJson.Serialize(Graph));
                reopened.OnEnable();
                reopened.ValidateGraph();
                var material = reopened.GetNodes<UnityPBRNode>().Single();
                var fn = reopened.GetNodes<WhimShaderCustomFunctionNode>().Single();
                Check(material.specularWorkflow && material.clearCoat && !material.highlights && !material.reflections &&
                    material.normalSpace == CoordinateSpace.Object && material.GetInputNodeFromSlot(UnityPBRNode.MetallicSlot) == fn &&
                    fn.GetInputSlots<MaterialSlot>().First().id == extra && !reopened.GetNodes<SceneLightingNode>().Single().Shows(1)
                    && reopened.GetNodes<WhimShaderRerouteNode>().Single().InputName(0) == "High", "MultiJson round trip");
            }
            finally { reopened.OnDisable(); }
            Field<DropdownField>("pbr-workflow").value = "Metallic";
            await Layout();
            Check(Wired() && ShaderCode().Contains("WhimFunction_"), "reactivated metallic wire");
            var secondPbr = new UnityPBRNode { specularWorkflow = true, clearCoat = true };
            Graph.AddNode(secondPbr, usePreviewPref: false);
            Graph.Connect(secondPbr.GetSlotReference(UnityPBRNode.ColorSlot), Pbr().GetSlotReference(UnityPBRNode.BaseColorSlot));
            Graph.ValidateGraph();
            CompileOptions(ShaderCode(), "Metallic and specular nodes in the same pass");
            Check(secondPbr.highlights && !Pbr().highlights && Wired(), "independent lighting in the same shader");
            Check(previewService.RawRenderCount == 0 && previewService.ShaderBuildCount == 0, "no preview rendering");
            return new { passed = checks.Count, checks };
        }

        void CompileOptions(string source, string label)
        {
            validationGuard.Check();
            var shader = ShaderUtil.CreateShaderAsset(source, false);
            Material material = null;
            try
            {
                shader.hideFlags = HideFlags.HideAndDontSave;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                WhimShaderURPValidation.CompilePass(material, 0, label);
            }
            finally
            {
                if (material != null) DestroyImmediate(material);
                DestroyImmediate(shader);
            }
        }
    }
}
