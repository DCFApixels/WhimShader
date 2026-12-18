using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.UIElements;
using static DCFApixels.WhimShader.WhimShaderValidationFixture;

namespace DCFApixels.WhimShader
{
    public static class WhimShaderReliabilityValidation
    {
        static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        public static async Task<object> Run()
        {
            var checks = new List<string>();
            var core = JObject.FromObject(WhimShaderValidation.Run());
            var urp = JObject.FromObject(WhimShaderURPValidation.Run());
            using var fixture = new WhimShaderValidationFixture();
            ValidateRequests(fixture.folder, checks);
            ValidateSubgraph(fixture.folder, checks);
            var path = fixture.Create(JObject.Parse(@"{
                'parameters':{'Curve':{'type':'Curve LUT','value':[[0,0,1,1],[1,1,1,1]]}},
                'nodes':{'gain':{'type':'Float','in':{'X':0.25}}},
                'shaderSettings':{'castShadows':true,'materialOverride':false},
                'fragment':{'Color':'gain'}}"));
            Require(WhimShaderWindow.ValidImport(path, false) &&
                !WhimShaderWindow.ValidImport(fixture.folder + "/Missing.whimshader", false), "Shader import status.");
            checks.Add("Shader import and missing shader");
            var w = fixture.Open(path);
            await Task.Delay(250);
            await CheckWindow(w, checks);
            CheckExport(w, fixture.folder, checks);
            CheckSave(w, path, fixture.folder, checks);
            return new { passed = checks.Count, checks, core = (int)core["passed"], urp = urp["checks"].Count(),
                compiledPasses = urp["compiledPasses"].Count(), gpu = (string)urp["graphicsAPI"] };
        }

        static void ValidateRequests(string folder, List<string> checks)
        {
            string path = folder + "/Probe.whimshader";
            JObject Probe(string body)
            {
                var request = JObject.Parse(body);
                request["op"] = "create"; request["path"] = path; request["dryRun"] = true;
                return request;
            }
            var noSave = Probe("{'save':false}");
            noSave["dryRun"] = false;
            Execute(noSave, false);
            noSave["dryRun"] = true;
            Execute(noSave);
            Require(!File.Exists(path), "A dry run wrote an asset.");
            checks.Add("Explicit save:false and dry run");
            foreach (var type in new[] { "Float", "UV", "Add" })
            foreach (bool reverse in new[] { false, true })
            {
                var request = Probe("{'nodes':{'shared':'" + type + "'}}");
                var edges = JArray.Parse("[['shared','vertex.Position'],['shared','fragment.Color']]");
                request["edges"] = reverse ? new JArray(edges.Reverse()) : edges;
                Execute(request);
            }
            checks.Add("Float, UV and Add fan out to both stages in either order");
            foreach (var type in new[] { "DDX", "Rounded Polygon" })
            {
                var request = Probe("{'nodes':{'d':'" + type + "','a':{'type':'Add','in':{'A':'d'}}},'vertex':{'Position':'a'}}");
                Execute(request, false);
                request.Remove("vertex"); request["fragment"] = JObject.Parse("{'Color':'a'}");
                Execute(request);
            }
            checks.Add("Fragment restrictions through Add");
            var settings = Probe("{'nodes':{'e':{'type':'Exponential','settings':{'ExponentialBase':99}},'u':{'type':'UV','settings':{'OutputChannel':1}}}}");
            Execute(settings, false);
            foreach (int value in new[] { 0, 1 })
            {
                settings["nodes"]["e"]["settings"]["ExponentialBase"] = value;
                Execute(settings);
            }
            checks.Add("Valid enum values accepted, undefined value rejected");
        }

        static void ValidateSubgraph(string folder, List<string> checks)
        {
            string path = folder + "/Sub.shadersubgraph";
            var graph = new GraphData { isSubGraph = true, messageManager = new MessageManager() };
            var owner = ScriptableObject.CreateInstance<GraphObject>();
            owner.hideFlags = HideFlags.HideAndDontSave;
            owner.graph = graph;
            try
            {
                var output = new SubGraphOutputNode();
                graph.AddNode(output); graph.outputNode = output;
                output.AddSlot(new Vector1MaterialSlot(0, "Out", "Out", SlotType.Input, .3f));
                WhimShaderWindow.WriteAtomic(path, MultiJson.Serialize(graph), createOnly: true);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
                Require(WhimShaderWindow.ValidImport(path, true), "Sub Graph failed to import.");
                graph.assetGuid = AssetDatabase.AssetPathToGUID(path);
                graph.AddNode(new CustomFunctionNode());
                var upgraded = WhimShaderFunctions.UpgradeLegacy(graph);
                try
                {
                    Require(upgraded.isSubGraph && upgraded.assetGuid == graph.assetGuid &&
                        upgraded.outputNode is SubGraphOutputNode && upgraded.GetNodes<WhimShaderCustomFunctionNode>().Any(),
                        "Sub Graph identity lost during function upgrade.");
                }
                finally { if (upgraded != graph) upgraded.OnDisable(); }
                checks.Add("Sub Graph import and legacy Custom Function upgrade");
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        static async Task CheckWindow(WhimShaderWindow w, List<string> checks)
        {
            var panel = w.FixtureSettings;
            var original = panel[0];
            var foldout = w.rootVisualElement.Q<Foldout>(className: "whimshader-generated-source");
            foldout.value = true;
            var text = foldout.Q<TextField>();
            Require(text.value.Contains("ShadowCaster"), "Original source unavailable.");
            var edit = JObject.Parse("{'op':'patch','shaderSettings':{'castShadows':false}}");
            edit["path"] = w.AuthoringPath;
            edit["expectedRevision"] = JObject.Parse(WhimShaderApi.Inspect(w.AuthoringPath))["revision"];
            Undo.IncrementCurrentGroup();
            Execute(edit);
            Undo.FlushUndoRecordObjects(); Undo.IncrementCurrentGroup();
            UniversalTarget Target() => w.Graph.activeTargets.OfType<UniversalTarget>().Single();
            var changed = panel[0];
            Require(original != changed && !Target().castShadows, "Live patch retained stale settings.");
            // Never yield between adding and undoing our own operation.
            Undo.PerformUndo();
            w.AuthoringEnsureReady();
            Require(changed != panel[0] && Target().castShadows, "Undo retained stale settings.");
            Undo.PerformRedo();
            w.AuthoringEnsureReady();
            Require(!Target().castShadows, "Redo did not restore target.");
            checks.Add("Settings refreshed after live replace, Undo and Redo");
            for (int i = 0; i < 100 && text.value.Contains("ShadowCaster"); i++) await Task.Delay(50);
            Require(text.value.Contains("SurfaceDescriptionFunction") && !text.value.Contains("ShadowCaster"), "Stale generated source.");
            checks.Add("Expanded source updates after edits");
            foldout.value = false;
            var value = w.Graph.GetNodes<Vector1Node>().Single().FindOutputSlot<MaterialSlot>(Vector1Node.OutputSlotId);
            var vertex = w.Graph.GetNodes<BlockNode>().Single(n => n.descriptor == BlockFields.VertexDescription.Position);
            Require(w.ConnectPorts(vertex.FindInputSlot<MaterialSlot>(0), value) &&
                w.Graph.GetEdges(value.slotReference).Count() == 2, "Editor rejected the shared connection.");
            checks.Add("Editor connection from Vertex to an existing Fragment source");
        }

        static void CheckExport(WhimShaderWindow w, string folder, List<string> checks)
        {
            string path = folder + "/Export.shader";
            WhimLutAsset Lut()
            {
                var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
                Require(shader != null && !ShaderUtil.ShaderHasError(shader), "Missing or broken exported ShaderLab.");
                var metadata = WhimShaderMaterialMetadata.Find(shader);
                Require(metadata != null, "Missing exported metadata.");
                var lut = metadata.exportedLuts.Single().asset;
                Require(lut != null && lut.Texture != null, "Missing exported LUT.");
                return lut;
            }
            w.ExportShaderTo(path);
            var asset = Lut();
            string id = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(asset));
            var originalTexture = asset.Texture;
            try
            {
                w.ExportShaderTo(path);
                Require(asset == Lut(), "Repeat export lost the original LUT.");
                var property = w.Graph.properties.OfType<WhimCurveShaderProperty>().Single();
                var data = property.Data;
                data.curve = AnimationCurve.Linear(0, 1, 1, 0); property.SetData(data);
                Undo.IncrementCurrentGroup();
                w.ExportShaderTo(path);
                Undo.FlushUndoRecordObjects(); Undo.IncrementCurrentGroup();
                Require(id == AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(Lut())) && originalTexture == Lut().Texture &&
                    ((ShaderImporter)AssetImporter.GetAtPath(path)).GetDefaultTexture(asset.PropertyName) == originalTexture &&
                    Directory.GetFiles(folder, "*.lut.asset").Length == 1 &&
                    asset.Texture.GetPixel(0, 0).r > .98f, "Changed export did not rebake in place.");
                checks.Add("Three exports, one LUT and stable texture reference");
                Undo.PerformUndo();
                Require(asset.Texture.GetPixel(0, 0).r < .02f, "LUT Undo failed.");
                Undo.PerformRedo();
                Require(asset.Texture.GetPixel(0, 0).r > .98f, "LUT Redo failed.");
                uint count = asset.Texture.updateCount;
                Undo.IncrementCurrentGroup();
                w.Graph.owner.RegisterCompleteObjectUndo("WhimShader unrelated edit");
                w.Graph.GetNodes<Vector1Node>().Single().FindInputSlot<Vector1MaterialSlot>(Vector1Node.InputSlotXId).value = .72f;
                Undo.FlushUndoRecordObjects(); Undo.IncrementCurrentGroup();
                Undo.PerformUndo();
                Require(count == asset.Texture.updateCount, "Unrelated Undo rebaked LUT.");
                w.AuthoringEnsureReady();
                checks.Add("LUT pixels follow Undo/Redo and ignore unrelated Undo");
            }
            finally { Undo.ClearUndo(asset); Undo.ClearUndo(asset.Texture); }
        }

        static void CheckSave(WhimShaderWindow w, string original, string folder, List<string> checks)
        {
            string path = folder + "/Renamed.whimshader";
            Require(string.IsNullOrEmpty(AssetDatabase.MoveAsset(original, path)), "Rename failed.");
            w.SaveGraphCore();
            Require(w.AuthoringPath == path && !File.Exists(original) && WhimShaderWindow.ValidImport(path, false), "Save after rename failed.");
            checks.Add("Save follows GUID after rename");
            string external = File.ReadAllText(path) + "\n ";
            File.WriteAllText(path, external);
            string before = WhimShaderApi.Revision(w.Graph);
            var edit = JObject.Parse("{'op':'patch','save':true,'nodes':{'gain':{'in':{'X':0.82}}}}");
            edit["path"] = path;
            edit["expectedRevision"] = before;
            Execute(edit, false);
            Require(before == WhimShaderApi.Revision(w.Graph), "Conflicting API save modified the live graph.");
            checks.Add("Stale API save leaves live edits untouched");
            void Refuse()
            {
                try { w.SaveGraphCore(); }
                catch (IOException) { return; }
                throw new InvalidOperationException("Conflicting save accepted.");
            }
            Refuse();
            Require(File.ReadAllText(path) == external && w.Graph != null, "External changes lost.");
            Require(AssetDatabase.DeleteAsset(path), "Cannot remove temporary graph.");
            Refuse();
            Require(!File.Exists(path) && w.Graph != null, "Removed file recreated.");
            checks.Add("External changes and deletion protected");
        }
    }
}
