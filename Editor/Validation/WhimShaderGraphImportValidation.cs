using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        // Read-only fixtures in Test6.6. No exported shaders, graphs or scene assets.
        public static object CheckGraphImport(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 90) { SuspendDraws = true };
            void Pulse() => guard.Check();
            string folder = Path.GetFullPath("Temp/WhimShader/GraphImport/" + monitor);
            Directory.CreateDirectory(folder);
            var checks = new List<string>();
            var failures = new List<string>();
            void Probe(string name, string path, bool lit, bool text = false)
            {
                Pulse();
                Material material = null;
                Mesh mesh = null;
                GraphData before = null, after = null;
                string prefix = Path.Combine(folder, name);
                void Assert(bool ok, string reason)
                {
                    if (!ok) throw new InvalidOperationException(reason);
                }
                try
                {
                    string original = File.ReadAllText(path);
                    var source = AssetDatabase.LoadAssetAtPath<Shader>(path);
                    Assert(source != null, "Missing shader " + path);
                    if (text)
                    {
                        material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                        mesh = ImportTextSample(material);
                    }
                    else if (name == "URPmaskTint")
                    {
                        var example = AssetDatabase.LoadAssetAtPath<Material>("Assets/WizardPolyArt/Materials/PolyArtMaskTint.mat");
                        Assert(example != null && example.shader == source, "Missing PolyArtMaskTint material");
                        material = new Material(example) { hideFlags = HideFlags.HideAndDontSave };
                    }
                    var report = WhimShaderLabImport.Convert(original, Pulse, path, material: material);
                    File.WriteAllText(prefix + ".txt", report.Summary());
                    Assert(report.nativeGraph && report.Ready, report.error ?? "No native graph");
                    Pulse();
                    before = WhimShaderApi.Clone(null, original);
                    after = WhimShaderApi.Clone(null, report.json);
                    Assert(after.activeTargets.OfType<UniversalTarget>().Single().activeSubTarget is WhimSurfaceSubTarget &&
                        after.GetNodes<UnityPBRNode>().Count() == (lit ? 1 : 0), "Wrong target or lighting");
                    var nodes = after.GetNodes<AbstractMaterialNode>().ToDictionary(n => n.objectId);
                    var isolated = before.GetNodes<NormalizeFilterUVNode>().ToArray();
                    Assert(isolated.Length == (name == "New" ? 2 : 0) &&
                        isolated.All(n => !nodes.ContainsKey(n.objectId) && report.review.Any(s => s.Contains(n.name)) &&
                            !before.edges.Any(e => e.inputSlot.node == n || e.outputSlot.node == n)), "Unreported or connected unsupported nodes");
                    foreach (var n in before.GetNodes<AbstractMaterialNode>().Where(n => n is not (BlockNode or NormalizeFilterUVNode)))
                        Assert(nodes.TryGetValue(n.objectId, out var copy) && n.GetType().IsInstanceOfType(copy) &&
                            n.drawState.position == copy.drawState.position && n.group?.objectId == copy.group?.objectId,
                            "Changed node, position or group · " + n.name);
                    var originalWires = before.edges.Where(e => e.inputSlot.node is not BlockNode ||
                        e.inputSlot.node is BlockNode b && b.descriptor.shaderStage == ShaderStage.Vertex).ToArray();
                    foreach (var edge in originalWires)
                        Assert(after.edges.Any(e => e.inputSlot.node.objectId == edge.inputSlot.node.objectId &&
                            e.inputSlot.slotId == edge.inputSlot.slotId && e.outputSlot.node.objectId == edge.outputSlot.node.objectId &&
                            e.outputSlot.slotId == edge.outputSlot.slotId), "Lost wire into " + edge.inputSlot.node.name);
                    Assert(before.properties.Select(p => (p.objectId, p.referenceName)).SequenceEqual(after.properties.Select(p => (p.objectId, p.referenceName))) &&
                        before.keywords.Select(k => (k.objectId, k.referenceName)).SequenceEqual(after.keywords.Select(k => (k.objectId, k.referenceName))) &&
                        before.groups.Select(g => g.objectId).SequenceEqual(after.groups.Select(g => g.objectId)) &&
                        before.stickyNotes.Select(n => n.objectId).SequenceEqual(after.stickyNotes.Select(n => n.objectId)), "Lost blackboard or annotations");
                    if (text) Assert(after.GetNodes<WhimShaderCustomFunctionNode>().Any(), "Missing editable HLSL");
                    report.generatedShader = WhimShaderRerouteNode.Generate(after, after.outputNode, GenerationMode.ForReals,
                        "Hidden/WhimShader/ImportPreview", true).generatedShader;
                    File.WriteAllText(prefix + ".shader", report.generatedShader);
                    using var render = WhimShaderImportComparison.Render(report, source, material, Pulse, mesh);
                    const int size = WhimShaderImportComparison.Size;
                    var sheet = new Texture2D(3 * size, size, TextureFormat.RGB24, false) { hideFlags = HideFlags.HideAndDontSave };
                    try
                    {
                        for (int i = 0; i < 3; i++) sheet.SetPixels(i * size, 0, size, size, render.images[i].GetPixels());
                        sheet.Apply(false, false);
                        File.WriteAllBytes(prefix + ".png", sheet.EncodeToPNG());
                    }
                    finally { Object.DestroyImmediate(sheet); }
                    string result = $"{name} · {report.nodeCount} nodes · {report.parameterCount} properties · " +
                        $"{originalWires.Length} internal/vertex wires · {render.covered} pixels · mean {render.mean:G6} · peak {render.peak:G6} · alpha {render.alpha:G6}";
                    File.AppendAllText(prefix + ".txt", "\n" + result);
                    Assert(File.ReadAllText(path) == original, "Source changed");
                    Assert(render.covered > 0 && render.mean < .01f && render.alpha < .01f, result);
                    checks.Add(result);
                }
                catch (Exception e) when (e is not OperationCanceledException && e is not OutOfMemoryException)
                {
                    failures.Add(name + " · " + e.Message);
                    File.AppendAllText(prefix + ".txt", "\n" + e);
                }
                finally
                {
                    if (after != null) Object.DestroyImmediate(after.owner);
                    if (before != null) Object.DestroyImmediate(before.owner);
                    Object.DestroyImmediate(mesh);
                    Object.DestroyImmediate(material);
                }
                Pulse();
            }
            Probe("New", "Assets/New Shader Graph.shadergraph", true);
            Probe("URPmaskTint", "Assets/WizardPolyArt/Shader/URPmaskTint.shadergraph", true);
            Probe("TMP-Lit", "Assets/TextMesh Pro/Shaders/TMP_SDF-URP Lit.shadergraph", true, true);
            Probe("TMP-Unlit", "Assets/TextMesh Pro/Shaders/TMP_SDF-URP Unlit.shadergraph", false, true);
            if (failures.Count != 0) throw new InvalidOperationException(folder + "\n" + string.Join("\n", failures));
            return new { passed = true, folder, checks };
        }

        static Mesh ImportTextSample(Material material)
        {
            const string fontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";
            using var font = new SerializedObject(AssetDatabase.LoadMainAssetAtPath(fontPath));
            var characters = font.FindProperty("m_CharacterTable");
            var glyphs = font.FindProperty("m_GlyphTable");
            var atlas = (Texture2D)font.FindProperty("m_AtlasTextures").GetArrayElementAtIndex(0).objectReferenceValue;
            material.SetTexture("_MainTex", atlas);
            material.SetFloat("_GradientScale", font.FindProperty("m_AtlasPadding").intValue + 1);
            var vertices = new List<Vector3>();
            var colors = new List<Color>();
            var uv = new List<Vector4>();
            var triangles = new List<int>();
            SerializedProperty Find(SerializedProperty items, string field, int id) =>
                Enumerable.Range(0, items.arraySize).Select(items.GetArrayElementAtIndex)
                    .First(v => v.FindPropertyRelative(field).intValue == id);
            for (int i = 0; i < 4; i++)
            {
                var character = Find(characters, "m_Unicode", "WHIM"[i]);
                var rect = Find(glyphs, "m_Index", character.FindPropertyRelative("m_GlyphIndex").intValue)
                    .FindPropertyRelative("m_GlyphRect");
                float x = rect.FindPropertyRelative("m_X").intValue - 5, y = rect.FindPropertyRelative("m_Y").intValue - 5;
                float w = rect.FindPropertyRelative("m_Width").intValue + 10, h = rect.FindPropertyRelative("m_Height").intValue + 10;
                int start = vertices.Count;
                foreach (var corner in new[] { Vector2.zero, Vector2.up, Vector2.one, Vector2.right })
                {
                    vertices.Add(new Vector3((i % 2 - .5f) * 94 + (corner.x - .5f) * w,
                        (.5f - i / 2) * 86 + (corner.y - .5f) * h, 0));
                    uv.Add(new Vector4((x + w * corner.x) / atlas.width, (y + h * corner.y) / atlas.height, 0, 1));
                    colors.Add(Color.Lerp(new Color(1, .45f, .1f), new Color(1, .95f, .72f), corner.y));
                }
                triangles.AddRange(new[] { start, start + 1, start + 2, start, start + 2, start + 3 });
            }
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uv);
            mesh.SetUVs(1, uv);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            return mesh;
        }
    }
}
