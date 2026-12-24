using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderApi
    {
        // No file writes, scene changes or user Undo operations. A tiny source
        // triangle must turn into a tall ribbon with interpolated red/green UV.
        public static object ValidateGeometry(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            guard.Check();
            if (!SystemInfo.supportsGeometryShaders) throw new InvalidOperationException("Geometry shaders unavailable.");
            using var session = new Session(null, true);
            var graph = session.graph;
            string Source(string label, GenerationMode mode = GenerationMode.ForReals)
            {
                guard.Check();
                graph.ValidateGraph();
                var code = WhimShaderRerouteNode.Generate(graph, null, mode, "Hidden/WhimShader/Geometry/" + label).generatedShader;
                var errors = graph.messageManager.ErrorStrings(_ => true).ToArray();
                if (string.IsNullOrEmpty(code) || errors.Length != 0) throw new Exception(label + ": " + string.Join(", ", errors));
                return code;
            }

            const string pragma = "#pragma geometry WhimGeometryMain";
            if (Source("Plain").Contains(pragma)) throw new Exception("Geometry stage leaked into a normal shader.");
            graph.activeTargets.OfType<UniversalTarget>().Single().renderFace = RenderFace.Both;
            Apply(graph, Parse(@"{
                'nodes':{
                    'center':'Primitive Center',
                    'blade':{'type':'Add Ribbon','in':{'Root':'center.Position','Width':0.5,
                        'Direction':[0,1.45,0],'Bend':[0.26,0,0]}},
                    'stage':{'type':'Geometry Stage','in':{'Geometry':'blade'}},
                    'uv':'UV', 'transfer':{'type':'Vertex To Fragment','in':{'In':'uv'}}
                },
                'vertex':{'Position':'stage'}, 'fragment':{'Color':'transfer'}
            }"), new HashSet<string>());
            var stage = graph.GetNodes<WhimGeometryStageNode>().Single();
            var commands = stage.FindInputSlot<MaterialSlot>(1);
            if (!commands.isConnected || commands.IsCompatibleWith(graph.GetNodes<WhimPrimitiveCenterNode>().Single().FindOutputSlot<MaterialSlot>(0)))
                throw new Exception("Geometry connection types are incorrect.");
            var restored = Clone(graph);
            try
            {
                if (restored.GetNodes<WhimGeometryStageNode>().Single().GetInputNodeFromSlot(1) is not WhimAddRibbonNode)
                    throw new Exception("Lost ribbon on reload.");
            }
            finally { Object.DestroyImmediate(restored.owner); }
            var source = Source("Ribbon");
            if (!source.Contains(pragma) || !Source("Preview", GenerationMode.Preview).Contains(pragma))
                throw new Exception("Geometry missing from final shader or preview.");
            int pixels = 0;
            var compiled = new List<string>();
            void Compile(string code, bool render)
            {
                guard.Check();
                var shader = ShaderUtil.CreateShaderAsset(code, false);
                if (shader == null) throw new Exception("Could not create the in-memory shader.");
                Material material = null;
                bool async = ShaderUtil.allowAsyncCompilation;
                try
                {
                    ShaderUtil.allowAsyncCompilation = false;
                    shader.hideFlags = HideFlags.HideAndDontSave;
                    material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    if (material.passCount == 0) throw new Exception("Missing shader passes.");
                    for (int i = 0; i < material.passCount; ++i)
                    {
                        guard.Check();
                        var name = material.GetPassName(i);
                        WhimShaderURPValidation.CompilePass(material, i, name);
                        compiled.Add(name);
                    }
                    if (render) pixels = DrawRibbon(material);
                }
                finally
                {
                    ShaderUtil.allowAsyncCompilation = async;
                    if (material != null) Object.DestroyImmediate(material);
                    Object.DestroyImmediate(shader);
                }
            }
            Compile(source, true);
            var custom = WhimCustomPass.Add(WhimCustomPass.Target(graph).customPasses);
            var position = graph.vertexContext.blocks.Select(b => b.value)
                .Single(b => b.descriptor == BlockFields.VertexDescription.Position).FindInputSlot<MaterialSlot>(0);
            graph.RemoveEdges(graph.GetEdges(position.slotReference).ToArray());
            var pass = WhimShaderWindow.InsertPassSwitch(graph, position, custom, Vector2.zero);
            if (pass == null || graph.Connect(stage.GetSlotReference(0), pass.GetSlotReference(pass.For(custom).id)) == null)
                throw new Exception("Could not route the ribbon into a custom pass.");
            string routed = Source("Custom");
            if (!routed.Contains(custom.lightMode) || routed.Split(new[] { pragma }, StringSplitOptions.None).Length != 2 ||
                routed.IndexOf(pragma, StringComparison.Ordinal) < routed.IndexOf(custom.lightMode, StringComparison.Ordinal))
                throw new Exception("Geometry must only run on the custom pass.");
            Compile(routed, false);
            guard.Check();
            return new { passed = true, pixels, compiled, api = SystemInfo.graphicsDeviceType.ToString() };
        }

        public static object ValidateGeometryPrimitives(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            var compiled = new List<string>();
            // Only one small in-memory shader/material pair is live at a time.
            void Check(string label, string nodes, int maximum, string settings = "{}", bool preview = false)
            {
                guard.Check();
                using var session = new Session(null, true);
                var graph = session.graph;
                var json = "{'nodes':{" + nodes + @",
                    'gs':{'type':'Geometry Stage','in':{'Geometry':'result'},'settings':" + settings +
                    "}},'vertex':{'Position':'gs'}}";
                Apply(graph, Parse(json), new HashSet<string>());
                graph.ValidateGraph();
                string source = WhimShaderRerouteNode.Generate(graph, null,
                    preview ? GenerationMode.Preview : GenerationMode.ForReals,
                    "Hidden/WhimShader/Geometry/" + label).generatedShader;
                var errors = graph.messageManager.ErrorStrings(_ => true).ToArray();
                if (maximum == 0)
                {
                    if (!errors.Any(e => e.Contains("Geometry Stage") || e.Contains("requires LineStrip")) ||
                        source?.Contains("#pragma geometry WhimGeometryMain") == true)
                        throw new Exception(label + " did not reject an invalid program.");
                    return;
                }
                if (errors.Length > 0 || string.IsNullOrEmpty(source) || !source.Contains("#define WHIM_MAX_VERTICES " + maximum))
                    throw new Exception(label + " invalid program: " + string.Join(", ", errors));
                guard.Check();
                var shader = ShaderUtil.CreateShaderAsset(source, false);
                if (shader == null) throw new Exception(label + " shader unavailable.");
                Material material = null;
                try
                {
                    shader.hideFlags = HideFlags.HideAndDontSave;
                    material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                    WhimShaderURPValidation.CompilePass(material, 0, label);
                    compiled.Add(label);
                }
                finally
                {
                    if (material != null) Object.DestroyImmediate(material);
                    Object.DestroyImmediate(shader);
                }
            }

            Check("Box", "'result':'Add Box'", 24);
            Check("Mixed", @"'a':'Add Triangle','b':'Add Quad',
                'm':{'type':'Geometry/Operations/Merge','in':{'A':'a','B':'b'}},
                'c':{'type':'Add Billboard','in':{'Geometry':'m'}},
                'i':'Iteration','result':{'type':'Transform Geometry','in':{'Geometry':'c','Offset':'i'}}",
                22, "{'copies':2}");
            Check("Triangle", @"'area':'Primitive Area','n':'Primitive Normal','split':'Subdivide',
                'lift':{'type':'Extrude','in':{'Offset':'n'}},
                'result':{'type':'Geometry Branch','in':{'Predicate':'area','True':'lift','False':'split'}}", 18);
            Check("Line", @"'v':'Primitive Vertex','p':'Primitive Sample',
                'result':{'type':'Add Line','in':{'Start':'v.Position','End':'p.Position'}}", 2,
                "{'primitive':1,'stream':1}");
            Check("Point", @"'id':'Primitive ID','one':{'type':'Add Vertex','in':{'Color':'id'}},
                'endStrip':{'type':'Restart Strip','in':{'Geometry':'one'}},
                'result':{'type':'Add Vertex','in':{'Geometry':'endStrip'}}", 2, "{'primitive':2,'stream':2}");
            Check("Preview", "'result':'Add Ribbon'", 8, preview: true);
            Check("Overflow", "'result':'Add Box'", 0, "{'copies':2}");
            Check("Topology", "'result':'Add Line'", 0);
            guard.Check();
            return new { passed = true, compiled, rejection = new[] { "Overflow", "Topology" } };
        }

        static int DrawRibbon(Material material)
        {
            const int size = 96;
            var old = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
            var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
            GL.PushMatrix();
            try
            {
                mesh.vertices = new[] { new Vector3(-.01f,-.72f,0), new Vector3(.01f,-.72f,0), new Vector3(0,-.69f,0) };
                mesh.triangles = new[] { 0, 1, 2 };
                RenderTexture.active = rt;
                GL.Clear(true, true, Color.black);
                GL.LoadIdentity();
                GL.LoadProjectionMatrix(Matrix4x4.Ortho(-1, 1, -1, 1, -10, 10));
                if (!material.SetPass(material.FindPass("Whim Forward"))) throw new Exception("Missing Whim Forward.");
                Graphics.DrawMeshNow(mesh, Matrix4x4.identity);
                tex.ReadPixels(new Rect(0,0,size,size),0,0);
                var colors = tex.GetPixels32();
                int count = colors.Count(c => c.r > 4 || c.g > 4);
                if (count < 300 || count > 1600 || !colors.Any(c => c.g > 180) || !colors.Any(c => c.r > 180 && c.g < 80))
                    throw new Exception($"Unexpected ribbon coverage or UVs: {count} pixels, R={colors.Max(c=>c.r)}, G={colors.Max(c=>c.g)}.");
                return count;
            }
            finally
            {
                GL.PopMatrix();
                RenderTexture.active = old;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(tex);
                Object.DestroyImmediate(mesh);
            }
        }
    }
}
