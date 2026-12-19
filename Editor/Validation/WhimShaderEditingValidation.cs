using System;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using NoteView = UnityEditor.ShaderGraph.Drawing.StickyNote;
using Presentation = DCFApixels.WhimShader.WhimShaderNodePresentationMetadata;
using Kind = DCFApixels.WhimShader.WhimShaderParameterItemKind;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderPerformance
    {
        public static async Task<object> CheckEditing()
        {
            using var first = new WhimShaderValidationFixture();
            var request = BuildGraph(2);
            request["parameters"]["Tint"] = new JObject { ["type"] = "Color", ["value"] = new JArray(.8, .2, .4, .65) };
            request["nodes"]["colorTest"] = new JObject { ["type"] = "Replace Color",
                ["in"] = new JObject { ["From"] = new JArray(.25, .5, .75) } };
            request["nodes"]["splitTest"] = new JObject { ["type"] = "Split" };
            var source = first.Open(first.Create(request));
            var bench = new Bench(source);
            await bench.Sample("open", null, null);
            var pixels = bench.Pixels(null);
            var raw = source.ValidateEdits();
            var after = new Bench(source);
            await after.Sample("open", null, null);
            if (after.Pixels(null) != pixels) throw new InvalidOperationException("Editing changed the original pixels.");

            using var second = new WhimShaderValidationFixture();
            var other = BuildGraph(2);
            other["parameters"]["Amount0"]["value"] = .1;
            var target = second.Open(second.Create(other));
            var before = new Bench(target);
            await before.Sample("open", null, null);
            var original = before.Pixels(null);
            target.ValidatePaste(raw, false);
            target.SaveGraphCore();
            target.DiscardChanges();
            var reopened = new Bench(target);
            await reopened.Sample("open", null, null);
            target.ValidateImportedSettings();
            target.ValidateNoteStyle();
            source.ValidateNoteStyle();
            if (reopened.Pixels(null) != original) throw new InvalidOperationException("Pasting changed the destination output.");
            return new { reset = true, hue = true, duplicate = true, parameterSwitch = true, clipboard = true,
                notes = true, crossDocument = true, saveOpen = true, undoRedo = true, pixels, destination = original };
        }
    }

    public sealed partial class WhimShaderWindow
    {
        static void VerifyEdit(bool result, string label)
        {
            if (!result) throw new InvalidOperationException(label);
        }
        void UndoEdit()
        {
            Undo.FlushUndoRecordObjects();
            Undo.IncrementCurrentGroup();
            Undo.PerformUndo();
            AuthoringEnsureReady();
        }
        void RedoEdit() { Undo.PerformRedo(); AuthoringEnsureReady(); }
        internal void SyncEdit()
        {
            nextEdit = nextUpdate = 0;
            Update();
        }
        internal string ValidateEdits()
        {
            AbstractMaterialNode Model(string id) => WhimShaderApi.Resolve(Graph, id);
            PropertyNode Param() => (PropertyNode)Model("param0");
            string amount = Param().property.objectId;
            string second = ((PropertyNode)Model("param1")).property.objectId;
            var canvas = editor.graphView;
            Node View(string id) => canvas.nodes.ToList().Single(n => n is IShaderNodeView v && v.node == Model(id));
            ShaderPort Port(string key) => View("freq0").Query<ShaderPort>().ToList()
                .Single(p => p.slot.isInputSlot && p.slot.RawDisplayName() == key);
            float B() => ((DynamicValueMaterialSlot)Port("B").slot).value.m00;
            var type = Port("B").slot.concreteValueType;
            int wires = Graph.edges.Count();
            VerifyEdit(B() == 6 && !ResetInput(Port("A")), "Invalid initial values or connected Reset.");
            Undo.IncrementCurrentGroup();
            VerifyEdit(ResetInput(Port("B")) && B() == 2 && Port("B").slot.concreteValueType == type &&
                Port("A").slot.isConnected && Graph.edges.Count() == wires && !ResetInput(Port("B")), "Reset default/type/wires.");
            UndoEdit(); VerifyEdit(B() == 6, "Reset Undo.");
            RedoEdit(); VerifyEdit(B() == 2, "Reset Redo.");
            UndoEdit();

            Color Tint() => Graph.properties.OfType<ColorShaderProperty>().Single(x => x.displayName == "Tint").value;
            var signed = WhimShaderHueDrag.ShiftHue(new Color(3, -.25f, 1, .4f), 1d / 3);
            VerifyEdit(Mathf.Approximately(signed.g, 3) && signed.b == -.25f && signed.a == .4f, "HDR hue.");
            var colorPort = View("colorTest").Query<ShaderPort>().ToList().Single(p => p.slot.RawDisplayName() == "From");
            var label = colorPort.Q("port-label");
            VerifyEdit(label.pickingMode == PickingMode.Position && label.ClassListContains("unity-base-field__label--with-dragger") &&
                colorPort.parent.Q<PortInputView>().Q<ColorField>() != null, "Missing color port binding.");
            Undo.IncrementCurrentGroup();
            VerifyEdit(ResetInput(colorPort) && ((ColorRGBMaterialSlot)colorPort.slot).value == Vector3.zero, "Color reset.");
            UndoEdit();
            VerifyEdit(((ColorRGBMaterialSlot)Model("colorTest").FindInputSlot<MaterialSlot>(1)).value.z == .75f, "Color reset Undo.");
            var original = Tint();
            var field = parameterPanel.Inspector.Query<ColorField>().ToList().Single(x => x.label == "Tint");
            VerifyEdit(field.labelElement.ClassListContains("unity-base-field__label--with-dragger") &&
                parameterPanel.Query<ColorField>().ToList().Any(x => x.label == "Default" &&
                    x.labelElement.ClassListContains("unity-base-field__label--with-dragger")), "Missing parameter hue bindings.");
            using (var drag = WhimShaderHueDrag.Bind(field, field.labelElement))
            {
                VerifyEdit(drag.Begin(), "Hue disabled.");
                drag.Apply(27); drag.Restore();
                VerifyEdit(Tint() == original, "Hue cancel.");
                VerifyEdit(drag.Begin(), "Hue start.");
                drag.Apply(10); drag.Apply(120); drag.Stop();
            }
            var rotated = Tint();
            VerifyEdit(rotated != original && rotated.a == original.a, "Hue rotation.");
            UndoEdit(); VerifyEdit(Tint() == original, "Hue Undo.");
            RedoEdit(); VerifyEdit(Tint() == rotated, "Hue Redo.");
            UndoEdit();

            Param().property.PerRendererData = true;
            Param().property.useCustomSlotLabel = true;
            Param().property.customSlotLabel = "Energy";
            var layout = WhimShaderParameterLayout.FromGraph(Graph);
            var group = layout.Add(Kind.Group, null, "Controls");
            var fold = layout.Add(Kind.Foldout, group.id, "Settings");
            var tabs = layout.Add(Kind.Tabs, fold.id, "Options");
            var tab = layout.Add(Kind.Tab, tabs.id, "First");
            tabs.defaultTabId = tab.id;
            layout.Move(layout.items.Single(x => x.propertyId == amount).id, tab.id, null);
            layout.Move(layout.items.Single(x => x.propertyId == second).id, tab.id, null);
            var owner = WhimShaderParameterLayoutNode.Find(Graph);
            if (owner == null) Graph.AddNode(new WhimShaderParameterLayoutNode { layout = layout });
            else owner.layout = layout;
            var note = new StickyNoteData("Check", "Keep me", new Rect(30, 40, 200, 160));
            Graph.AddStickyNote(note);
            Presentation.Write(Model("splitTest"), new WhimShaderNodePreviewSettings { outputSlotId = SplitNode.OutputSlotBId });
            Presentation.Write(Model("weight0"), new WhimShaderNodePreviewSettings { mode = WhimShaderPreviewMode.Height,
                outputSlotId = Model("weight0").GetOutputSlots<MaterialSlot>().First().id, channelMask = 5, heightScale = -.7f,
                heightTexture = false, highlightOutOfRange = true });
            Presentation.Write(Model("abs0"), new WhimShaderNodePreviewSettings { mode = WhimShaderPreviewMode.ThreeD,
                channel = WhimShaderPreviewChannel.A, outputSlotId = Model("abs0").GetOutputSlots<MaterialSlot>().First().id });
            SyncEdit();
            var clone = parameterPanel.DuplicateParameter(amount);
            VerifyEdit(clone is Vector1ShaderProperty scalar && scalar.value == ((Vector1ShaderProperty)Param().property).value &&
                clone.PerRendererData && clone.customSlotLabel == "Energy" && clone.useCustomSlotLabel &&
                clone.referenceName != Param().property.referenceName && Param().property.objectId == amount &&
                layout.Children(tab.id).Select(x => x.propertyId).SequenceEqual(new[] { amount, clone.objectId, second }), "Duplicate settings/order.");
            UndoEdit(); VerifyEdit(!Graph.properties.Any(x => x.objectId == clone.objectId), "Duplicate Undo.");
            RedoEdit(); VerifyEdit(Graph.properties.Any(x => x.objectId == clone.objectId), "Duplicate Redo.");
            UndoEdit();
            bool Wired(string id) => Param().property.objectId == id && Graph.edges.Count() == wires &&
                Graph.edges.Any(e => e.outputSlot.node == Param() && e.inputSlot.node == Model("weight0"));
            Undo.IncrementCurrentGroup();
            VerifyEdit(!SwitchParameter(Param(), Graph.properties.OfType<ColorShaderProperty>().Single().objectId), "Incompatible switch.");
            VerifyEdit(SwitchParameter(Param(), second) && Wired(second), "Switch wires.");
            UndoEdit(); VerifyEdit(Wired(amount), "Switch Undo.");
            RedoEdit(); VerifyEdit(Wired(second), "Switch Redo.");
            UndoEdit();

            float Hue() => noteBindings.Values.Single().Degrees;
            Undo.IncrementCurrentGroup();
            SetNoteHue(note.objectId, 75);
            VerifyEdit(Hue() == 75, "Note hue.");
            UndoEdit(); VerifyEdit(Hue() == 0, "Note Undo.");
            RedoEdit(); VerifyEdit(Hue() == 75, "Note Redo.");
            var items = new GraphElement[] { View("splitTest"), View("abs0"), View("param0"), View("weight0"), canvas.Query<NoteView>().ToList().Single() }
                .Concat(canvas.edges.ToList().Where(e => e.userData is IEdge edge && edge.inputSlot.node == Model("weight0")));
            var raw = canvas.serializeGraphElements(items);
            VerifyEdit(raw.Contains(ClipboardKey) && canvas.canPasteSerializedData(raw), "Native clipboard.");
            ValidatePaste(raw, true);
            return raw;
        }

        internal void ValidatePaste(string raw, bool same)
        {
            var canvas = editor.graphView;
            int properties = Graph.properties.Count(), notes = Graph.stickyNotes.Count(), edges = Graph.edges.Count();
            var original = Graph.GetNodes<MultiplyNode>().Select(n => n.objectId).ToHashSet();
            void Check()
            {
                var added = Graph.GetNodes<MultiplyNode>().Single(n => !original.Contains(n.objectId));
                VerifyEdit(Graph.edges.Count() == edges + (same ? 3 : 2) && Graph.stickyNotes.Count() == notes + 1 &&
                    Graph.properties.Count() == properties + (same ? 0 : 1), $"Paste same={same} wires={Graph.edges.Count()-edges} notes={Graph.stickyNotes.Count()-notes} properties={Graph.properties.Count()-properties}.");
                var param = Graph.edges.Where(e => e.inputSlot.node == added).Select(e => e.outputSlot.node).OfType<PropertyNode>().Single();
                var current = (PropertyNode)WhimShaderApi.Resolve(Graph, "param0");
                VerifyEdit((param.property == current.property) == same && ((Vector1ShaderProperty)param.property).value == .425f,
                    "Parameter reference collision.");
                ValidateImportedSettings();
            }
            Undo.IncrementCurrentGroup();
            canvas.unserializeAndPaste(same ? "Duplicate" : "Paste", raw);
            SyncEdit();
            Check();
            UndoEdit();
            VerifyEdit(Graph.properties.Count() == properties && Graph.stickyNotes.Count() == notes &&
                Graph.edges.Count() == edges && Graph.GetNodes<MultiplyNode>().All(n => original.Contains(n.objectId)), "Paste Undo.");
            RedoEdit(); Check();
        }

        internal void ValidateNoteStyle()
        {
            foreach (var pair in noteBindings)
            {
                Color.RGBToHSV(pair.Key.resolvedStyle.backgroundColor, out float h, out float s, out _);
                VerifyEdit(s > 0 && Mathf.Abs(Mathf.DeltaAngle(h * 360, pair.Value.NativeHue * 360 + 75)) < 1,
                    "Note hue did not reach the rendered style.");
            }
        }

        internal void ValidateImportedSettings()
        {
            var model = WhimShaderParameterLayoutNode.Find(Graph).layout;
            var group = model.items.Single(x => x.kind == Kind.Group && x.title == "Controls");
            var tabs = model.items.Single(x => x.kind == Kind.Tabs);
            VerifyEdit(model.Find(tabs.parentId).parentId == group.id && model.Find(tabs.defaultTabId).parentId == tabs.id &&
                model.Children(tabs.defaultTabId).Any(x => Graph.properties.Any(p => p.objectId == x.propertyId && p is Vector1ShaderProperty f && f.value == .425f)),
                "Lost nested group or default tab.");
            VerifyEdit(noteBindings.Count > 0 && noteBindings.All(x => x.Value.Degrees == 75 && x.Key.userData.content == "Keep me"), "Pasted note.");
            var count = Graph.stickyNotes.Count();
            VerifyEdit(Graph.GetNodes<SplitNode>().Count(n => Presentation.Read(n).outputSlotId == SplitNode.OutputSlotBId) == count,
                "Non-default preview output.");
            VerifyEdit(Graph.GetNodes<MultiplyNode>().Count(n =>
            {
                var s = Presentation.Read(n);
                return s.mode == WhimShaderPreviewMode.Height && s.heightScale == -.7f && s.channelMask == 5 &&
                    !s.heightTexture && s.highlightOutOfRange && s.outputSlotId == n.GetOutputSlots<MaterialSlot>().First().id;
            }) == count && Graph.GetNodes<AbsoluteNode>().Count(n => Presentation.Read(n).mode == WhimShaderPreviewMode.ThreeD &&
                Presentation.Read(n).channel == WhimShaderPreviewChannel.A) == count, "Preview settings.");
        }
    }
}
